namespace AT.Automation.Desktop;

/// <summary>
/// A régi Winium-alapú WDMethods.cs teljes funkciókészlete, FlaUI (UIA3) alapon.
/// A duplikált "attribútum-kiolvasó" metódusok (ElementCheck, ValueReadAndParse,
/// GetTextFromSelectedElement — mind ugyanazt csinálta) egyetlen ReadAttribute
/// lépéssé lettek összevonva. A lokátor a megosztott AT.Core.Contracts.LocatorType-ot
/// használja: Id → AutomationId, Name → Name property, ClassName → ClassName property,
/// XPath → FlaUI beépített XPath-kereséssel az elem-fán.
/// </summary>
public enum DesktopStepAction
{
    /// <summary>Új alkalmazás indítása — az Érték mezőben az .exe elérési útja.</summary>
    LaunchApp,

    /// <summary>Csatlakozás egy már futó alkalmazás ablakához — az Érték mezőben az ablak címe.</summary>
    AttachToWindow,

    Click,
    DoubleClick,
    RightClick,

    /// <summary>Szövegbeviteli mező tartalmának beállítása.</summary>
    SetText,

    Clear,
    Hover,

    /// <summary>Legördülő lista kinyitása és egy elem kiválasztása név alapján (régi ScrollToElementAndClick).</summary>
    SelectComboBoxItem,

    DragAndDrop,

    /// <summary>Egy tulajdonság kiolvasása és megjelenítése toast-üzenetben (régi ElementCheck / ValueReadAndParse / GetTextFromSelectedElement).</summary>
    ReadAttribute,

    /// <summary>Fix várakozás (mp) a Timeout mező alapján.</summary>
    Wait,

    WaitVisible,
    WaitEnabled,

    /// <summary>Látható ÉS elérhető egyszerre (Selenium "clickable" megfelelője).</summary>
    WaitClickable,

    /// <summary>Az elem megjelenik a fában (láthatóságtól függetlenül).</summary>
    WaitPresent,

    /// <summary>Az elem eltűnik a fából.</summary>
    WaitAbsent,

    /// <summary>Kiválasztott állapotba kerül (SelectionItem minta).</summary>
    WaitSelected,

    WaitHasText,
    WaitHasValue,
    WaitHasClass,

    /// <summary>Az Érték mezőben "attribútum=érték" formátumban, pl. IsEnabled=True</summary>
    WaitHasAttribute,

    /// <summary>Az elindított/csatolt alkalmazás bezárása.</summary>
    Close,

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