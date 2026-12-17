using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;

namespace AT.Core.Assertions;

/// <summary>Ellenőrző (assert) lépés sikertelensége. A ViewModel-ek ezt is sima hibás lépésként kezelik.</summary>
public sealed class AssertionFailedException : Exception
{
    public AssertionFailedException(string message) : base(message) { }
}

/// <summary>Két képernyőkép összehasonlításának eredménye.</summary>
public sealed record ScreenshotDiffResult(bool SizeMismatch, double DifferentPercent, byte[]? DiffPng);

/// <summary>
/// Driver-független ellenőrző logika (szöveg, szám, URL, képernyőkép). A driverek csak az
/// aktuális értéket adják át, az összehasonlítás és az újrapróbálás itt van — így a három
/// modul (Web/Desktop/Mobil) ugyanúgy viselkedik.
/// </summary>
public static class AssertionEngine
{
    /// <summary>A WPF-es képösszehasonlító; az App indulásakor kell beállítani (lásd WpfScreenshotComparer.Register).</summary>
    public static Func<byte[], byte[], ScreenshotDiffResult>? ScreenshotComparer { get; set; }

    /// <summary>
    /// Az alapképek mappáját megadó függvény (az App állítja be, a Beállításokból). Minden
    /// használatkor újra lekérdezzük, így a Beállítások módosítása azonnal érvényesül.
    /// </summary>
    public static Func<string>? BaselineFolderProvider { get; set; }

    /// <summary>Az alapképek (baseline) mappája.</summary>
    public static string BaselineFolder => BaselineFolderProvider?.Invoke() ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AT Studio", "Baselines");

    // ---------- újrapróbálás ----------

    /// <summary>
    /// Addig ismétli a check-et, amíg null-t (= rendben) nem ad, vagy le nem jár az idő.
    /// A check hibaüzenetet ad vissza, ha az állítás még nem teljesül. A kivétel (pl. az elem
    /// még nincs ott) szintén "még nem teljesül"-nek számít.
    /// </summary>
    public static void Poll(TimeSpan timeout, Func<string?> check)
    {
        var deadline = DateTime.UtcNow + timeout;
        string? last;
        while (true)
        {
            try { last = check(); }
            catch (Exception ex) { last = ex.Message; }

            if (last is null)
                return;

            if (DateTime.UtcNow >= deadline)
                throw new AssertionFailedException(last);

            Thread.Sleep(250);
        }
    }

    // ---------- szöveg ----------

    public static string? CheckTextEquals(string? actual, string? expected)
    {
        var a = Normalize(actual);
        var e = Normalize(expected);
        return a == e ? null : $"A szöveg nem egyezik. Várt: „{e}”, kapott: „{a}”.";
    }

    public static string? CheckTextContains(string? actual, string? expected)
    {
        var a = Normalize(actual);
        var e = Normalize(expected);
        return a.Contains(e, StringComparison.Ordinal) ? null : $"A szöveg nem tartalmazza: „{e}”. Kapott: „{a}”.";
    }

    private static string Normalize(string? s)
        => Regex.Replace((s ?? string.Empty).Replace('\u00A0', ' '), @"\s+", " ").Trim();

    // ---------- láthatóság ----------

    public static string? CheckVisible(bool present, bool displayed, string locator)
        => present && displayed ? null : present ? $"Az elem létezik, de nem látható: {locator}" : $"Az elem nem található: {locator}";

    public static string? CheckNotVisible(bool present, bool displayed, string locator)
        => present && displayed ? $"Az elem látható, pedig nem kellene: {locator}" : null;

    // ---------- URL ----------

    /// <summary>Minta: "=teljes url" pontos egyezés, "~regex" reguláris kifejezés, egyébként "tartalmazza".</summary>
    public static string? CheckUrl(string? actual, string? spec)
    {
        var a = actual ?? string.Empty;
        var s = (spec ?? string.Empty).Trim();
        if (s.Length == 0)
            return "Az URL-ellenőrzéshez meg kell adni az értéket.";

        if (s.StartsWith('='))
        {
            var exp = s[1..].Trim();
            return string.Equals(a.TrimEnd('/'), exp.TrimEnd('/'), StringComparison.OrdinalIgnoreCase)
                ? null : $"Az URL nem egyezik. Várt: {exp}, kapott: {a}";
        }

        if (s.StartsWith('~'))
        {
            try
            {
                return Regex.IsMatch(a, s[1..].Trim(), RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1))
                    ? null : $"Az URL nem illeszkedik a mintára ({s[1..].Trim()}). Kapott: {a}";
            }
            catch (ArgumentException ex)
            {
                return $"Érvénytelen reguláris kifejezés: {ex.Message}";
            }
        }

