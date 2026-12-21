namespace AT.Core.Assertions;

/// <summary>Az ellenőrző (Assert…) lépések Érték-mezőjének formátum-súgója a felülethez.</summary>
public static class AssertionHints
{
    public static string? For(string? actionName) => actionName switch
    {
        "AssertText" => "A szöveg pontosan ennyi legyen (a szóközök egységesítve).",
        "AssertTextContains" => "A szöveg tartalmazza ezt a részletet.",
        "AssertNumber" => "Feltétel: >=10   <5   =42   !=0   10..20   (az elem szövegéből olvassa a számot, pl. 1 234,50 Ft)",
        "AssertUrl" => "részlet = tartalmazza   =https://x.hu/a = pontos egyezés   ~^https://x\\.hu/.* = reguláris kifejezés",
        "AssertScreenshot" => "alapkep-nev   vagy   alapkep-nev;2   (2% eltérés megengedett). Első futásnál az alapkép létrejön.",
        "AssertVisible" or "AssertNotVisible" => "Nem kell érték, csak lokátor.",
        "StoreText" => "valtozonev (teljes szöveg)   valtozonev@attributum (pl. href, value)   valtozonev#2 (2. sor/cella)   valtozonev;regex (pl. dokszam;BT-\\d+). A változó a következő lépésekben {{valtozonev}} néven használható.",
        "RunMacro" => "A makró neve a Makrók oldalról (pl. Bejelentkezés). A makró a teszt változóit használja.",
        _ => null
    };
}
