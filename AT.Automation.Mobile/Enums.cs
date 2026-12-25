namespace AT.Automation.Mobile;


// Appium (UiAutomator2) alapú Android-automatizálás lépései. A korábbi kódban ez
// csak részben volt megírva (emulátor-indítás, alap kattintás/beírás) — ez a modul
// azt fejezi be és egészíti ki egy teljes lépéskészletre, a Web/Desktop modulokkal
// azonos mintát követve. A lokátor a megosztott AT.Core.Contracts.LocatorType-ot
// használja: Id → resource-id, AccessibilityId → content-desc, ClassName, XPath.

public enum MobileStepAction
{
    //// Android emulátor indítása — az Érték mezőben az AVD neve.
    //StartEmulator,

    // APK telepítése (ha kell) és az alkalmazás indítása — az Érték mezőben az .apk elérési útja.
    LaunchApp,

    Click,

    // Hosszan nyomás (touch & hold).
    LongPress,

    PressBack,
    SendKeys,
    Clear,

    // Teljes képernyős húzás — az Érték mezőben: Up / Down / Left / Right.
    Swipe,

    // Ismételt felfelé húzás, amíg az elem meg nem jelenik.
    ScrollToElement,

    // Egy tulajdonság kiolvasása és megjelenítése toast-üzenetben.
    ReadAttribute,

    // Fix várakozás (mp) a Timeout mező alapján.
    Wait,

    WaitVisible,
    WaitPresent,
    WaitAbsent,
    WaitHasText,

    // Az Érték mezőben "attribútum=érték" formátumban, pl. checked=true
    WaitHasAttribute,

    // Az alkalmazás/session bezárása (az emulátor tovább fut).
    Close,

    // Az emulátor teljes leállítása.
    StopEmulator,

    // ---- Ellenőrző lépések (assert): a timeouton belül újrapróbálnak, utána hibásnak számítanak ----

    /// <summary>Az elem szövege pontosan egyezik az Értékkel (szóközök normalizálva).</summary>
    AssertText,

    /// <summary>Az elem szövege tartalmazza az Értéket.</summary>
    AssertTextContains,

    /// <summary>Az elem létezik és látható.</summary>
    AssertVisible,

    /// <summary>Az elem nem létezik vagy nem látható.</summary>
    AssertNotVisible,

    /// <summary>Az elem szövegéből kiolvasott szám feltétele az Értékben: &gt;=10, =5, !=0, 10..20</summary>
    AssertNumber,

    /// <summary>Képernyőkép-összehasonlítás alaplappal — Érték: "név" vagy "név;tolerancia%".</summary>
    AssertScreenshot,

    /// <summary>Makró futtatása (közös lépéssorozat) — az Érték mezőben a makró neve a Makrók oldalról.</summary>
    RunMacro,

    /// <summary>Érték mentése változóba: az elem szövegét futás közben egy változóba teszi, amit a következő lépések {{név}} helyőrzővel használhatnak. Érték: "valtozonev" vagy "valtozonev;regex".</summary>
    StoreText,

    // ---- Koordinátás gesztusok (a képernyő relatív pontjaival, 0..1; tizedespont, pontosvesszős elválasztás) ----

    /// <summary>Koppintás egy pontra — Érték: "x;y" (pl. 0.50;0.82).</summary>
    TapPoint,

    /// <summary>Hosszan nyomás egy ponton — Érték: "x;y" vagy "x;y;ezredmásodperc" (alapból 800).</summary>
    LongPressPoint,

    /// <summary>Húzás két pont között — Érték: "x1;y1;x2;y2" vagy "x1;y1;x2;y2;ezredmásodperc" (alapból 300).</summary>
    SwipePoints,

    /// <summary>Nagyítás két ujjal (széthúzás) — Érték: "x;y" vagy "x;y;százalék" (a középpont és a képernyő szélességének hány %-áig húzódjon szét; alapból 40).</summary>
    PinchOpen,

    /// <summary>Kicsinyítés két ujjal (összehúzás) — Érték: mint a PinchOpen.</summary>
    PinchClose,

    // ---- Blokk-lépések (feltétel és ciklus) — a futtató kezeli, a driver nem látja ----

    /// <summary>Ha az elem látszik (az időkorláton belül), a következő "Blokk vége" lépésig tartó lépések lefutnak, különben kimaradnak.</summary>
    IfVisible,

    /// <summary>Ha az elem nem látszik, a blokk lefut, különben kimarad.</summary>
    IfNotVisible,

    /// <summary>A blokk N-szer fut le — az Érték mezőben az ismétlések száma.</summary>
    RepeatTimes,

    /// <summary>A blokk addig ismétlődik, amíg az elem látszik (legfeljebb 200 kör).</summary>
    WhileVisible,

    /// <summary>A blokk vége (az If / Ismételd / Amíg lépés párja).</summary>
    EndBlock
}