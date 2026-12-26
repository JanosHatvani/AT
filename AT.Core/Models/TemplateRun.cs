using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace AT.Core.Models;

/// <summary>
/// Egyetlen teszt-futtatás "sablon-kontextusa": a lépések szövegében lévő {{név}} helyőrzőket
/// helyettesíti be. Az értékek futásonként EGYSZER készülnek el (pl. egy számláló az egész
/// futás alatt ugyanazt az értéket adja, akárhány lépésben szerepel), a futás végén pedig a
/// CounterNextValues adja meg a számlálók új állását, amit a hívó visszamentet az XML-be.
///
/// Beépített (definíció nélkül is használható) helyőrzők:
///   {{datum}} / {{datum:formátum}}       pl. 20261216
///   {{ido}} / {{ido:formátum}}           pl. 221530
///   {{datumido}} / {{datumido:formátum}} pl. 20261216_221530
///   {{uuid}} / {{uuid:hossz}}            egyedi azonosító
///   {{veletlen}} / {{veletlen:hossz}}    véletlen betűk+számok (alapból 6)
///   {{szam:hossz}}                       véletlen számjegyek
/// Ha egy teszt-változó neve megegyezik egy beépítettével, a teszt-változó az erősebb.
/// </summary>
public sealed class TemplateRun
{
    private static readonly Regex TokenRegex = new(
        @"\{\{\s*([\p{L}\p{N}_]+)\s*(?::\s*([^{}]*?))?\s*\}\}",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly HashSet<string> BuiltInNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "datum", "ido", "datumido", "uuid", "veletlen", "szam"
    };

    private const string AlphaNumeric = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";

    private readonly Dictionary<string, TestVariable> _variables;
    private readonly Dictionary<string, string> _cache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, long> _counterNext = new(StringComparer.OrdinalIgnoreCase);
    private readonly DateTime _now;

    // Futás közben "Érték mentése változóba" lépéssel előállított értékek (név → érték).
    private readonly Dictionary<string, string> _runtime = new(StringComparer.OrdinalIgnoreCase);

    // A titkos változók értékei — a hibaüzenetekből és riportokból ezeket maszkoljuk ki.
    private readonly HashSet<string> _secretValues = new(StringComparer.Ordinal);

    public const string MaskText = "***";

    public TemplateRun(IEnumerable<TestVariable> variables, DateTime? now = null)
    {
        _variables = new Dictionary<string, TestVariable>(StringComparer.OrdinalIgnoreCase);
        foreach (var v in variables)
        {
            if (!string.IsNullOrWhiteSpace(v.Name))
                _variables.TryAdd(v.Name.Trim(), v);
        }

        _now = now ?? DateTime.Now;

        foreach (var v in _variables.Values)
        {
            if (v.IsSecret && !string.IsNullOrEmpty(v.FixedValue))
                _secretValues.Add(v.FixedValue);
        }
    }

    /// <summary>A futás közben mentett (StoreText) értékek — a hívó átviheti egy következő (részleges) futásba.</summary>
    public IReadOnlyDictionary<string, string> RuntimeValues => _runtime;

    /// <summary>Egy futásidejű érték beállítása (felülírja az azonos nevű változót).</summary>
    public void SetRuntimeValue(string name, string value)
    {
        if (!string.IsNullOrWhiteSpace(name))
            _runtime[name.Trim()] = value;
    }


    public void SeedRuntimeValues(IReadOnlyDictionary<string, string>? values)
    {
        if (values is null)
            return;

        foreach (var (name, value) in values)
            _runtime[name] = value;
    }

    /// <summary>Ha a (feloldott) lépés "Érték mentése változóba" lépés volt, a kiolvasott szöveget a futás változói közé teszi.</summary>
    public void CaptureResult(TestStep resolvedStep)
    {
        if (resolvedStep.Action != AT.Core.Assertions.CaptureEngine.ActionName)
            return;

        var name = AT.Core.Assertions.CaptureEngine.ParseName(resolvedStep.Value);
        if (!string.IsNullOrEmpty(name) && !string.IsNullOrEmpty(resolvedStep.CapturedValue))
            SetRuntimeValue(name, resolvedStep.CapturedValue);
    }

