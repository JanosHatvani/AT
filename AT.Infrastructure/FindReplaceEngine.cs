using System.IO;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace AT.Infrastructure;

/// <summary>Egy tervezett vagy elvégzett javítás egy teszt-fájlban (egy mező egy lépésben).</summary>
public sealed record ReplaceChange(
    string FilePath,
    string FileName,
    string TestName,
    string Where,
    string Field,
    string Before,
    string After,
    int StepIndex,
    string FieldKey)
{
    /// <summary>A találat környezete a módosítás előtt (a hosszú értékeknél csak a releváns rész).</summary>
    public string BeforeSnippet { get; init; } = "";

    /// <summary>A találat környezete a módosítás után.</summary>
    public string AfterSnippet { get; init; } = "";
}

/// <summary>A javítás beállításai.</summary>
/// <param name="Names">A lépés neve, megjegyzése és a teszt leírása.</param>
/// <param name="Locators">Lokátor, tartalék lokátor, cél lokátor.</param>
/// <param name="Values">A lépés értéke.</param>
/// <param name="WholeField">Csak akkor javít, ha a mező teljes tartalma megegyezik a keresett szöveggel.</param>
/// <param name="MatchCase">A kis- és nagybetű számít.</param>
public sealed record CorrectionOptions(bool Names, bool Locators, bool Values, bool WholeField, bool MatchCase);

/// <summary>
/// Tömeges javítás a teszt- és makró-XML-fájlokban (a szerkesztőben nem megnyitott fájlokban is): lokátor, érték, név vagy
/// megjegyzés javítása több tesztben egyszerre. Az előnézet módosításonként kijelölhető; csak a kijelölteket írja a fájlokba.
/// NEM módosul: a lépés címkéje és a változók neve (ezekre más lépések hivatkoznak, a javítás eltörné a hivatkozást).
/// A javítás előtt és után a teszt verzióként is rögzül (lásd TestVersionStore), így visszaállítható.
/// </summary>
public static class FindReplaceEngine
{
    private sealed record Target(int StepIndex, string FieldKey, string Where, string Field, Func<string?> Get, Action<string> Set);

    /// <summary>Az összes javítandó mező listája (módosítás nélkül).</summary>
    public static IReadOnlyList<ReplaceChange> Preview(IEnumerable<string> files, string find, string replacement, CorrectionOptions options)
    {
        var changes = new List<ReplaceChange>();
        foreach (var path in files)
        {
            if (!TryLoad(path, out var doc))
                continue;

            var root = doc!.Root!;
            var fileName = Path.GetFileName(path);
            var testName = (string?)root.Attribute("name") ?? Path.GetFileNameWithoutExtension(path);

            foreach (var target in Targets(root, options))
            {
                var current = target.Get();
                if (!TryReplace(current, find, replacement, options, out var updated))
                    continue;

                var (beforeSnippet, afterSnippet) = Snippets(current!, find, replacement, options);
                changes.Add(new ReplaceChange(path, fileName, testName, target.Where, target.Field, current!, updated, target.StepIndex, target.FieldKey)
                {
                    BeforeSnippet = beforeSnippet,
                    AfterSnippet = afterSnippet
                });
            }
        }

        return changes;
    }

    /// <summary>Elvégzi a kijelölt javításokat; a visszaadott szám a módosított mezők száma. A módosított fájlokat verzióként is rögzíti.</summary>
    public static int ApplySelected(IEnumerable<ReplaceChange> selected, string find, string replacement, CorrectionOptions options)
    {
        var total = 0;
        foreach (var group in selected.GroupBy(c => c.FilePath))
        {
            if (!TryLoad(group.Key, out var doc))
                continue;

            var keys = group.Select(c => (c.StepIndex, c.FieldKey)).ToHashSet();
            var changed = 0;
            foreach (var target in Targets(doc!.Root!, options))
            {
                if (!keys.Contains((target.StepIndex, target.FieldKey)))
                    continue;

                if (TryReplace(target.Get(), find, replacement, options, out var updated))
                {
                    target.Set(updated);
                    changed++;
                }
            }

            if (changed == 0)
                continue;

            try { TestVersionStore.Record(group.Key); } catch { /* a verziózás hibája ne akadályozza a javítást */ }

            doc.Root!.SetAttributeValue("savedAtUtc", DateTime.UtcNow.ToString("o"));
            doc.Root.SetAttributeValue("savedBy", Environment.MachineName);
            doc.Save(group.Key);

            try { TestVersionStore.Record(group.Key); } catch { /* lásd fent */ }

            total += changed;
        }

        return total;
    }

