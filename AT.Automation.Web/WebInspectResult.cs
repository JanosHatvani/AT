namespace AT.Automation.Web;

/// <summary>Az utoljára az egér alatt lévő DOM-elem adatai — a böngészőbe injektált JS adja vissza JSON-ként.</summary>
public sealed class WebInspectResult
{
    public string Tag { get; set; } = "";

    /// <summary>Az elemben látható adat (beviteli mezőnél az érték, egyébként a megjelenő szöveg).</summary>
    public string Text { get; set; } = "";
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string ClassName { get; set; } = "";
    public string XPath { get; set; } = "";

    // 1-alapú index (1 = első találat) + összes találat, attribútumonként — ugyanaz a
    // szerep, mint a MobileElementInfo-nál: megmutatja, hányadik egyező elem az, amire
    // rákattintottunk.
    public int IdMatchIndex { get; set; }
    public int IdMatchCount { get; set; }
    public int NameMatchIndex { get; set; }
    public int NameMatchCount { get; set; }
    public int ClassNameMatchIndex { get; set; }
    public int ClassNameMatchCount { get; set; }

    /// <summary>További jelöltek (CSS, szöveg-alapú XPath, címke-alapú XPath, link szöveg, data-testid ...).
    /// A böngészőben a JS ellenőrzi, hogy mindegyik valóban erre az elemre illeszkedik.</summary>
    public List<WebInspectExtra> Extras { get; set; } = new();
}

public sealed class WebInspectExtra
{
    /// <summary>A LocatorType enum neve: Id, Name, ClassName, XPath, CssSelector, LinkText.</summary>
    public string Type { get; set; } = "";
    public string Label { get; set; } = "";
    public string Value { get; set; } = "";
    public int MatchIndex { get; set; }
    public int MatchCount { get; set; }
}
