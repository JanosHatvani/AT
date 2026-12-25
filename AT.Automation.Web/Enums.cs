namespace AT.Automation.Web;

public enum BrowserType
{
    Chrome,
    Firefox,
    Edge
}

/// <summary>
/// A régi WebMethods.cs összes egyedi műveletét lefedi (a duplikált, egymással
/// azonos viselkedésű wait-variánsokat összevonva). A driver-verzió-ellenőrzés és
/// a kézi Tools-mappás driver-kezelés megszűnt — ezt a Selenium Manager végzi.
/// </summary>
public enum WebStepAction
{
    Navigate,
    Click,
    DoubleClick,
    RightClick,
    SendKeys,
    Clear,
    Hover,
    SelectByText,
    SelectByValue,
    DragAndDrop,

    /// <summary>Fix várakozás (mp) — a régi Pause() 1000 mp-es hardcode-olt hibája helyett konfigurálható.</summary>
    Wait,

    WaitVisible,
    WaitClickable,
    WaitPresent,
    WaitAbsent,
    WaitHasText,

    /// <summary>Az Érték mezőben "attribútum=érték" formátumban, pl. data-state=active</summary>
    WaitHasAttribute,

    WaitHasClass,
    WaitHasValue,

    /// <summary>Az Érték mezőben "css-tulajdonság=érték" formátumban, pl. display=block</summary>
    WaitHasCssValue,

    WaitHasStyle,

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

    /// <summary>Az aktuális URL — Érték: részlet, "=pontos" vagy "~regex".</summary>
    AssertUrl,

    /// <summary>Makró futtatása (közös lépéssorozat) — az Érték mezőben a makró neve a Makrók oldalról.</summary>
    RunMacro,

    /// <summary>Érték mentése változóba: az elem szövegét futás közben egy változóba teszi, amit a következő lépések {{név}} helyőrzővel használhatnak. Érték: "valtozonev" vagy "valtozonev;regex".</summary>
    StoreText,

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