using System.Text;
using System.Text.RegularExpressions;

namespace AT.Core.Contracts;

/// <summary>
/// Billentyű-jelölések a "Szöveg beírása" lépések Érték mezőjében: pl. <c>{ENTER}</c>,
/// <c>{TAB}</c>, <c>admin{TAB}jelszo{ENTER}</c>. Az ismeretlen {valami} szövegként marad.
/// Támogatott: ENTER, TAB, ESC, BACKSPACE, DELETE, UP, DOWN, LEFT, RIGHT, HOME, END, PAGEUP, PAGEDOWN.
/// </summary>
public static class KeyTokens
{
    /// <summary>Egy részlet: vagy szöveg (Text), vagy billentyű (Key, nagybetűs név).</summary>
    public readonly record struct Segment(string? Text, string? Key);

    private static readonly Dictionary<string, char> SeleniumKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        ["ENTER"] = '\uE007',
        ["TAB"] = '\uE004',
        ["ESC"] = '\uE00C',
        ["BACKSPACE"] = '\uE003',
        ["DELETE"] = '\uE017',
        ["UP"] = '\uE013',
        ["DOWN"] = '\uE015',
        ["LEFT"] = '\uE012',
        ["RIGHT"] = '\uE014',
        ["HOME"] = '\uE011',
        ["END"] = '\uE010',
        ["PAGEUP"] = '\uE00E',
        ["PAGEDOWN"] = '\uE00F'
    };

    private static readonly Regex TokenRegex = new(
        @"\{(" + string.Join("|", SeleniumKeys.Keys) + @")\}",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>Van-e az értékben legalább egy billentyű-jelölés.</summary>
    public static bool HasTokens(string? value)
        => !string.IsNullOrEmpty(value) && TokenRegex.IsMatch(value);

    /// <summary>Selenium/Appium SendKeys-nek átadható szöveg: a jelölések a megfelelő speciális karakterre cserélődnek.</summary>
    public static string ToSeleniumKeys(string? value)
        => string.IsNullOrEmpty(value)
            ? string.Empty
            : TokenRegex.Replace(value, m => SeleniumKeys[m.Groups[1].Value].ToString());

    /// <summary>Szöveg- és billentyű-részletekre bontás (a Desktop driver használja).</summary>
    public static IReadOnlyList<Segment> Parse(string? value)
    {
        var result = new List<Segment>();
        if (string.IsNullOrEmpty(value))
            return result;

        var last = 0;
        foreach (Match m in TokenRegex.Matches(value))
        {
            if (m.Index > last)
                result.Add(new Segment(value.Substring(last, m.Index - last), null));
            result.Add(new Segment(null, m.Groups[1].Value.ToUpperInvariant()));
            last = m.Index + m.Length;
        }
        if (last < value.Length)
            result.Add(new Segment(value.Substring(last), null));
        return result;
    }
}
