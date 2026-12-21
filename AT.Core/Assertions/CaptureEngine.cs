using System.Text.RegularExpressions;

namespace AT.Core.Assertions;

/// <summary>
/// Az "Érték mentése változóba" lépés (StoreText) segédje. A lépés Érték mezője:
///
///   valtozonev                      az elem teljes szövege kerül a változóba
///   valtozonev@attributum           az elem megadott attribútuma / tulajdonsága (pl. href, value, AutomationId)
///   valtozonev#2                    az elem szövegének 2. sora / cellája (sortörés vagy tabulátor választja el) — táblázatsornál
///   valtozonev;regex                a kiolvasott szövegből a reguláris kifejezés első találata (ha van csoport, az első csoport)
///
/// Kombinálható ebben a sorrendben: valtozonev@attributum#2;regex.
/// Példa: dokszam;BT-\d+   →   "A bizonylat száma: BT-00123 létrejött"  →  BT-00123
/// </summary>
public static class CaptureEngine
{
    public const string ActionName = "StoreText";

    private static readonly Regex HeadRegex = new(
        @"^\s*([\p{L}\p{N}_]+)\s*(?:@\s*([^#;]+?))?\s*(?:#\s*(\d+))?\s*$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>Az Érték mező értelmezett részei.</summary>
    public readonly record struct Spec(string Name, string? Attribute, int Index, string? Pattern, bool IsValid);

    public static Spec Parse(string? spec)
    {
        if (string.IsNullOrWhiteSpace(spec))
            return new Spec("", null, 0, null, false);

        string head = spec, pattern = "";
        var semi = spec.IndexOf(';');
        if (semi >= 0)
        {
            head = spec[..semi];
            pattern = spec[(semi + 1)..].Trim();
        }

        var m = HeadRegex.Match(head);
        if (!m.Success)
            return new Spec(head.Trim(), null, 0, pattern.Length == 0 ? null : pattern, false);

        var attr = m.Groups[2].Success ? m.Groups[2].Value.Trim() : null;
        var index = m.Groups[3].Success && int.TryParse(m.Groups[3].Value, out var n) ? n : 0;
        return new Spec(m.Groups[1].Value, string.IsNullOrEmpty(attr) ? null : attr, index,
            pattern.Length == 0 ? null : pattern, true);
    }

    /// <summary>A változó neve az Érték mezőből.</summary>
    public static string ParseName(string? spec) => Parse(spec).Name;

    /// <summary>A reguláris kifejezés az Érték mezőből, vagy null.</summary>
    public static string? ParsePattern(string? spec) => Parse(spec).Pattern;

    /// <summary>Csak az elem szövegéből dolgozik (attribútum nélkül) — lásd a másik túlterhelést.</summary>
    public static string? TryExtract(string? elementText, string? spec, out string? value)
        => TryExtract(elementText, null, spec, out value);

    /// <summary>
    /// Kinyeri a mentendő értéket. Sikernél null-t ad vissza (és beállítja a <paramref name="value"/>-t), hibánál a hiba szövegét —
    /// így közvetlenül használható az AssertionEngine.Poll ellenőrző függvényeként (a timeouton belül újrapróbálja).
    /// <paramref name="attributeReader"/>: az attribútum olvasása az elemből (null, ha az adott célnál nincs ilyen).
    /// </summary>
    public static string? TryExtract(string? elementText, Func<string, string?>? attributeReader, string? spec, out string? value)
    {
        value = null;
        var parsed = Parse(spec);
        if (!parsed.IsValid)
            return "Érvénytelen Érték: a formátum valtozonev[@attributum][#sorszam][;regex].";

        string? source;
        if (parsed.Attribute is not null)
        {
            if (attributeReader is null)
                return "Ennél a modulnál az attribútum-olvasás nem érhető el.";

            source = attributeReader(parsed.Attribute);
            if (string.IsNullOrWhiteSpace(source))
                return $"Az elem „{parsed.Attribute}” attribútuma üres vagy nem létezik.";
        }
        else
        {
            source = elementText;
        }

        var text = (source ?? string.Empty).Trim();
        if (text.Length == 0)
            return "Az elem szövege üres.";

        if (parsed.Index > 0)
        {
            var parts = Regex.Split(text, @"[\r\n\t]+")
                .Select(p => p.Trim())
                .Where(p => p.Length > 0)
                .ToList();

            if (parsed.Index > parts.Count)
                return $"Az elem szövegében csak {parts.Count} sor/cella van, a(z) {parsed.Index}. nem található: „{text}”.";

            text = parts[parsed.Index - 1];
        }

        if (parsed.Pattern is null)
        {
            value = text;
            return null;
        }

        try
        {
            var m = Regex.Match(text, parsed.Pattern, RegexOptions.CultureInvariant, TimeSpan.FromSeconds(2));
            if (!m.Success)
                return $"A szöveg nem illeszkedik a mintára ({parsed.Pattern}): „{text}”.";

            value = (m.Groups.Count > 1 && m.Groups[1].Success ? m.Groups[1].Value : m.Value).Trim();
            return value.Length == 0 ? "A minta üres értéket talált." : null;
        }
        catch (ArgumentException ex)
        {
            return "Érvénytelen reguláris kifejezés: " + ex.Message;
        }
    }
}
