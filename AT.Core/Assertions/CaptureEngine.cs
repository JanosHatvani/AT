using System.Text.RegularExpressions;

namespace AT.Core.Assertions;

/// <summary>
/// Az "Érték mentése változóba" lépés (StoreText) segédje. A lépés Érték mezője:
///   valtozonev            → az elem teljes szövege kerül a változóba
///   valtozonev;regex      → a reguláris kifejezés első találata (ha van csoport, az első csoport)
/// Példa: dokszam;BT-\d+   →   "A bizonylat száma: BT-00123 létrejött"  →  BT-00123
/// </summary>
public static class CaptureEngine
{
    public const string ActionName = "StoreText";

    /// <summary>A változó neve az Érték mezőből (a ';' előtti rész).</summary>
    public static string ParseName(string? spec)
    {
        if (string.IsNullOrWhiteSpace(spec))
            return "";

        var i = spec.IndexOf(';');
        return (i < 0 ? spec : spec[..i]).Trim();
    }

    /// <summary>A reguláris kifejezés az Érték mezőből (a ';' utáni rész), vagy null.</summary>
    public static string? ParsePattern(string? spec)
    {
        if (string.IsNullOrWhiteSpace(spec))
            return null;

        var i = spec.IndexOf(';');
        if (i < 0)
            return null;

        var pattern = spec[(i + 1)..].Trim();
        return pattern.Length == 0 ? null : pattern;
    }

    /// <summary>
    /// Kinyeri a mentendő értéket az elem szövegéből. Sikernél null-t ad vissza (és beállítja a
    /// <paramref name="value"/>-t), hibánál a hiba szövegét — így közvetlenül használható a
    /// AssertionEngine.Poll ellenőrző függvényeként, ami a timeouton belül újrapróbálja.
    /// </summary>
    public static string? TryExtract(string? elementText, string? spec, out string? value)
    {
        value = null;
        var text = (elementText ?? string.Empty).Trim();
        if (text.Length == 0)
            return "Az elem szövege üres.";

        var pattern = ParsePattern(spec);
        if (pattern is null)
        {
            value = text;
            return null;
        }

        try
        {
            var m = Regex.Match(text, pattern, RegexOptions.CultureInvariant, TimeSpan.FromSeconds(2));
            if (!m.Success)
                return $"A szöveg nem illeszkedik a mintára ({pattern}): „{text}”.";

            value = (m.Groups.Count > 1 && m.Groups[1].Success ? m.Groups[1].Value : m.Value).Trim();
            return value.Length == 0 ? "A minta üres értéket talált." : null;
        }
        catch (ArgumentException ex)
        {
            return "Érvénytelen reguláris kifejezés: " + ex.Message;
        }
    }
}