    /// <summary>Az "Érték mentése változóba" lépés eredménye a lépés üzenetéhez: "dokszam = BT-00123" (titkos érték maszkolva). Más lépésnél null.</summary>
    public string? DescribeCapture(TestStep step)
    {
        if (step.Action != AT.Core.Assertions.CaptureEngine.ActionName)
            return null;

        var name = AT.Core.Assertions.CaptureEngine.ParseName(step.Value);
        return !string.IsNullOrEmpty(name) && _runtime.TryGetValue(name, out var value)
            ? $"{name} = {Mask(value)}"
            : null;
    }

    /// <summary>A titkos változók értékeit "***"-ra cseréli a szövegben (hibaüzenet, napló, riport).</summary>
    public string? Mask(string? text)
    {
        if (string.IsNullOrEmpty(text) || _secretValues.Count == 0)
            return text;

        // A hosszabb titok előbb, hogy a rövidebb ne vágja ketté.
        foreach (var secret in _secretValues.OrderByDescending(s => s.Length))
            text = text.Replace(secret, MaskText, StringComparison.Ordinal);

        return text;
    }

    /// <summary>
    /// A futás eddig feloldott változóinak pillanatképe (töréspontnál a „Változók” panelhez). NEM fogyaszt számlálót és nem állít elő új értéket:
    /// csak azt mutatja, ami már felhasználásra került; a még nem használt változó „(még nincs értéke)” jelzést kap.
    /// A titkos változók és titkos értékek mindig „***”-gal jelennek meg.
    /// </summary>
    public IReadOnlyList<VariableSnapshot> Snapshot()
    {
        var list = new List<VariableSnapshot>();

        foreach (var variable in _variables.Values.OrderBy(v => v.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            if (variable.IsSecret)
            {
                list.Add(new VariableSnapshot(variable.Name, MaskText, "titkos változó"));
                continue;
            }

            if (_runtime.TryGetValue(variable.Name, out var runtimeValue))
                list.Add(new VariableSnapshot(variable.Name, Mask(runtimeValue) ?? "", "futás közben mentett"));
            else if (_cache.TryGetValue("var|" + variable.Name.ToLowerInvariant(), out var cached))
                list.Add(new VariableSnapshot(variable.Name, Mask(cached) ?? "", "teszt-változó"));
            else
                list.Add(new VariableSnapshot(variable.Name, "(még nincs értéke)",
                    variable.Type == TestVariableType.Captured ? "futás közben kiolvasott" : "teszt-változó", false));
        }

        // Futás közben mentett értékek, amelyekhez nincs teszt-változó.
        foreach (var (name, value) in _runtime.OrderBy(x => x.Key, StringComparer.CurrentCultureIgnoreCase))
        {
            if (!_variables.ContainsKey(name))
                list.Add(new VariableSnapshot(name, Mask(value) ?? "", "futás közben mentett"));
        }

        // Beépített helyőrzők, amelyek már felhasználásra kerültek ({{datum}}, {{uuid}}…).
        foreach (var (key, value) in _cache.OrderBy(x => x.Key, StringComparer.CurrentCultureIgnoreCase))
        {
            if (key.StartsWith("var|", StringComparison.Ordinal))
                continue;

            var parts = key.Split('|', 2);
            var label = parts.Length > 1 && parts[1].Length > 0 ? $"{parts[0]}:{parts[1]}" : parts[0];
            list.Add(new VariableSnapshot(label, Mask(value) ?? "", "beépített"));
        }

        return list;
    }

    /// <summary>A futás során felhasznált számlálók új ("következő") értéke, név szerint.</summary>
    public IReadOnlyDictionary<string, long> CounterNextValues => _counterNext;

    /// <summary>Behelyettesíti a szövegben lévő helyőrzőket. Ismeretlen helyőrzőt változatlanul hagy.</summary>
    public string? Resolve(string? text)
    {
        if (string.IsNullOrEmpty(text) || !text.Contains("{{", StringComparison.Ordinal))
            return text;

        return TokenRegex.Replace(text, m =>
        {
            var name = m.Groups[1].Value;
            var arg = m.Groups[2].Success ? m.Groups[2].Value : null;

            // A futás közben mentett érték (StoreText) mindenekelőtt érvényes.
            if (_runtime.TryGetValue(name, out var runtimeValue))
                return runtimeValue;

            // Egységes kulcs: a szóköz-eltérések ({{ név }} vs {{név}}) ne adjanak más értéket.
            var key = _variables.ContainsKey(name)
                ? "var|" + name.ToLowerInvariant()
                : name.ToLowerInvariant() + "|" + (arg ?? "");
            if (_cache.TryGetValue(key, out var cached))
                return cached;

            var value = ResolveToken(name, arg);
            if (value is null)
                return m.Value; // ismeretlen — marad az eredeti szöveg

            _cache[key] = value;
            return value;
        });
    }

    /// <summary>
    /// A lépés másolatát adja vissza behelyettesített Value/Locator/TargetLocator/FallbackLocator
    /// mezőkkel. Ha nincs benne helyőrző, magát az eredeti lépést adja vissza (nincs másolás).
    /// Az eredeti lépés sosem módosul — a lépéslistában és a mentett XML-ben a {{név}} marad.
    /// </summary>
    public TestStep ResolveStep(TestStep step) => ElementCatalog.Resolve(ResolveTokens(step));

    private TestStep ResolveTokens(TestStep step)
    {
        if (!HasToken(step))
            return step;

        var clone = CloneStep(step);
        clone.Value = Resolve(step.Value);
        clone.Locator = Resolve(step.Locator);
        clone.TargetLocator = Resolve(step.TargetLocator);
        clone.FallbackLocator = Resolve(step.FallbackLocator);
        return clone;
    }

    /// <summary>Egyetlen változó mintaértéke az előnézethez — nem fogyaszt számlálót.</summary>
    public static string Preview(TestVariable variable)
    {
        if (string.IsNullOrWhiteSpace(variable.Name))
            return "";

        var run = new TemplateRun(new[] { variable });
        return run.Resolve("{{" + variable.Name.Trim() + "}}") ?? "";
    }

    /// <summary>Azon helyőrző-nevek, amelyek sem a megadott változók, sem a beépítettek között nincsenek.</summary>
    public static IReadOnlyList<string> FindUnknownVariables(IEnumerable<TestStep> steps, IEnumerable<TestVariable> variables)
    {
        var known = new HashSet<string>(
            variables.Where(v => !string.IsNullOrWhiteSpace(v.Name)).Select(v => v.Name.Trim()),
            StringComparer.OrdinalIgnoreCase);

        // Az "Érték mentése változóba" lépések által futás közben létrehozott nevek is ismertnek számítanak.
        var stepList = steps.ToList();
        foreach (var capture in stepList.Where(s => s.Action == AT.Core.Assertions.CaptureEngine.ActionName))
        {
            var captured = AT.Core.Assertions.CaptureEngine.ParseName(capture.Value);
            if (captured.Length > 0)
                known.Add(captured);
        }

        var unknown = new List<string>();
        foreach (var step in stepList)
        {
            foreach (var text in new[] { step.Value, step.Locator, step.TargetLocator, step.FallbackLocator })
            {
                if (string.IsNullOrEmpty(text))
                    continue;

                foreach (Match m in TokenRegex.Matches(text))
                {
                    var name = m.Groups[1].Value;
                    if (!known.Contains(name) && !BuiltInNames.Contains(name)
                        && !unknown.Contains(name, StringComparer.OrdinalIgnoreCase))
                    {
                        unknown.Add(name);
                    }
                }
            }
        }

        return unknown;
    }

    /// <summary>
    /// Azok a futás közben kiolvasott változók, amelyeket egy lépés még azelőtt használ, hogy egy „Érték mentése változóba” lépés
    /// (a listában előtte) kiolvasta volna őket. A <paramref name="startIndex"/>-nél kezdődő futásra vizsgál; az
    /// <paramref name="alreadyKnown"/> nevek (a teszt megnyitott állapotában már kiolvasott értékek) rendben vannak.
    /// Csak figyelmeztetésre való: az ugrások miatt a tényleges sorrend eltérhet a lista sorrendjétől.
    /// </summary>
    public static IReadOnlyList<string> FindUsedBeforeCapture(IReadOnlyList<TestStep> steps, int startIndex, IEnumerable<string> alreadyKnown)
    {
        var captureNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var s in steps.Where(s => s.Action == AT.Core.Assertions.CaptureEngine.ActionName))
        {
            var n = AT.Core.Assertions.CaptureEngine.ParseName(s.Value);
            if (n.Length > 0)
                captureNames.Add(n);
        }

        var available = new HashSet<string>(alreadyKnown, StringComparer.OrdinalIgnoreCase);
        var problems = new List<string>();

        for (var i = Math.Max(0, startIndex); i < steps.Count; i++)
        {
            var step = steps[i];
            if (step.Skip)
                continue;

            var fields = step.Action == AT.Core.Assertions.CaptureEngine.ActionName
                ? new[] { step.Locator, step.TargetLocator, step.FallbackLocator }
                : new[] { step.Value, step.Locator, step.TargetLocator, step.FallbackLocator };

            foreach (var text in fields)
            {
                if (string.IsNullOrEmpty(text))
                    continue;

                foreach (Match m in TokenRegex.Matches(text))
                {
                    var name = m.Groups[1].Value;
                    if (captureNames.Contains(name) && !available.Contains(name)
                        && !problems.Contains(name, StringComparer.OrdinalIgnoreCase))
                    {
                        problems.Add(name);
                    }
                }
            }

            if (step.Action == AT.Core.Assertions.CaptureEngine.ActionName)
            {
                var n = AT.Core.Assertions.CaptureEngine.ParseName(step.Value);
                if (n.Length > 0)
                    available.Add(n);
            }
        }

        return problems;
    }

