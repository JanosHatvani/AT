using AT.Core.Contracts;

namespace AT.Core.Models;

/// <summary>Egy elnevezett elem az Elemtárban: a lépések a nevére hivatkoznak (@Név), a lokátor egy helyen javítható.</summary>
public sealed class ElementDefinition
{
    /// <summary>Az elem neve a csoporton belül (pl. "Hozzáadás gomb").</summary>
    public string Name { get; set; } = "";

    /// <summary>A csoport útvonala szintenként " > " jellel (pl. "Beállítások > Törzsek > Partnerek"); üres, ha nincs csoportja.</summary>
    public string Group { get; set; } = "";

    /// <summary>A teljes név (csoport + név): ezzel hivatkoznak rá a lépések, pl. "@Beállítások > Törzsek > Partnerek > Hozzáadás gomb".</summary>
    public string FullName => string.IsNullOrEmpty(Group) ? Name : Group + ElementCatalog.GroupSeparator + Name;

    public AutomationTarget Target { get; set; } = AutomationTarget.Web;
    public LocatorType LocatorType { get; set; } = LocatorType.Id;
    public string Locator { get; set; } = "";
    public LocatorType FallbackLocatorType { get; set; } = LocatorType.Id;
    public string? FallbackLocator { get; set; }
    public string? Note { get; set; }

    public ElementDefinition Clone() => (ElementDefinition)MemberwiseClone();
}

/// <summary>
/// Az Elemtár memóriabeli példánya (az App tölti be indításkor és módosításkor). Egy lépés lokátor-mezője "@Név" alakban
/// hivatkozhat egy elemre; futáskor a TemplateRun.ResolveStep ezt az elem lokátorára és típusára cseréli
/// (a tartalék lokátor is átvételre kerül, ha a lépésnek nincs sajátja). Az elemet modulonként külön lehet felvenni.
/// </summary>
public static class ElementCatalog
{
    public const char ReferencePrefix = '@';

    /// <summary>A csoportszintek elválasztója.</summary>
    public const string GroupSeparator = " > ";

    /// <summary>A csoport legfeljebb ennyi szintből állhat.</summary>
    public const int MaxGroupDepth = 8;

    private static IReadOnlyList<ElementDefinition> _entries = Array.Empty<ElementDefinition>();

    public static IReadOnlyList<ElementDefinition> Entries => _entries;

    /// <summary>Az Elemtár tartalma megváltozott (a UI szálon váltódik ki).</summary>
    public static event EventHandler? Changed;

    public static void SetEntries(IEnumerable<ElementDefinition> entries)
    {
        _entries = entries.ToList();
        Changed?.Invoke(null, EventArgs.Empty);
    }

    public static bool IsReference(string? locator)
    {
        var text = locator?.Trim();
        return !string.IsNullOrEmpty(text) && text[0] == ReferencePrefix && text.Length > 1;
    }

    public static string ReferenceName(string locator) => locator.Trim()[1..].Trim();

    public static string ToReference(string fullName) => ReferencePrefix + fullName.Trim();

    public static string ToReference(ElementDefinition element) => ReferencePrefix + element.FullName;

    /// <summary>A csoport egységes alakja: a szintek szóközök nélkül, " > " elválasztóval ("A>B " → "A > B").</summary>
    public static string NormalizeGroup(string? group)
        => string.Join(GroupSeparator, (group ?? "").Split('>').Select(s => s.Trim()).Where(s => s.Length > 0));

    public static int GroupDepth(string? group)
        => string.IsNullOrWhiteSpace(group) ? 0 : NormalizeGroup(group).Split('>').Length;

    /// <summary>A csoport-útvonalak és minden köztes szintjük (pl. "A > B > C" → "A", "A > B", "A > B > C"), rendezve, ismétlődés nélkül.</summary>
    public static List<string> ExpandGroups(IEnumerable<string?> groups)
    {
        var result = new HashSet<string>(StringComparer.CurrentCultureIgnoreCase);
        foreach (var raw in groups)
        {
            var path = "";
            foreach (var segment in NormalizeGroup(raw).Split('>', StringSplitOptions.RemoveEmptyEntries).Select(s => s.Trim()))
            {
                path = path.Length == 0 ? segment : path + GroupSeparator + segment;
                result.Add(path);
            }
        }

        return result.OrderBy(p => p, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    /// <summary>Hivatkozások és nevek összehasonlításához: szintek szóköz-függetlenül, kisbetűvel.</summary>
    public static string NormalizeKey(string? text)
        => string.Join(GroupSeparator, (text ?? "").Split('>').Select(s => s.Trim())).ToLowerInvariant();

    /// <summary>Az elem a teljes neve alapján (pl. "Beállítások > Törzsek > Partnerek > Hozzáadás gomb", vagy csoport nélküli elemnél csak a név).</summary>
    public static ElementDefinition? Find(string fullName, AutomationTarget target)
    {
        var key = NormalizeKey(fullName);
        return _entries.FirstOrDefault(e => e.Target == target && NormalizeKey(e.FullName) == key);
    }

    /// <summary>A lépés másolata, ahol a "@Név" hivatkozású lokátorok az Elemtár adataira vannak cserélve; ha nincs hivatkozás,
    /// magát a lépést adja vissza. Ismeretlen elemnél hibát dob (a lépés hibás lesz, érthető üzenettel).</summary>
    public static TestStep Resolve(TestStep step)
    {
        var primary = IsReference(step.Locator);
        var fallback = IsReference(step.FallbackLocator);
        var targetRef = IsReference(step.TargetLocator);
        if (!primary && !fallback && !targetRef)
            return step;

        var clone = step.CloneWithId(step.Id);

        if (primary)
        {
            var element = Require(step.Locator!, step.Target);
            clone.Locator = element.Locator;
            clone.LocatorType = element.LocatorType;
            if (string.IsNullOrWhiteSpace(clone.FallbackLocator) && !string.IsNullOrWhiteSpace(element.FallbackLocator))
            {
                clone.FallbackLocator = element.FallbackLocator;
                clone.FallbackLocatorType = element.FallbackLocatorType;
            }
        }

        if (fallback)
        {
            var element = Require(step.FallbackLocator!, step.Target);
            clone.FallbackLocator = element.Locator;
            clone.FallbackLocatorType = element.LocatorType;
        }

        if (targetRef)
        {
            var element = Require(step.TargetLocator!, step.Target);
            clone.TargetLocator = element.Locator;
            clone.TargetLocatorType = element.LocatorType;
        }

        return clone;
    }

    private static ElementDefinition Require(string reference, AutomationTarget target)
    {
        var name = ReferenceName(reference);
        return Find(name, target)
            ?? throw new InvalidOperationException($"Az Elemtárban nincs „{name}” nevű elem ehhez a modulhoz ({target}). Vedd fel az Elemtár oldalon, vagy javítsd a hivatkozást.");
    }
}