    /// <summary>A mező "utána" környezete egy új helyettesítő szöveggel (a lista "Lesz" oszlopának frissítéséhez). Üres helyettesítésnél a törlés jelzése.</summary>
    public static string AfterSnippetFor(string current, string find, string replacement, CorrectionOptions options)
    {
        if (!TryReplace(current, find, replacement, options, out _))
            return "";

        return Snippets(current, find, replacement, options).After;
    }

    private static bool TryReplace(string? current, string find, string replacement, CorrectionOptions options, out string updated)
    {
        updated = "";
        if (string.IsNullOrEmpty(current) || string.IsNullOrEmpty(find))
            return false;

        var comparison = options.MatchCase ? StringComparison.CurrentCulture : StringComparison.CurrentCultureIgnoreCase;
        if (options.WholeField)
        {
            if (!string.Equals(current.Trim(), find.Trim(), comparison))
                return false;

            updated = replacement;
            return updated != current;
        }

        var pattern = BuildPattern(find, options);
        if (!pattern.IsMatch(current))
            return false;

        updated = pattern.Replace(current, replacement.Replace("$", "$$"));
        return updated != current;
    }

    private static Regex BuildPattern(string find, CorrectionOptions options)
        => new(Regex.Escape(find), (options.MatchCase ? RegexOptions.None : RegexOptions.IgnoreCase) | RegexOptions.CultureInvariant);

    private static (string Before, string After) Snippets(string current, string find, string replacement, CorrectionOptions options)
    {
        if (options.WholeField)
            return (Cut(current, 0, current.Length), Cut(replacement, 0, replacement.Length));

        var match = BuildPattern(find, options).Match(current);
        const int context = 35;
        var from = Math.Max(0, match.Index - context);
        var to = Math.Min(current.Length, match.Index + match.Length + context);

        var before = (from > 0 ? "…" : "") + current[from..to].Replace('\n', ' ').Replace('\r', ' ') + (to < current.Length ? "…" : "");
        var afterText = current[from..match.Index] + replacement + current[(match.Index + match.Length)..to];
        var after = (from > 0 ? "…" : "") + afterText.Replace('\n', ' ').Replace('\r', ' ') + (to < current.Length ? "…" : "");
        return (before, after);
    }

    private static string Cut(string text, int from, int length)
    {
        var single = text.Replace('\n', ' ').Replace('\r', ' ');
        return single.Length <= 100 ? single : single[..97] + "…";
    }

    /// <summary>Az Elemtár-hivatkozások összehasonlításához: szintek szóköz-függetlenül, kisbetűvel ("A>B" = "a > b").</summary>
    public static string NormalizeReference(string text)
        => string.Join(" > ", text.Split('>').Select(s => s.Trim())).ToLowerInvariant();

    private static readonly string[] LocatorElementNames = { "Locator", "FallbackLocator", "TargetLocator" };

    /// <summary>Az Elemtár hivatkozásai ("@Név" lokátorok) a fájlokban: (modul, az elem teljes neve kisbetűvel, pl. "beállítások > törzsek > partner > mentés") → a hivatkozó tesztek nevei.</summary>
    public static Dictionary<(string Target, string Name), SortedSet<string>> CollectReferences(IEnumerable<string> files)
    {
        var result = new Dictionary<(string, string), SortedSet<string>>();
        foreach (var path in files)
        {
            if (!TryLoad(path, out var doc))
                continue;

            var root = doc!.Root!;
            var target = (string?)root.Attribute("target") ?? "";
            var testName = (string?)root.Attribute("name") ?? Path.GetFileNameWithoutExtension(path);

            foreach (var step in root.Elements("Step"))
            {
                foreach (var elementName in LocatorElementNames)
                {
                    var text = step.Element(elementName)?.Value?.Trim();
                    if (string.IsNullOrEmpty(text) || text[0] != '@' || text.Length < 2)
                        continue;

                    var key = (target, NormalizeReference(text[1..]));
                    if (!result.TryGetValue(key, out var set))
                        result[key] = set = new SortedSet<string>(StringComparer.CurrentCultureIgnoreCase);
                    set.Add(testName);
                }
            }
        }

        return result;
    }