        return a.Contains(s, StringComparison.OrdinalIgnoreCase) ? null : $"Az URL nem tartalmazza: {s}. Kapott: {a}";
    }

    // ---------- szám ----------

    /// <summary>
    /// Feltétel: "=5", "!=3", ">10", ">=10", "&lt;7", "&lt;=7", "10..20" (zárt tartomány), "5" (egyenlő).
    /// Tizedesvessző és pont, ezres tagoló (szóköz, pont, vessző) és pénznem is jöhet a szövegben.
    /// </summary>
    public static string? CheckNumber(string? actualText, string? spec)
    {
        if (!TryParseNumber(actualText, out var actual))
            return $"Nem olvasható ki szám az elem szövegéből: „{Normalize(actualText)}”.";

        var s = (spec ?? string.Empty).Trim();
        if (s.Length == 0)
            return "A számellenőrzéshez meg kell adni a feltételt (pl. >=10).";

        const double eps = 1e-9;

        var range = s.Split("..", StringSplitOptions.TrimEntries);
        if (range.Length == 2 && TryParseNumber(range[0], out var lo) && TryParseNumber(range[1], out var hi))
            return actual >= lo - eps && actual <= hi + eps ? null : $"A szám ({Fmt(actual)}) nincs a(z) {Fmt(lo)}..{Fmt(hi)} tartományban.";

        string op = "=";
        foreach (var candidate in new[] { ">=", "<=", "!=", "==", ">", "<", "=" })
        {
            if (s.StartsWith(candidate, StringComparison.Ordinal)) { op = candidate; s = s[candidate.Length..].Trim(); break; }
        }

        if (!TryParseNumber(s, out var expected))
            return $"Érvénytelen számfeltétel: „{spec}”.";

        var ok = op switch
        {
            ">=" => actual >= expected - eps,
            "<=" => actual <= expected + eps,
            "!=" => Math.Abs(actual - expected) > eps,
            ">" => actual > expected,
            "<" => actual < expected,
            _ => Math.Abs(actual - expected) <= eps
        };

        return ok ? null : $"A szám ({Fmt(actual)}) nem teljesíti a feltételt: {op} {Fmt(expected)}.";
    }

    private static string Fmt(double d) => d.ToString("0.########", CultureInfo.InvariantCulture);

    public static bool TryParseNumber(string? text, out double value)
    {
        value = 0;
        if (string.IsNullOrWhiteSpace(text))
            return false;

        var m = Regex.Match(text.Replace('\u00A0', ' '), @"-?\d[\d \.,]*");
        if (!m.Success)
            return false;

        var raw = m.Value.Trim().TrimEnd('.', ',', ' ').Replace(" ", "");
        var neg = false;
        if (raw.StartsWith('-')) { neg = true; raw = raw[1..]; }

        var lastDot = raw.LastIndexOf('.');
        var lastComma = raw.LastIndexOf(',');
        string normalized;

        if (lastDot >= 0 && lastComma >= 0)
        {
            var decimalSep = lastDot > lastComma ? '.' : ',';
            var thousandSep = decimalSep == '.' ? ',' : '.';
            normalized = raw.Replace(thousandSep.ToString(), "").Replace(decimalSep, '.');
        }
        else if (lastDot >= 0 || lastComma >= 0)
        {
            var sep = lastDot >= 0 ? '.' : ',';
            var count = raw.Count(c => c == sep);
            var after = raw.Length - raw.LastIndexOf(sep) - 1;
            var before = raw.IndexOf(sep);
            // több azonos tagoló, vagy pontosan 3 számjegy rövid előtag után → ezres tagoló
            normalized = count > 1 || (after == 3 && before is >= 1 and <= 3)
                ? raw.Replace(sep.ToString(), "")
                : raw.Replace(sep, '.');
        }
        else
        {
            normalized = raw;
        }

        if (!double.TryParse(normalized, NumberStyles.Float, CultureInfo.InvariantCulture, out value))
            return false;

        if (neg) value = -value;
        return true;
    }

    // ---------- képernyőkép ----------

    /// <summary>
    /// Érték: "név" vagy "név;tolerancia" (a tolerancia a különböző képpontok megengedett aránya %-ban, alap: 1).
    /// Ha még nincs alapkép, az aktuális kép lesz az alapkép és a lépés sikeres.
    /// Eltérésnél a "név.eltérés.png" kerül az alapkép mellé.
    /// </summary>
    public static string? CheckScreenshot(Func<byte[]> capture, string? spec)
    {
        var parts = (spec ?? string.Empty).Split(';', 2, StringSplitOptions.TrimEntries);
        var name = parts[0];
        if (name.Length == 0)
            return "A képernyőkép-ellenőrzéshez meg kell adni az alapkép nevét.";

        var tolerance = 1.0;
        if (parts.Length == 2 && !double.TryParse(parts[1].TrimEnd('%').Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out tolerance))
            return $"Érvénytelen tolerancia: „{parts[1]}”.";

        var safe = string.Concat(name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
        Directory.CreateDirectory(BaselineFolder);
        var baselinePath = Path.Combine(BaselineFolder, safe + ".png");

        var actual = capture();
        if (!File.Exists(baselinePath))
        {
            File.WriteAllBytes(baselinePath, actual);
            return null; // első futás: alapkép létrehozva
        }

        if (ScreenshotComparer is null)
            return "A képösszehasonlító nincs regisztrálva (WpfScreenshotComparer.Register az induláskor).";

        var result = ScreenshotComparer(File.ReadAllBytes(baselinePath), actual);
        if (result.SizeMismatch)
            return $"A képernyőkép mérete eltér az alapképtől ({safe}.png). Töröld az alapképet, ha a változás szándékos.";

        if (result.DifferentPercent <= tolerance)
            return null;

        string? diffNote = null;
        try
        {
            // Az aktuális kép mentése: az Alapkép-kezelőben ezt lehet "elfogadni" új alapképnek.
            File.WriteAllBytes(Path.Combine(BaselineFolder, safe + ".aktuális.png"), actual);
            if (result.DiffPng is not null)
            {
                var diffPath = Path.Combine(BaselineFolder, safe + ".eltérés.png");
                File.WriteAllBytes(diffPath, result.DiffPng);
                diffNote = $" Eltérés-kép: {diffPath}";
            }
        }
        catch { }

        return $"A képernyőkép {result.DifferentPercent:0.##}%-ban tér el az alapképtől (megengedett: {tolerance:0.##}%).{diffNote}";
    }
}