    public static bool IsValidName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return false;

        foreach (var c in name.Trim())
        {
            if (!(char.IsLetterOrDigit(c) || c == '_'))
                return false;
        }

        return true;
    }

    private static bool HasToken(TestStep s) =>
        (s.Value?.Contains("{{", StringComparison.Ordinal) ?? false)
        || (s.Locator?.Contains("{{", StringComparison.Ordinal) ?? false)
        || (s.TargetLocator?.Contains("{{", StringComparison.Ordinal) ?? false)
        || (s.FallbackLocator?.Contains("{{", StringComparison.Ordinal) ?? false);

    private string? ResolveToken(string name, string? arg)
    {
        if (_variables.TryGetValue(name, out var variable))
        {
            // A futás közben kiolvasott változónak addig nincs értéke, amíg a kiolvasó lépés le nem futott — a helyőrző marad.
            if (variable.Type == TestVariableType.Captured)
                return null;

            return BuildValue(variable);
        }

        return name.ToLowerInvariant() switch
        {
            "datum" => FormatDate(arg, "yyyyMMdd"),
            "ido" => FormatDate(arg, "HHmmss"),
            "datumido" => FormatDate(arg, "yyyyMMdd_HHmmss"),
            "uuid" => Uuid(ParseLength(arg, 32)),
            "veletlen" => RandomText(ParseLength(arg, 6), AlphaNumeric),
            "szam" => RandomText(ParseLength(arg, 6), "0123456789"),
            _ => null
        };
    }

    private string BuildValue(TestVariable v)
    {
        var core = v.Type switch
        {
            TestVariableType.Counter => NextCounter(v),
            TestVariableType.DateTime => FormatDate(v.Format, "yyyyMMddHHmmss"),
            TestVariableType.Random => RandomText(Math.Clamp(v.Length, 1, 200), AlphaNumeric),
            TestVariableType.RandomNumber => RandomText(Math.Clamp(v.Length, 1, 200), "0123456789"),
            TestVariableType.Uuid => Guid.NewGuid().ToString("N"),
            TestVariableType.Fixed => v.FixedValue ?? "",
            _ => ""
        };

        return v.Type == TestVariableType.Fixed ? core : (v.Prefix ?? "") + core + (v.Suffix ?? "");
    }

    private string NextCounter(TestVariable v)
    {
        // Egy futáson belül minden hivatkozás ugyanazt a számot kapja (a _cache gondoskodik róla),
        // de a számláló csak egyszer lép: a következő futás a "használt + 1"-gyel indul.
        var current = v.NextValue;
        _counterNext[v.Name.Trim()] = current + 1;
        var text = current.ToString(CultureInfo.InvariantCulture);

        // Minta (pl. "########-4-02"): a '#' jelek a számláló számjegyei (jobbról töltődnek, bevezető nullákkal),
        // minden más karakter változatlanul kerül be. Ha a szám hosszabb, a felesleg a minta elejére kerül.
        if (!string.IsNullOrWhiteSpace(v.Format) && v.Format.Contains('#'))
            return ApplyCounterPattern(v.Format.Trim(), text);

        return v.Padding > 0 ? text.PadLeft(Math.Min(v.Padding, 40), '0') : text;
    }

    private static string ApplyCounterPattern(string pattern, string digits)
    {
        var slots = pattern.Count(ch => ch == '#');
        var extra = digits.Length > slots ? digits.Substring(0, digits.Length - slots) : "";
        var padded = digits.Length > slots ? digits.Substring(digits.Length - slots) : digits.PadLeft(slots, '0');

        var sb = new System.Text.StringBuilder();
        var index = 0;
        var first = true;
        foreach (var ch in pattern)
        {
            if (ch == '#')
            {
                if (first)
                {
                    sb.Append(extra);
                    first = false;
                }
                sb.Append(padded[index++]);
            }
            else
            {
                sb.Append(ch);
            }
        }
        return sb.ToString();
    }

    private string FormatDate(string? format, string fallback)
    {
        var f = string.IsNullOrWhiteSpace(format) ? fallback : format.Trim();
        try
        {
            return _now.ToString(f, CultureInfo.InvariantCulture);
        }
        catch (FormatException)
        {
            return _now.ToString(fallback, CultureInfo.InvariantCulture);
        }
    }

    private static int ParseLength(string? arg, int fallback) =>
        int.TryParse(arg, NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n > 0
            ? Math.Min(n, 200)
            : fallback;

    private static string Uuid(int length)
    {
        var sb = new StringBuilder();
        while (sb.Length < length)
            sb.Append(Guid.NewGuid().ToString("N"));
        return sb.ToString(0, Math.Min(length, sb.Length));
    }

    private static string RandomText(int length, string alphabet)
    {
        var chars = new char[length];
        for (var i = 0; i < length; i++)
            chars[i] = alphabet[Random.Shared.Next(alphabet.Length)];
        return new string(chars);
    }

    private static TestStep CloneStep(TestStep s) => new()
    {
        Id = s.Id,
        Name = s.Name,
        Target = s.Target,
        Action = s.Action,
        Locator = s.Locator,
        LocatorType = s.LocatorType,
        Value = s.Value,
        TargetLocator = s.TargetLocator,
        TargetLocatorType = s.TargetLocatorType,
        ElementIndex = s.ElementIndex,
        TimeoutSeconds = s.TimeoutSeconds,
        WaitStrategy = s.WaitStrategy,
        ContinueOnError = s.ContinueOnError,
        ExpectFailure = s.ExpectFailure,
        AlwaysRun = s.AlwaysRun,
        MaxDurationSeconds = s.MaxDurationSeconds,
        Skip = s.Skip,
        RetryCount = s.RetryCount,
        DelayAfterSeconds = s.DelayAfterSeconds,
        CapturedValue = s.CapturedValue,
        FallbackLocator = s.FallbackLocator,
        FallbackLocatorType = s.FallbackLocatorType,
        Label = s.Label,
        OnSuccessGoToLabel = s.OnSuccessGoToLabel,
        OnFailureGoToLabel = s.OnFailureGoToLabel,
        Note = s.Note
    };
}

/// <summary>Egy változó neve, aktuális (maszkolt) értéke és eredete — töréspontnál a felületen jelenik meg.</summary>
public sealed record VariableSnapshot(string Name, string Value, string Kind, bool HasValue = true);