    /// <summary>Az Elemtár elem átnevezésekor a "@RégiNév" hivatkozásokat "@ÚjNév"-re írja át (csak az adott modul tesztjeiben,
    /// csak teljes egyezésnél). A módosított fájlokat verzióként is rögzíti. Visszaadja a módosított mezők számát.</summary>
    public static int RenameReference(IEnumerable<string> files, string targetText, string oldName, string newName)
    {
        var total = 0;
        var oldKey = NormalizeReference(oldName);
        foreach (var path in files)
        {
            if (!TryLoad(path, out var doc))
                continue;

            var root = doc!.Root!;
            if (!string.Equals((string?)root.Attribute("target"), targetText, StringComparison.OrdinalIgnoreCase))
                continue;

            var changed = 0;
            foreach (var step in root.Elements("Step"))
            {
                foreach (var elementName in LocatorElementNames)
                {
                    var element = step.Element(elementName);
                    var text = element?.Value.Trim();
                    if (element is null || string.IsNullOrEmpty(text) || text[0] != '@')
                        continue;

                    if (NormalizeReference(text[1..]) == oldKey)
                    {
                        element.Value = "@" + newName.Trim();
                        changed++;
                    }
                }
            }

            if (changed == 0)
                continue;

            try { TestVersionStore.Record(path); } catch { /* a verziózás hibája ne akadályozza a módosítást */ }
            root.SetAttributeValue("savedAtUtc", DateTime.UtcNow.ToString("o"));
            root.SetAttributeValue("savedBy", Environment.MachineName);
            doc.Save(path);
            try { TestVersionStore.Record(path); } catch { /* lásd fent */ }
            total += changed;
        }

        return total;
    }

    /// <summary>Több elem hivatkozásának átírása egy menetben (pl. csoport átnevezésekor): (modul, régi teljes név) → új teljes név.
    /// A módosított fájlokat verzióként is rögzíti. Visszaadja a módosított mezők számát.</summary>
    public static int RenameReferences(IEnumerable<string> files, IReadOnlyDictionary<(string Target, string OldFullName), string> map)
    {
        var lookup = map.ToDictionary(kv => (kv.Key.Target.ToLowerInvariant(), NormalizeReference(kv.Key.OldFullName)), kv => kv.Value);
        var total = 0;
        foreach (var path in files)
        {
            if (!TryLoad(path, out var doc))
                continue;

            var root = doc!.Root!;
            var target = ((string?)root.Attribute("target") ?? "").ToLowerInvariant();
            var changed = 0;
            foreach (var step in root.Elements("Step"))
            {
                foreach (var elementName in LocatorElementNames)
                {
                    var element = step.Element(elementName);
                    var text = element?.Value.Trim();
                    if (element is null || string.IsNullOrEmpty(text) || text[0] != '@')
                        continue;

                    if (lookup.TryGetValue((target, NormalizeReference(text[1..])), out var newName))
                    {
                        element.Value = "@" + newName.Trim();
                        changed++;
                    }
                }
            }

            if (changed == 0)
                continue;

            try { TestVersionStore.Record(path); } catch { /* a verziózás hibája ne akadályozza a módosítást */ }
            root.SetAttributeValue("savedAtUtc", DateTime.UtcNow.ToString("o"));
            root.SetAttributeValue("savedBy", Environment.MachineName);
            doc.Save(path);
            try { TestVersionStore.Record(path); } catch { /* lásd fent */ }
            total += changed;
        }

        return total;
    }

    private static bool TryLoad(string path, out XDocument? doc)
    {
        try
        {
            doc = XDocument.Load(path);
            return doc.Root is { } root && root.Name.LocalName == "ATTestSuite";
        }
        catch
        {
            doc = null;
            return false;
        }
    }

    private static IEnumerable<Target> Targets(XElement root, CorrectionOptions options)
    {
        if (options.Names && root.Element("Description") is { } description)
            yield return new Target(-1, "Description", "Teszt", "Leírás", () => description.Value, v => description.Value = v);

        var number = 0;
        foreach (var step in root.Elements("Step"))
        {
            number++;
            var index = number;
            var where = $"{number}. lépés: {(string?)step.Attribute("name")}";

            if (options.Names)
            {
                var nameAttr = step.Attribute("name");
                if (nameAttr is not null)
                    yield return new Target(index, "Name", where, "Lépés neve", () => nameAttr.Value, v => nameAttr.Value = v);
                if (step.Element("Note") is { } note)
                    yield return new Target(index, "Note", where, "Megjegyzés", () => note.Value, v => note.Value = v);
            }

            if (options.Locators)
            {
                foreach (var (elementName, label) in new[] { ("Locator", "Lokátor"), ("FallbackLocator", "Tartalék lokátor"), ("TargetLocator", "Cél lokátor") })
                {
                    if (step.Element(elementName) is { } element)
                        yield return new Target(index, elementName, where, label, () => element.Value, v => element.Value = v);
                }
            }

            if (options.Values && step.Element("Value") is { } value)
                yield return new Target(index, "Value", where, "Érték", () => value.Value, v => value.Value = v);
        }
    }
}
