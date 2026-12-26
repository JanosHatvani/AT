using System.Globalization;
using System.Windows.Data;

namespace AT.App.Converters;

/// <summary>
/// A lépés-műveletek (Web, Desktop, Mobil) magyar megnevezése a „Művelet” listában. Az enum értékének nevéből dolgozik,
/// így mindhárom modulra érvényes; ismeretlen névnél az eredeti név jelenik meg.
/// </summary>
public sealed class StepActionLabelConverter : IValueConverter
{
    public static readonly StepActionLabelConverter Instance = new();

    private static readonly Dictionary<string, string> Labels = new(StringComparer.Ordinal)
    {
        ["LaunchApp"] = "Alkalmazás indítása",
        ["AttachToWindow"] = "Csatlakozás ablakhoz",
        ["Navigate"] = "Navigálás (URL megnyitása)",
        ["Click"] = "Kattintás",
        ["DoubleClick"] = "Dupla kattintás",
        ["RightClick"] = "Jobb kattintás",
        ["LongPress"] = "Hosszú nyomás",
        ["PressBack"] = "Vissza gomb",
        ["SendKeys"] = "Szöveg beírása",
        ["SetText"] = "Szöveg beírása",
        ["Clear"] = "Mező ürítése",
        ["Hover"] = "Rámutatás",
        ["Swipe"] = "Képernyő húzása (swipe)",
        ["ScrollToElement"] = "Görgetés az elemig",
        ["ReadAttribute"] = "Tulajdonság kiolvasása",
        ["SelectComboBoxItem"] = "Lenyíló lista elemének kiválasztása",
        ["SelectByText"] = "Kiválasztás szöveg alapján",
        ["SelectByValue"] = "Kiválasztás érték alapján",
        ["DragAndDrop"] = "Áthúzás (drag & drop)",
        ["Wait"] = "Várakozás (fix idő)",
        ["WaitVisible"] = "Várakozás: látható lesz",
        ["WaitEnabled"] = "Várakozás: engedélyezett lesz",
        ["WaitClickable"] = "Várakozás: kattintható lesz",
        ["WaitPresent"] = "Várakozás: megjelenik",
        ["WaitAbsent"] = "Várakozás: eltűnik",
        ["WaitSelected"] = "Várakozás: kijelölt lesz",
        ["WaitHasText"] = "Várakozás: szöveg egyezik",
        ["WaitHasValue"] = "Várakozás: érték egyezik",
        ["WaitHasClass"] = "Várakozás: CSS osztály egyezik",
        ["WaitHasAttribute"] = "Várakozás: attribútum egyezik",
        ["WaitHasCssValue"] = "Várakozás: CSS érték egyezik",
        ["WaitHasStyle"] = "Várakozás: stílus egyezik",
        ["Close"] = "Bezárás",
        ["StopEmulator"] = "Emulátor leállítása",
        ["AssertText"] = "Ellenőrzés: szöveg egyezik",
        ["AssertTextContains"] = "Ellenőrzés: szöveg tartalmazza",
        ["AssertVisible"] = "Ellenőrzés: látható",
        ["AssertNotVisible"] = "Ellenőrzés: nem látható",
        ["AssertNumber"] = "Ellenőrzés: szám",
        ["AssertScreenshot"] = "Ellenőrzés: képernyőkép egyezik",
        ["AssertUrl"] = "Ellenőrzés: URL",
        ["RunMacro"] = "Makró futtatása",
        ["StoreText"] = "Érték mentése változóba",
        ["TapPoint"] = "Koppintás a képernyő pontjára",
        ["LongPressPoint"] = "Hosszú nyomás a képernyő pontján",
        ["SwipePoints"] = "Húzás ponttól pontig",
        ["PinchOpen"] = "Széthúzás (nagyítás)",
        ["PinchClose"] = "Összehúzás (kicsinyítés)",
        ["IfVisible"] = "Feltétel: ha látszik",
        ["IfNotVisible"] = "Feltétel: ha nem látszik",
        ["RepeatTimes"] = "Ciklus: ismétlés N-szer",
        ["WhileVisible"] = "Ciklus: amíg látszik",
        ["EndBlock"] = "Blokk vége"
    };

    public static string Label(string? name)
        => name is not null && Labels.TryGetValue(name, out var label) ? label : name ?? "";

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => Label(value?.ToString());

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}
