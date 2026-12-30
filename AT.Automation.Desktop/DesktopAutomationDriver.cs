using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using AT.Core.Assertions;
using AT.Core.Contracts;
using AT.Core.Models;
using FlaUI.Core;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.Core.Input;
using FlaUI.Core.Tools;
using FlaUI.Core.WindowsAPI;
using System.IO;
using FlaUI.UIA3;

namespace AT.Automation.Desktop;

/// <summary>
/// FlaUI (UIA3) alapú megvalósítás — ez váltja a régi, 2016 óta nem karbantartott
/// Winium-ot, a régi WDMethods.cs teljes funkciókészletével. A StartAsync csak az
/// UI Automation motort inicializálja; a tényleges alkalmazás-indítás vagy egy futó
/// ablakhoz csatlakozás egy-egy lépés (LaunchApp / AttachToWindow) — ugyanúgy, ahogy
/// a Web modulban a Navigate lépés nyitja meg az oldalt a böngészőben.
/// </summary>
public sealed class DesktopAutomationDriver : IAutomationDriver, IDisposable
{
    private UIA3Automation? _automation;
    private Application? _app;
    private Window? _mainWindow;

    /// <summary>Igaz, ha a jelenlegi alkalmazás-folyamatot MI MAGUNK indítottuk (a
    /// NavigateAsync/LaunchApp lépés indította el, mert a folyamat még nem futott) — ha
    /// hamis, egy MÁR KORÁBBAN futó, hozzá csatlakoztatott folyamatról van szó (akár az
    /// AttachOrLaunch csatlakozott hozzá, akár az AttachToWindowAsync). Ez dönti el, hogy
    /// a StopAsync/Dispose ténylegesen bezárja-e az alkalmazást — egy már korábban is
    /// futó, csatlakoztatott programot SOSEM zárunk be automatikusan, csak leválasztjuk
    /// róla a vezérlést, ugyanúgy, ahogy a Web driver teszi a böngészővel.</summary>
    private bool _weLaunchedApp;

    public string PlatformName => "Desktop";

    /// <summary>Igaz, ha van kezelt főablak — akár indított, akár csatolt alkalmazásból.</summary>
    public bool IsRunning => _mainWindow is not null;

    /// <summary>Igaz, ha a LEGUTÓBB végrehajtott lépésnél az elsődleges lokátor nem volt
    /// megtalálható, és a driver a tartalék (FallbackLocator) lokátorral tudta csak
    /// megtalálni az elemet — a ViewModel ezt ellenőrzi minden sikeres ExecuteStepAsync
    /// után, hogy figyelmeztető üzenetet mutasson. Minden ExecuteStepAsync hívás elején
    /// false-ra áll vissza.</summary>
    public bool LastStepUsedFallbackLocator { get; private set; }

    // ===================== FELVEVŐ MÓD (Recorder) =====================
    // FONTOS KORLÁTOZÁS: az alacsony szintű Win32 hook-ok (WH_MOUSE_LL/WH_KEYBOARD_LL)
    // a TELJES KÉPERNYŐN minden kattintást/billentyűleütést elkapnak, nem csak a
    // tesztelt alkalmazáson belülieket — amíg a felvétel aktív, kizárólag a tesztelt
    // alkalmazással érdemes dolgozni, mert MINDEN más ablakra (pl. magára az AT Studio-ra,
    // vagy a Visual Studio-ra) történő kattintás is rögzítésre kerül.

    /// <summary>Egy rögzített akció eseménye — a ViewModel iratkozik fel rá, és minden
    /// egyes tüzelésnél hozzáadja a kapott TestStep-et a lépéslistához. SZINKRON módon,
    /// ugyanazon a szálon tüzel, amelyiken a StartRecording() meghívódott (jellemzően a
    /// WPF UI-szál) — lásd RaiseActionRecorded doksi.</summary>
    public event Action<TestStep>? ActionRecorded;

    public bool IsRecording => _mouseHookHandle != IntPtr.Zero;

    private IntPtr _mouseHookHandle = IntPtr.Zero;
    private IntPtr _keyboardHookHandle = IntPtr.Zero;
    private NativeMethods.LowLevelMouseProc? _mouseProc;
    private NativeMethods.LowLevelKeyboardProc? _keyboardProc;
    private readonly System.Text.StringBuilder _typedBuffer = new();

    /// <summary>Az utolsó bal-kattintás időbélyege (MSLLHOOKSTRUCT.time, Windows-tick,
    /// ms) és képernyő-pozíciója — a dupla kattintás felismeréséhez kell, lásd
    /// IsDoubleClick doksi.</summary>
    private uint _lastLeftClickTime;
    private System.Drawing.Point _lastLeftClickPoint;

    /// <summary>Igaz, amíg a bal egérgomb lenyomva van — a WM_LBUTTONDOWN-nál áll be, a
    /// WM_LBUTTONUP-nál törlődik. A húzás-és-elengedés (drag&amp;drop) felismeréséhez
    /// kell: csak akkor releváns a le-/felengedés közötti elmozdulás, ha közben tényleg
    /// nyomva volt a gomb (nem pl. egy korábbi, már lezárt kattintás után érkező,
    /// összefüggéstelen "up" üzenetnél).</summary>
    private bool _leftButtonIsDown;
    private System.Drawing.Point _leftButtonDownPoint;
    private uint _leftButtonDownTime;

    /// <summary>Az az elem, amihez ÉPP gyűjtjük a begépelt karaktereket — a JELENLEG
    /// FÓKUSZBAN LÉVŐ elem alapján frissül minden billentyűleütésnél (lásd
    /// HandleTypingKeystroke), NEM a legutóbb kattintott elem alapján. Ez azért fontos,
    /// mert a felhasználó Tab-bal, vagy egy már korábban fókuszált mezőbe is gépelhet
    /// kattintás nélkül — a régi, "csak a legutóbbi kattintás számít" logika ezeket az
    /// eseteket kihagyta, és soha nem generált SetText lépést, csak Click-et.</summary>
    private AutomationElement? _typingTargetElement;
    private (string Locator, LocatorType Type, int? ElementIndex)? _typingTargetLocatorInfo;

    /// <summary>Hányszor nyomtak Backspace-t/Delete-t úgy, hogy a _typedBuffer MÁR ÜRES
    /// volt (vagyis nem a MI ÁLTALUNK begépelt karaktert törölték, hanem a mezőben már
    /// korábban is meglévő tartalmat). Ha a felvétel egy adott mezőnél végül úgy zárul
    /// le (FlushTypedBuffer), hogy a puffer üres marad, DE ez a számláló pozitív, az azt
    /// jelzi, hogy a felhasználó a mező korábbi tartalmát törölte ki (Backspace/Delete-
    /// tel, vagy Ctrl+A + törléssel) anélkül, hogy új szöveget írt volna helyette — ezt
    /// "Mező kiürítése" (Clear) lépésként rögzítjük, nem hagyjuk figyelmen kívül.</summary>
    private int _deletionsWhileBufferEmpty;

    /// <summary>Elindítja a felvételt — telepíti az egér- és billentyűzet-hook-okat.
    /// Idempotens: ha már fut, nem csinál semmit. A hook-oknak a hívó szálon (jellemzően
    /// a WPF UI-szálon) kell maradniuk életben, mivel a Win32 hook-üzenetek végfeldolgozása
    /// az adott szál üzenetszivattyúján (a WPF Dispatcher ezt biztosítja) történik.</summary>
    public void StartRecording()
    {
        if (IsRecording)
            return;

        _typedBuffer.Clear();
        _lastLeftClickTime = 0;
        _lastLeftClickPoint = default;
        _leftButtonIsDown = false;
        _leftButtonDownPoint = default;
        _leftButtonDownTime = 0;
        _typingTargetElement = null;
        _typingTargetLocatorInfo = null;
        _deletionsWhileBufferEmpty = 0;

        _mouseProc = MouseHookCallback;
        _keyboardProc = KeyboardHookCallback;

        using var curProcess = Process.GetCurrentProcess();
        using var curModule = curProcess.MainModule!;
        var moduleHandle = NativeMethods.GetModuleHandle(curModule.ModuleName);

        _mouseHookHandle = NativeMethods.SetWindowsHookEx(NativeMethods.WH_MOUSE_LL, _mouseProc, moduleHandle, 0);
        _keyboardHookHandle = NativeMethods.SetWindowsHookEx(NativeMethods.WH_KEYBOARD_LL, _keyboardProc, moduleHandle, 0);

        if (_mouseHookHandle == IntPtr.Zero || _keyboardHookHandle == IntPtr.Zero)
        {
            StopRecording();
            throw new InvalidOperationException("Nem sikerült telepíteni a billentyűzet-/egér-figyelést (Win32 hook hiba).");
        }
    }

    /// <summary>Leállítja a felvételt — eltávolítja a hook-okat, és lezárja (rögzíti) az
    /// esetleg még folyamatban lévő, be nem fejezett szöveg-gépelést.</summary>
    public void StopRecording()
    {
        if (_mouseHookHandle != IntPtr.Zero)
        {
            NativeMethods.UnhookWindowsHookEx(_mouseHookHandle);
            _mouseHookHandle = IntPtr.Zero;
        }

        if (_keyboardHookHandle != IntPtr.Zero)
        {
            NativeMethods.UnhookWindowsHookEx(_keyboardHookHandle);
            _keyboardHookHandle = IntPtr.Zero;
        }

        FlushTypedBuffer();
        _mouseProc = null;
        _keyboardProc = null;
    }

    /// <summary>A bal gomb LENYOMÁSA és FELENGEDÉSE közötti elmozdulásból dönti el, hogy
    /// az adott interakció sima kattintás/dupla kattintás volt-e, vagy húzás-és-elengedés
    /// (drag&amp;drop) — a rendszer saját "húzási küszöbét" (SM_CXDRAG/SM_CYDRAG) használva.
    /// A jobb kattintást (WM_RBUTTONDOWN) továbbra is AZONNAL, a lenyomás pillanatában
    /// rögzítjük — jobb gombos húzás felismerése nincs támogatva, nem jellemző igény.</summary>
    private IntPtr MouseHookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0)
        {
            var msg = wParam.ToInt32();

            try
            {
                if (msg == NativeMethods.WM_LBUTTONDOWN)
                {
                    var hookStruct = Marshal.PtrToStructure<NativeMethods.MSLLHOOKSTRUCT>(lParam);
                    _leftButtonIsDown = true;
                    _leftButtonDownPoint = new System.Drawing.Point(hookStruct.pt.x, hookStruct.pt.y);
                    _leftButtonDownTime = hookStruct.time;
                    // A gépelt szöveget itt SZÁNDÉKOSAN nem zárjuk még le — csak a
                    // WM_LBUTTONUP-nál, amikor már tudjuk, hogy ez tényleg kattintás
                    // vagy húzás volt (nem pl. egy hosszú lenyomva tartás közben történő,
                    // más célú interakció).
                }
                else if (msg == NativeMethods.WM_LBUTTONUP && _leftButtonIsDown)
                {
                    _leftButtonIsDown = false;

                    var hookStruct = Marshal.PtrToStructure<NativeMethods.MSLLHOOKSTRUCT>(lParam);
                    var upPoint = new System.Drawing.Point(hookStruct.pt.x, hookStruct.pt.y);

                    FlushTypedBuffer();

                    var dragThresholdX = NativeMethods.GetSystemMetrics(NativeMethods.SM_CXDRAG);
                    var dragThresholdY = NativeMethods.GetSystemMetrics(NativeMethods.SM_CYDRAG);
                    var isDrag = Math.Abs(upPoint.X - _leftButtonDownPoint.X) > dragThresholdX
                        || Math.Abs(upPoint.Y - _leftButtonDownPoint.Y) > dragThresholdY;

                    if (isDrag)
                    {
                        TryRecordDragAndDrop(_leftButtonDownPoint, upPoint);
                    }
                    else
                    {
                        var isDoubleClick = IsDoubleClick(_leftButtonDownPoint.X, _leftButtonDownPoint.Y, _leftButtonDownTime);
                        TryRecordClick(_leftButtonDownPoint.X, _leftButtonDownPoint.Y, isDoubleClick ? DesktopStepAction.DoubleClick : DesktopStepAction.Click);
                    }
                }
                else if (msg == NativeMethods.WM_RBUTTONDOWN)
                {
                    var hookStruct = Marshal.PtrToStructure<NativeMethods.MSLLHOOKSTRUCT>(lParam);
                    // Az ELŐZŐ mezőbe gépelt (de még le nem zárt) szöveget lezárjuk, mielőtt
                    // az új kattintást feldolgoznánk.
                    FlushTypedBuffer();
                    TryRecordClick(hookStruct.pt.x, hookStruct.pt.y, DesktopStepAction.RightClick);
                }
            }
            catch
            {
                // A felvétel folytatódjon akkor is, ha egy adott esemény feldolgozása
                // hibázna — egyetlen kihagyott lépés jobb, mint az egész felvétel leállása.
            }
        }

        return NativeMethods.CallNextHookEx(_mouseHookHandle, nCode, wParam, lParam);
    }

    /// <summary>Egy felismert húzás-és-elengedést rögzít: a LENYOMÁS pontján talált elem
    /// a forrás (Locator/LocatorType/ElementIndex), a FELENGEDÉS pontján talált elem a cél
    /// (TargetLocator/TargetLocatorType) — pontosan úgy, ahogy a futtatáskori
    /// DesktopStepAction.DragAndDrop is várja (lásd ExecuteStepCore: Mouse.Drag(source...,
    /// target...)). FONTOS KORLÁT: a TestStep modellben nincs külön "TargetElementIndex"
    /// mező, ezért ha a CÉL elemből több egyforma is van a képernyőn, azt jelenleg nem
    /// tudjuk megkülönböztetni — csak a forrás elemnél működik az elem-sorszám.</summary>
    private void TryRecordDragAndDrop(System.Drawing.Point downPoint, System.Drawing.Point upPoint)
    {
        if (_automation is null)
            return;

        var sourceRaw = _automation.FromPoint(downPoint);
        if (sourceRaw is null)
            return;
        var source = ResolveEffectiveElement(sourceRaw);

        var targetRaw = _automation.FromPoint(upPoint);
        if (targetRaw is null)
            return;
        var target = ResolveEffectiveElement(targetRaw);

        if (!TryResolveLocator(source, out var sourceLocator, out var sourceLocatorType, out var sourceElementIndex))
            return;

        if (!TryResolveLocator(target, out var targetLocator, out var targetLocatorType, out _))
            return;

        var step = new TestStep
        {
            Id = Guid.NewGuid().ToString("N"),
            Name = $"Húzás és elengedés → {sourceLocator} → {targetLocator}",
            Target = AutomationTarget.Desktop,
            Action = DesktopStepAction.DragAndDrop.ToString(),
            Locator = sourceLocator,
            LocatorType = sourceLocatorType,
            ElementIndex = sourceElementIndex,
            TargetLocator = targetLocator,
            TargetLocatorType = targetLocatorType,
            TimeoutSeconds = 10
        };

        RaiseActionRecorded(step);
    }

    /// <summary>Eldönti, hogy egy bal-kattintás dupla kattintásnak számít-e — a WH_MOUSE_LL
    /// hook NEM kapja meg közvetlenül a WM_LBUTTONDBLCLK üzenetet (azt csak egy konkrét
    /// ablak saját ablak-eljárása szintetizálja, CS_DBLCLKS stílus esetén, a globális
    /// hook-feldolgozás UTÁN), ezért a két egymást követő WM_LBUTTONDOWN időbeli és térbeli
    /// közelségéből MAGUNKNAK kell eldöntenünk ezt, a rendszer saját dupla kattintás-
    /// beállításai (GetDoubleClickTime/SM_CXDOUBLECLK/SM_CYDOUBLECLK) alapján.</summary>
    private bool IsDoubleClick(int x, int y, uint eventTime)
    {
        var doubleClickTimeMs = NativeMethods.GetDoubleClickTime();
        var maxDx = NativeMethods.GetSystemMetrics(NativeMethods.SM_CXDOUBLECLK) / 2;
        var maxDy = NativeMethods.GetSystemMetrics(NativeMethods.SM_CYDOUBLECLK) / 2;

        var isDouble = _lastLeftClickTime != 0
            && (eventTime - _lastLeftClickTime) <= doubleClickTimeMs
            && Math.Abs(x - _lastLeftClickPoint.X) <= maxDx
            && Math.Abs(y - _lastLeftClickPoint.Y) <= maxDy;

        if (isDouble)
        {
            // A "harmadik" gyors kattintást ne értékeljük megint dupla kattintásnak a
            // MÁSODIKKAL összevetve — nullázzuk az időzítést, hogy egy hármas
            // kattintás-sorozat ne generáljon két egymást követő DoubleClick lépést.
            _lastLeftClickTime = 0;
        }
        else
        {
            _lastLeftClickTime = eventTime;
            _lastLeftClickPoint = new System.Drawing.Point(x, y);
        }

        return isDouble;
    }

    /// <summary>Egy AutomationElement-ből próbál lokátort építeni (AutomationId > Name >
    /// ClassName prioritással, egyezésszámmal) — ezt használja mind a kattintás-rögzítés
    /// (TryRecordClick), mind a fókusz-alapú gépelés-követés (HandleTypingKeystroke), hogy
    /// a két útvonal KONZISZTENSEN ugyanazt a lokátort/indexet adja ugyanarra az elemre.
    ///
    /// FONTOS: szövegbeviteli mezőknél (Edit/Document ControlType) a "Name"-et SZÁNDÉKOSAN
    /// kihagyjuk — egy címke nélküli (nincs explicit AutomationProperties.Name/AutomationId
    /// beállítva) WPF TextBox/RichTextBox automatizálási "peer"-je jól ismerten a mező
    /// AKTUÁLIS SZÖVEGTARTALMÁT adja vissza "Name"-ként. Enélkül a lokátorunk a beírt
    /// szöveggel EGYÜTT VÁLTOZNA (instabil), és többsoros tartalomnál a lokátor (és belőle
    /// a lépés neve) is több sort tartalmazna — pontosan ez okozta, hogy egy szövegmezőre
    /// kattintás rögzítésekor a mezőbe írt szöveg jelent meg locator/lépésnév gyanánt.
    /// Emellett egy általános stabilitás-szűrőt (LooksLikeStableLocatorValue) is
    /// alkalmazunk minden jelöltre, védőhálóként bármilyen más, hasonlóan "tartalom-
    /// tükröző" tulajdonság ellen is.</summary>
    private bool TryResolveLocator(AutomationElement element, out string locator, out LocatorType locatorType, out int? elementIndex)
    {
        locator = "";
        locatorType = LocatorType.Id;
        elementIndex = null;

        var automationId = SafeGet(() => element.AutomationId);
        if (LooksLikeStableLocatorValue(automationId))
        {
            locator = automationId;
            locatorType = LocatorType.Id;
            var (idx, cnt) = ComputeMatchInfo(element, automationId, e => SafeGet(() => e.AutomationId));
            if (cnt > 1)
            {
                // Összetett beviteli mezőnél (pl. maszkolt szövegmező) a belső elem azonosítója (pl. "DisplayText")
                // több helyen is előfordul, a külső vezérlő x:Name-je viszont egyedi — azt részesítjük előnyben.
                if (IsTextInputControl(element, SafeGetControlType(element))
                    && TryFindUniqueAncestorId(element, out var ancestorId))
                {
                    locator = ancestorId;
                    locatorType = LocatorType.Id;
                    elementIndex = null;
                    return true;
                }

                elementIndex = idx;
            }
            return true;
        }

        var controlType = SafeGetControlType(element);
        var isTextInput = IsTextInputControl(element, controlType);

        if (!isTextInput)
        {
            var name = SafeGet(() => element.Name);
            if (LooksLikeStableLocatorValue(name))
            {
                locator = name;
                locatorType = LocatorType.Name;
                var (idx, cnt) = ComputeMatchInfo(element, name, e => SafeGet(() => e.Name));
                if (cnt > 1) elementIndex = idx;
                return true;
            }
        }

        var className = SafeGet(() => element.ClassName);
        if (LooksLikeStableLocatorValue(className))
        {
            locator = className;
            locatorType = LocatorType.ClassName;
            var (idx, cnt) = ComputeMatchInfo(element, className, e => SafeGet(() => e.ClassName));
            if (cnt > 1) elementIndex = idx;
            return true;
        }

        // Nincs használható (stabilnak tűnő) lokátor erre az elemre — a hívó csendben
        // kihagyja, nem tudnánk vele mit kezdeni futtatáskor sem.
        return false;
    }

    /// <summary>Felfelé sétálva (legfeljebb 4 szint, ablakig) keres olyan szülőt, amelynek AutomationId-ja az ablakon belül egyedi.</summary>
    private bool TryFindUniqueAncestorId(AutomationElement element, out string ancestorId)
    {
        ancestorId = "";
        try
        {
            var parent = element.Parent;
            for (var hops = 0; parent is not null && hops < 4; hops++, parent = parent.Parent)
            {
                if (SafeGetControlType(parent) == FlaUI.Core.Definitions.ControlType.Window)
                    break;

                var id = SafeGet(() => parent.AutomationId);
                if (!LooksLikeStableLocatorValue(id))
                    continue;

                var (_, count) = ComputeMatchInfo(parent, id, e => SafeGet(() => e.AutomationId));
                if (count == 1)
                {
                    ancestorId = id;
                    return true;
                }
            }
        }
        catch
        {
            // csak optimalizáció — hiba esetén marad a saját azonosító
        }

        return false;
    }

    /// <summary>Gyors, konzervatív "gyanú-szűrő" — ha egy AutomationId/Name/ClassName
    /// jelölt gyanúsan hosszú, vagy sortörést tartalmaz, valószínűleg nem egy stabil
    /// azonosító, hanem valamilyen dinamikus TARTALOM (pl. egy szövegmező aktuális
    /// szövege) szivárgott be a tulajdonságba — ilyenkor inkább elutasítjuk, mint hogy
    /// egy hasznavehetetlen, a lépés minden újrafuttatásakor máshogy kinéző lokátort
    /// vegyünk fel.</summary>
    private static bool LooksLikeStableLocatorValue(string? value)
    {
        return !string.IsNullOrWhiteSpace(value)
            && value.Length <= 100
            && !value.Contains('\n')
            && !value.Contains('\r');
    }

    private void TryRecordClick(int screenX, int screenY, DesktopStepAction action)
    {
        if (_automation is null)
            return;

        var rawElement = _automation.FromPoint(new System.Drawing.Point(screenX, screenY));
        if (rawElement is null)
            return;

        // A képpont-alapú hit-test gyakran a LEGBELSŐ, technikai gyerekelemre mutat
        // (pl. egy TextBox belső tartalom-görgetőjére), nem a felhasználó szemével
        // látott, "valódi" vezérlőre — enélkül a ControlType-alapú döntések (pl. "ez
        // szövegmező-e") tévesen erre a belső elemre vonatkoznának.
        var element = ResolveEffectiveElement(rawElement);

        // Csak sima bal-kattintásnál nézzük meg, hogy ez egy legördülő lista elem-
        // kiválasztása-e — jobb klikk/dupla kattintás egy ComboBox-elemen nem jellemző,
        // szándékos felhasználói interakció, azt inkább sima Click/DoubleClick/RightClick-
        // ként hagyjuk (a SelectComboBoxItem futtatáskor amúgy is Click-szerűen viselkedik).
        if (action == DesktopStepAction.Click && TryRecordComboBoxSelection(element))
            return;

        if (!TryResolveLocator(element, out var locator, out var locatorType, out var elementIndex))
            return;


        var actionLabel = action switch
        {
            DesktopStepAction.DoubleClick => "Dupla kattintás",
            DesktopStepAction.RightClick => "Jobb kattintás",
            _ => "Kattintás"
        };

        var step = new TestStep
        {
            Id = Guid.NewGuid().ToString("N"),
            Name = $"{actionLabel} → {locator}",
            Target = AutomationTarget.Desktop,
            Action = action.ToString(),
            Locator = locator,
            LocatorType = locatorType,
            ElementIndex = elementIndex,
            TimeoutSeconds = 10
        };

        RaiseActionRecorded(step);
    }

    /// <summary>Ha a kattintott elem egy legördülő lista (ComboBox popup) egyik eleme
    /// (ControlType.ListItem, aminek van egy ComboBox őse a szülőláncban), SelectComboBoxItem
    /// lépést rögzít HELYETTE — a ComboBox saját lokátorával (nem a ListItem-ével!) és a
    /// kiválasztott elem szövegével mint Value, mert a futtatáskori SelectComboBoxItem
    /// is így várja (FlaUI ComboBox.Select(text) — lásd ExecuteStepCore). Legfeljebb 6
    /// szintet megyünk felfelé a szülőláncon, hogy ne fussunk bele túl mély/végtelen
    /// keresésbe, ha valamiért nincs ComboBox ős (pl. egy sima ListBox elemére kattintott).</summary>
    private bool TryRecordComboBoxSelection(AutomationElement element)
    {
        if (SafeGetControlType(element) != FlaUI.Core.Definitions.ControlType.ListItem)
            return false;

        var itemText = SafeGet(() => element.Name);
        if (string.IsNullOrEmpty(itemText))
            return false;

        AutomationElement? current;
        try { current = element.Parent; }
        catch { return false; }

        for (var depth = 0; current is not null && depth < 6; depth++)
        {
            if (SafeGetControlType(current) == FlaUI.Core.Definitions.ControlType.ComboBox)
            {
                if (!TryResolveLocator(current, out var comboLocator, out var comboLocatorType, out var comboElementIndex))
                    return false;

                var step = new TestStep
                {
                    Id = Guid.NewGuid().ToString("N"),
                    Name = $"Legördülő kiválasztás → {comboLocator} → {itemText}",
                    Target = AutomationTarget.Desktop,
                    Action = DesktopStepAction.SelectComboBoxItem.ToString(),
                    Locator = comboLocator,
                    LocatorType = comboLocatorType,
                    ElementIndex = comboElementIndex,
                    Value = itemText,
                    TimeoutSeconds = 10
                };

                RaiseActionRecorded(step);
                return true;
            }

            try { current = current.Parent; }
            catch { return false; }
        }

        return false;
    }

    private IntPtr KeyboardHookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0 && wParam == (IntPtr)NativeMethods.WM_KEYDOWN)
        {
            try
            {
                var hookStruct = Marshal.PtrToStructure<NativeMethods.KBDLLHOOKSTRUCT>(lParam);
                var vk = hookStruct.vkCode;

                if (vk == NativeMethods.VK_RETURN || vk == NativeMethods.VK_TAB)
                    FlushTypedBuffer();
                else
                    HandleTypingKeystroke(vk);
            }
            catch
            {
                // A felvétel folytatódjon akkor is, ha egy adott billentyű feldolgozása hibázna.
            }
        }

        return NativeMethods.CallNextHookEx(_keyboardHookHandle, nCode, wParam, lParam);
    }

    /// <summary>Minden "gépelésnek számító" billentyűnél (Backspace-t is beleértve; az
    /// Enter/Tab-ot a hívó — KeyboardHookCallback — már külön, FlushTypedBuffer-rel kezeli)
    /// lekérdezi, MELYIK ELEM van ÉPP fókuszban a UI Automation szerint — NEM a legutóbb
    /// kattintott elemre hagyatkozik. Ha a fókusz időközben egy MÁSIK elemre került, mint
    /// amire eddig gyűjtöttünk, előbb lezárjuk (kiküldjük) az addigi szöveget a RÉGI
    /// elemhez, majd feloldjuk az ÚJ elem lokátorát, és onnantól arra gyűjtünk.</summary>
    private void HandleTypingKeystroke(uint vk)
    {
        if (_automation is null)
            return;

        AutomationElement? focusedRaw;
        try { focusedRaw = _automation.FocusedElement(); }
        catch { return; }

        if (focusedRaw is null)
            return;

        // Ugyanaz a "sétáljunk fel a szülőláncon" logika, mint kattintásnál — a
        // FocusedElement() is rámutathat egy belső, technikai gyerekelemre.
        var focused = ResolveEffectiveElement(focusedRaw);

        var controlType = SafeGetControlType(focused);
        var isTextInput = IsTextInputControl(focused, controlType);

        if (!isTextInput)
        {
            // A fókusz nem szövegbeviteli mezőn van (pl. egy gombra ugrott a Tab, vagy
            // csak egy nyílbillentyűt nyomtak meg egy listán) — ha eddig gyűjtöttünk
            // valamit egy korábbi mezőhöz, azt lezárjuk, ezt a billentyűt figyelmen
            // kívül hagyjuk.
            FlushTypedBuffer();
            return;
        }

        if (_typingTargetElement is null || !focused.Equals(_typingTargetElement))
        {
            // Új mezőre került a fókusz (vagy ez az első gépelt karakter ebben a
            // felvételben) — az esetleg előző mezőhöz gyűjtött szöveget lezárjuk, majd
            // feloldjuk ennek az ÚJ mezőnek a lokátorát, és arra kezdjük a gyűjtést.
            FlushTypedBuffer();

            if (!TryResolveLocator(focused, out var locator, out var locatorType, out var elementIndex))
                return; // nincs használható lokátor erre a mezőre, nem tudjuk célba venni

            _typingTargetElement = focused;
            _typingTargetLocatorInfo = (locator, locatorType, elementIndex);
            _deletionsWhileBufferEmpty = 0;
        }

        if (vk == NativeMethods.VK_BACK || vk == NativeMethods.VK_DELETE)
        {
            if (_typedBuffer.Length > 0)
            {
                // A MI ÁLTALUNK ebben a felvételi szakaszban begépelt karakterek közül
                // töröl egyet — ez a sima "elgépeltem, javítom" eset, nem számít
                // "mező kiürítésének".
                _typedBuffer.Length--;
            }
            else
            {
                // A puffer már üres — ez a mezőben KORÁBBAN (a felvétel elindulása
                // előtt) is meglévő tartalmat törli. Ha a gépelés végül úgy zárul le,
                // hogy a puffer üres marad, de itt számoltunk törlést, azt "Mező
                // kiürítése" lépésként rögzítjük (lásd FlushTypedBuffer).
                _deletionsWhileBufferEmpty++;
            }

            return;
        }

        var ch = NativeMethods.VirtualKeyToChar(vk);
        if (ch.HasValue)
            _typedBuffer.Append(ch.Value);
    }

    /// <summary>Az addig összegyűjtött, begépelt szöveget SetText lépésként lezárja és
    /// kiküldi (ha van mit) — a gépelés TÉNYLEGES céljához (a fókusz alapján feloldott
    /// _typingTargetLocatorInfo-hoz), NEM a legutóbbi kattintáshoz. Ha nem gépeltek be
    /// semmi ÚJAT, de történt törlés a mezőben korábban meglévő tartalomból (lásd
    /// _deletionsWhileBufferEmpty doksi), ehelyett egy "Mező kiürítése" (Clear) lépést
    /// küld ki. Hívódik: Enter/Tab leütésekor, fókuszváltáskor, a következő kattintás
    /// előtt, és a felvétel leállításakor.</summary>
    private void FlushTypedBuffer()
    {
        if (_typingTargetLocatorInfo is null)
        {
            _typedBuffer.Clear();
            _deletionsWhileBufferEmpty = 0;
            _typingTargetElement = null;
            _typingTargetLocatorInfo = null;
            return;
        }

        var (locator, locatorType, elementIndex) = _typingTargetLocatorInfo.Value;

        if (_typedBuffer.Length == 0)
        {
            if (_deletionsWhileBufferEmpty > 0)
            {
                var clearStep = new TestStep
                {
                    Id = Guid.NewGuid().ToString("N"),
                    Name = $"Mező kiürítése → {locator}",
                    Target = AutomationTarget.Desktop,
                    Action = DesktopStepAction.Clear.ToString(),
                    Locator = locator,
                    LocatorType = locatorType,
                    ElementIndex = elementIndex,
                    TimeoutSeconds = 10
                };

                RaiseActionRecorded(clearStep);
            }

            _deletionsWhileBufferEmpty = 0;
            _typingTargetElement = null;
            _typingTargetLocatorInfo = null;
            return;
        }

        var text = _typedBuffer.ToString();
        _typedBuffer.Clear();
        _deletionsWhileBufferEmpty = 0;
        _typingTargetElement = null;
        _typingTargetLocatorInfo = null;

        var step = new TestStep
        {
            Id = Guid.NewGuid().ToString("N"),
            Name = $"Szöveg beírása → {locator} → {text}",
            Target = AutomationTarget.Desktop,
            Action = DesktopStepAction.SetText.ToString(),
            Locator = locator,
            LocatorType = locatorType,
            ElementIndex = elementIndex,
            Value = text,
            TimeoutSeconds = 10
        };

        RaiseActionRecorded(step);
    }

    private void RaiseActionRecorded(TestStep step)
    {
        // A hook callback ugyanazon a szálon fut, amelyik a SetWindowsHookEx-et hívta
        // (StartRecording-ban) — vagyis a WPF UI-szálon, hiszen a ViewModel a UI-szálról
        // hívja a StartRecording()-ot. Emiatt NEM kell külön Dispatcher-en átküldeni az
        // eseményt (ráadásul ez a projekt egy sima osztálykönyvtár, nem WPF-projekt,
        // a System.Windows.Application itt nem is lenne elérhető) — egyszerű, szinkron
        // hívás biztonságos.
        ActionRecorded?.Invoke(step);
    }

    private static FlaUI.Core.Definitions.ControlType? SafeGetControlType(AutomationElement element)
    {
        try { return element.ControlType; }
        catch { return null; }
    }

    /// <summary>Ha a UI Automation hit-test (FromPoint) vagy a fókusz-lekérdezés
    /// (FocusedElement) egy "belső", nem önmagában érdemi elemre mutat (pl. egy TextBox
    /// belső tartalom-görgetőjére, ami a képpont-alapú hit-testnél gyakran a TÉNYLEGES
    /// szövegdoboz helyett jön vissza), felfelé sétál a szülőláncon, amíg egy "valódi",
    /// értelmes elemet nem talál (ismert ControlType VAGY szöveg-mintázatot támogató
    /// egyedi vezérlő, lásd IsTextInputControl) — ezt adja vissza effektív célelemként.
    /// Enélkül a ControlType-alapú döntések (pl. "ez szövegmező-e") tévesen a belső,
    /// technikai gyerekelemre vonatkoznának, nem a felhasználó szemével látott
    /// vezérlőre. Legfeljebb 6 szintet megyünk felfelé, hogy ne fussunk bele túl mély/
    /// végtelen keresésbe, ha valamiért nincs ilyen ős (ilyenkor az eredeti elemet
    /// adjuk vissza).</summary>
    private static AutomationElement ResolveEffectiveElement(AutomationElement hitElement)
    {
        var current = hitElement;

        for (var depth = 0; current is not null && depth < 6; depth++)
        {
            var controlType = SafeGetControlType(current);
            if (controlType is FlaUI.Core.Definitions.ControlType.Edit
                or FlaUI.Core.Definitions.ControlType.Document
                or FlaUI.Core.Definitions.ControlType.Button
                or FlaUI.Core.Definitions.ControlType.CheckBox
                or FlaUI.Core.Definitions.ControlType.RadioButton
                or FlaUI.Core.Definitions.ControlType.ComboBox
                or FlaUI.Core.Definitions.ControlType.ListItem
                || IsTextInputControl(current, controlType))
            {
                return current;
            }

            try { current = current.Parent; }
            catch { break; }
        }

        return hitElement;
    }

    /// <summary>Eldönti, hogy egy elem szövegbeviteli mezőnek számít-e — NEM kizárólag a
    /// "címkéjére" (ControlType == Edit/Document) hagyatkozik, mert sok egyedi/natív
    /// vezérlő (pl. a Notepad++ Scintilla-alapú szövegszerkesztője) MÁSKÉNT jelentkezik
    /// be a UI Automationnál. Három lépcsőben dönt:
    /// 1. Klasszikus ControlType.Edit/Document → egyértelműen szövegmező.
    /// 2. Támogatja a ValuePattern-t vagy TextPattern-t → egyértelműen szövegmező (ez
    ///    fogná el pl. a legtöbb WinForms/harmadik féltől származó, de UIA-kompatibilis
    ///    egyedi vezérlőt).
    /// 3. MEGENGEDŐ TARTALÉK: ha egyik fenti sem teljesül, DE az elem "besorolatlan"
    ///    típusú (Pane/Custom/Group, vagy egyáltalán nincs ControlType-ja), akkor is
    ///    szövegmezőnek tekintjük. Ez fogja el a Scintilla-szerű, natív vezérlőket,
    ///    amik SEMMILYEN modern UIA-jelzést nem adnak arról, hogy szerkeszthető szöveget
    ///    tartalmaznak — mivel a VALÓBAN interaktív, nem-szöveges vezérlők (Button,
    ///    CheckBox, RadioButton, ComboBox, ListItem, MenuItem, stb.) MINDIG saját,
    ///    felismerhető ControlType-tal rendelkeznek, ez a megengedő tartalék rájuk nem
    ///    vonatkozik — a kockázat minimális (legrosszabb esetben egy nem-szöveges,
    ///    besorolatlan elemre kattintva a driver hiába figyeli a gépelést, de mivel ott
    ///    úgysem gépel senki, ennek nincs gyakorlati következménye).</summary>
    private static bool IsTextInputControl(AutomationElement element, FlaUI.Core.Definitions.ControlType? controlType)
    {
        if (controlType == FlaUI.Core.Definitions.ControlType.Edit
            || controlType == FlaUI.Core.Definitions.ControlType.Document)
        {
            return true;
        }

        try
        {
            if (element.Patterns.Value.IsSupported || element.Patterns.Text.IsSupported)
                return true;
        }
        catch
        {
            // Ignoráljuk — folytatjuk a megengedő tartalék-ellenőrzéssel.
        }

        return controlType is FlaUI.Core.Definitions.ControlType.Pane
            or FlaUI.Core.Definitions.ControlType.Custom
            or FlaUI.Core.Definitions.ControlType.Group
            or null;
    }

    // ===================== ÉLETCIKLUS =====================

    public Task StartAsync(CancellationToken cancellationToken = default)
    {
        if (_automation is not null)
            return Task.CompletedTask;

        return Task.Run(() => _automation = new UIA3Automation(), cancellationToken);
    }

    public Task StopAsync(CancellationToken cancellationToken = default)
    {
        var app = _app;
        var automation = _automation;
        var shouldCloseApp = _weLaunchedApp;
        _app = null;
        _mainWindow = null;
        _automation = null;
        _weLaunchedApp = false;

        if (app is null && automation is null)
            return Task.CompletedTask;

        return Task.Run(() =>
        {
            if (shouldCloseApp)
            {
                // Csak akkor zárjuk be TÉNYLEGESEN az alkalmazást, ha mi magunk
                // indítottuk — egy már korábban is futó, csatlakoztatott programot
                // sosem zárunk be automatikusan, csak leválasztjuk róla a vezérlést.
                try { app?.Close(); } catch { /* ha már bezárták, nem gond */ }
            }

            app?.Dispose();
            automation?.Dispose();
        }, cancellationToken);
    }

    /// <summary>
    /// Alkalmazás elindítása VAGY egy már futó példányhoz csatlakozás .exe elérési út
    /// alapján — a "LaunchApp" lépés hívja. A FlaUI AttachOrLaunch metódusa dönti el,
    /// melyik történjen: ha már fut egy ugyanabból a futtatható fájlból induló folyamat,
    /// AHHOZ csatlakozik (nem indít egy második, párhuzamos példányt) — ha nem fut,
    /// elindítja. Ez teszi feleslegessé, hogy a felhasználónak külön kelljen
    /// eldöntenie/beállítania, hogy az alkalmazás fut-e már a gépen: a "LaunchApp" lépés
    /// mindkét esetben helyesen viselkedik, anélkül hogy külön "AttachToWindow" lépést
    /// kellene felvenni a lépéssor elejére.
    /// </summary>
    public Task NavigateAsync(string target, CancellationToken cancellationToken = default)
    {
        EnsureAutomationReady();
        return Task.Run(() =>
        {
            // Ezt az AttachOrLaunch HÍVÁS ELŐTT kell megnézni — ha itt már fut egy
            // ugyanilyen nevű folyamat, azt NEM mi indítottuk, tehát a StopAsync sosem
            // zárhatja be automatikusan.
            var processName = Path.GetFileNameWithoutExtension(target);
            var wasAlreadyRunning = !string.IsNullOrEmpty(processName)
                && Process.GetProcessesByName(processName).Length > 0;

            // Hálózati meghajtóról (pl. T:\) indított programnál a Windows "Fájl megnyitása – biztonsági
            // figyelmeztetés" ablakot dobja fel, ami megállítja az indulást, és felügyelet nélküli futásnál
            // senki sem tud rákattintani. A SEE_MASK_NOZONECHECKS környezeti változó ezt az ellenőrzést kihagyja;
            // csak az indítás idejére állítjuk be, utána visszaállítjuk az eredeti értéket.
            const string ZoneCheckVariable = "SEE_MASK_NOZONECHECKS";
            var previousZoneCheck = Environment.GetEnvironmentVariable(ZoneCheckVariable);
            Environment.SetEnvironmentVariable(ZoneCheckVariable, "1");
            try
            {
                _app = Application.AttachOrLaunch(new ProcessStartInfo(target));
            }
            finally
            {
                Environment.SetEnvironmentVariable(ZoneCheckVariable, previousZoneCheck);
            }
            _weLaunchedApp = !wasAlreadyRunning;

            _mainWindow = _app.GetMainWindow(_automation!, TimeSpan.FromSeconds(15))
                ?? throw new TimeoutException(
                    "Az alkalmazás fut, de a főablak nem jelent meg/nem található időben. " +
                    "Ha az alkalmazásnak több ablaka van, vagy a fő ablak nem azonnal jelenik meg " +
                    "(pl. betöltő/splash képernyő után), próbáld az 'AttachToWindow' lépést a pontos " +
                    "ablakcímmel.");
        }, cancellationToken);
    }

    /// <summary>Csatlakozás egy már futó alkalmazás ablakához cím alapján — a régi StartServiceOnly megfelelője.
    /// Ezt sosem zárjuk be automatikusan (lásd _weLaunchedApp), mert ez a lépés kifejezetten
    /// egy MÁR LÉTEZŐ ablakhoz való csatlakozásra szolgál.</summary>
    public Task AttachToWindowAsync(string windowTitle, CancellationToken cancellationToken = default)
    {
        EnsureAutomationReady();
        return Task.Run(() =>
        {
            var handle = NativeMethods.FindWindow(null, windowTitle);
            if (handle == IntPtr.Zero)
                throw new InvalidOperationException($"Nem található ablak ezzel a címmel: {windowTitle}");

            _app = null; // nem mi indítottuk, ezért nem is mi zárjuk a folyamatot
            _weLaunchedApp = false;
            _mainWindow = _automation!.FromHandle(handle).AsWindow();
        }, cancellationToken);
    }

    public Task ClickAsync(string locator, LocatorType locatorType, CancellationToken cancellationToken = default)
        => RunOnWindow(w => FindElement(w, locator, locatorType, DefaultTimeout).Click(), cancellationToken);

    public Task SendKeysAsync(string locator, LocatorType locatorType, string text, CancellationToken cancellationToken = default)
        => RunOnWindow(w => SetElementTextWithKeys(FindElement(w, locator, locatorType, DefaultTimeout), text), cancellationToken);

    public Task<byte[]> GetScreenshotAsync(CancellationToken cancellationToken = default)
        => RunOnWindow(w =>
        {
            using var bitmap = w.Capture();
            using var stream = new MemoryStream();
            bitmap.Save(stream, System.Drawing.Imaging.ImageFormat.Png);
            return stream.ToArray();
        }, cancellationToken);

    // ===================== TELJES LÉPÉS-VÉGREHAJTÁS =====================

    /// <summary>
    /// Egy összeállított TestStep végrehajtása. A visszatérési érték csak a ReadAttribute
    /// lépésnél nem null — azt a ViewModel toast-üzenetben jeleníti meg (a régi
    /// ElementCheck MessageBox.Show-jának nem blokkoló megfelelője).
    /// </summary>
    public Task<string?> ExecuteStepAsync(TestStep step, CancellationToken cancellationToken = default)
    {
        LastStepUsedFallbackLocator = false;

        var action = Enum.Parse<DesktopStepAction>(step.Action);

        if (action == DesktopStepAction.LaunchApp)
            return NavigateAsync(step.Value ?? string.Empty, cancellationToken).ContinueWith(_ => (string?)null, cancellationToken);

        if (action == DesktopStepAction.AttachToWindow)
            return AttachToWindowAsync(step.Value ?? string.Empty, cancellationToken).ContinueWith(_ => (string?)null, cancellationToken);

        EnsureAppRunning();
        return Task.Run(() => ExecuteStepCore(step, action), cancellationToken);
    }

    private string? ExecuteStepCore(TestStep step, DesktopStepAction action)
    {
        var timeout = TimeSpan.FromSeconds(Math.Max(1, step.TimeoutSeconds));
        // A főablak elavulhat (pl. indító/splash ablak után a valódi ablak másik), ezért minden
        // lépés előtt megbizonyosodunk róla, hogy abban az ablakban keresünk, ahol az elem tényleg van.
        var window = ResolveWindow(step, timeout);

        // A TestStep.ElementIndex 1-alapú, emberi számozású (1 = első elem) — itt váltjuk
        // 0-alapú tömb-indexre, amit a TryFind/FindAllDescendants(...)[index] vár.
        var elementIndex = Math.Max(0, (step.ElementIndex ?? 1) - 1);

        // "Self-healing": ha az elsődleges lokátor a Timeout-on belül nem található (a
        // FindElement itt TimeoutException-t dob, nem WebDriverTimeoutException-t, mert
        // a FlaUI-alapú Retry.WhileNull manuálisan dobja), és van megadva tartalék
        // lokátor, azzal próbálkozunk újra, mielőtt hibásnak jelölnénk a lépést.
        AutomationElement Element()
        {
            try
            {
                return FindElement(window, RequireLocator(step.Locator), step.LocatorType, timeout, elementIndex);
            }
            catch (TimeoutException) when (!string.IsNullOrWhiteSpace(step.FallbackLocator))
            {
                var fallbackElement = FindElement(window, step.FallbackLocator!, step.FallbackLocatorType, timeout, elementIndex);
                LastStepUsedFallbackLocator = true;
                return fallbackElement;
            }
        }

        // Azonnali keresés self-healinggel az ellenőrző/várakozó lépésekhez: ha az elsődleges
        // lokátor nem talál, a tartalékot is megpróbálja.
        AutomationElement? TryFindHealing()
        {
            var el = TryFind(window, RequireLocator(step.Locator), step.LocatorType, elementIndex);
            if (el is null && !string.IsNullOrWhiteSpace(step.FallbackLocator))
            {
                el = TryFind(window, step.FallbackLocator!, step.FallbackLocatorType, elementIndex);
                if (el is not null)
                    LastStepUsedFallbackLocator = true;
            }
            return el;
        }

        // Elem-interakció a lépés várakozási stratégiája szerint (lásd WaitStrategy).
        void Interact(Action<AutomationElement> interaction) => WaitStrategyRunner.Interact<AutomationElement>(
            Element, ProbeElement, interaction, IsRetryableInteractionError,
            step.WaitStrategy, timeout, message => new TimeoutException(message));

        switch (action)
        {
            case DesktopStepAction.Click:
                Interact(desktopEl => desktopEl.Click());
                return null;

            case DesktopStepAction.DoubleClick:
                Interact(desktopEl => desktopEl.DoubleClick());
                return null;

            case DesktopStepAction.RightClick:
                Interact(desktopEl => desktopEl.RightClick());
                return null;

            case DesktopStepAction.SetText:
                Interact(desktopEl => SetElementTextWithKeys(desktopEl, step.Value ?? string.Empty));
                return null;

            case DesktopStepAction.Clear:
                Interact(desktopEl => SetElementText(desktopEl, string.Empty));
                return null;

            case DesktopStepAction.Hover:
                Interact(desktopEl => Mouse.MoveTo(desktopEl.GetClickablePoint()));
                return null;

            case DesktopStepAction.SelectComboBoxItem:
                Interact(desktopEl => SelectComboBoxItem(desktopEl, step.Value ?? string.Empty));
                return null;

            case DesktopStepAction.DragAndDrop:
                Interact(desktopSource =>
                {
                    var desktopTarget = FindElement(window, RequireLocator(step.TargetLocator), step.TargetLocatorType, timeout);
                    Mouse.Drag(desktopSource.GetClickablePoint(), desktopTarget.GetClickablePoint());
                });
                return null;

            case DesktopStepAction.ReadAttribute:
                return GetPropertyValue(Element(), RequireLocator(step.Value));

            case DesktopStepAction.Wait:
                Thread.Sleep(timeout);
                return null;

            case DesktopStepAction.WaitVisible:
                RetryOrThrow(() => TryFindHealing() is { IsOffscreen: false },
                    timeout, $"Az elem nem lett látható időben: {step.Locator}");
                return null;

            case DesktopStepAction.WaitEnabled:
                RetryOrThrow(() => TryFindHealing() is { IsEnabled: true },
                    timeout, $"Az elem nem lett elérhető időben: {step.Locator}");
                return null;

            case DesktopStepAction.WaitClickable:
                RetryOrThrow(() => TryFindHealing() is { IsEnabled: true, IsOffscreen: false },
                    timeout, $"Az elem nem lett kattintható időben: {step.Locator}");
                return null;

            case DesktopStepAction.WaitPresent:
                RetryOrThrow(() => TryFindHealing() is not null,
                    timeout, $"Az elem nem jelent meg időben: {step.Locator}");
                return null;

            case DesktopStepAction.WaitAbsent:
                RetryOrThrow(() => TryFindHealing() is null,
                    timeout, $"Az elem nem tűnt el időben: {step.Locator}");
                return null;

            case DesktopStepAction.WaitSelected:
                RetryOrThrow(() => IsSelected(TryFindHealing()),
                    timeout, $"Az elem nem lett kiválasztva időben: {step.Locator}");
                return null;

            case DesktopStepAction.WaitHasText:
                RetryOrThrow(() => (GetPropertyValue(TryFindHealing(), "Text") ?? string.Empty)
                        .Contains(step.Value ?? string.Empty),
                    timeout, $"Az elem nem kapta meg a várt szöveget: {step.Locator}");
                return null;

            // ===== ELLENŐRZŐ LÉPÉSEK (assert) =====
            case DesktopStepAction.StoreText:
            {
                var captureName = CaptureEngine.ParseName(step.Value);
                if (string.IsNullOrEmpty(captureName))
                    throw new InvalidOperationException("Az Érték mezőben meg kell adni a változó nevét (pl. dokszam).");

                string? captured = null;
                AssertionEngine.Poll(timeout, () =>
                {
                    var el = TryFindHealing();
                    return el is null ? $"Az elem nem található: {step.Locator}" : CaptureEngine.TryExtract(ReadElementTextDeep(el), a => GetPropertyValue(el, a), step.Value, out captured);
                });
                step.CapturedValue = captured;
                return null;
            }

            case DesktopStepAction.AssertText:
                AssertionEngine.Poll(timeout, () =>
                {
                    var el = TryFindHealing();
                    return el is null ? $"Az elem nem található: {step.Locator}" : AssertionEngine.CheckTextEquals(ReadElementText(el), step.Value);
                });
                return null;

            case DesktopStepAction.AssertTextContains:
                AssertionEngine.Poll(timeout, () =>
                {
                    var el = TryFindHealing();
                    return el is null ? $"Az elem nem található: {step.Locator}" : AssertionEngine.CheckTextContains(ReadElementText(el), step.Value);
                });
                return null;

            case DesktopStepAction.AssertVisible:
                AssertionEngine.Poll(timeout, () =>
                {
                    var el = TryFindHealing();
                    return AssertionEngine.CheckVisible(el is not null, el is not null && !el.IsOffscreen, step.Locator ?? string.Empty);
                });
                return null;

            case DesktopStepAction.AssertNotVisible:
                AssertionEngine.Poll(timeout, () =>
                {
                    var el = TryFindHealing();
                    return AssertionEngine.CheckNotVisible(el is not null, el is not null && !el.IsOffscreen, step.Locator ?? string.Empty);
                });
                return null;

            case DesktopStepAction.AssertNumber:
                AssertionEngine.Poll(timeout, () =>
                {
                    var el = TryFindHealing();
                    return el is null
                        ? $"Az elem nem található: {step.Locator}"
                        : AssertionEngine.CheckNumber(ReadElementText(el), step.Value);
                });
                return null;

            case DesktopStepAction.AssertScreenshot:
                {
                    var failure = AssertionEngine.CheckScreenshot(() =>
                    {
                        using var bitmap = window.Capture();
                        using var stream = new MemoryStream();
                        bitmap.Save(stream, System.Drawing.Imaging.ImageFormat.Png);
                        return stream.ToArray();
                    }, step.Value);
                    if (failure is not null)
                        throw new AssertionFailedException(failure);
                    return null;
                }

            case DesktopStepAction.WaitHasValue:
                RetryOrThrow(() => (GetPropertyValue(TryFindHealing(), "Value") ?? string.Empty)
                        .Contains(step.Value ?? string.Empty),
                    timeout, $"Az elem nem kapta meg a várt értéket: {step.Locator}");
                return null;

            case DesktopStepAction.WaitHasClass:
                RetryOrThrow(() => (GetPropertyValue(TryFindHealing(), "ClassName") ?? string.Empty)
                        .Contains(step.Value ?? string.Empty),
                    timeout, $"Az elem class-a nem egyezett időben: {step.Locator}");
                return null;

            case DesktopStepAction.WaitHasAttribute:
                {
                    var (attr, val) = ParseKeyValue(step.Value);
                    RetryOrThrow(() => (GetPropertyValue(TryFindHealing(), attr) ?? string.Empty)
                            .Contains(val),
                        timeout, $"Az attribútum nem egyezett időben: {step.Locator} ({attr})");
                    return null;
                }

            case DesktopStepAction.Close:
                if (_app is not null)
                    _app.Close();
                else
                    window.Close();
                return null;

            default:
                throw new NotSupportedException($"Ismeretlen művelet: {action}");
        }
    }

    // Az elem szövege az ellenőrző lépésekhez: Text, ennek hiányában Value (szövegmezőknél).
    private static string? ReadElementText(AutomationElement? element)
    {
        if (element is null)
            return null;

        var text = GetPropertyValue(element, "Text");
        return string.IsNullOrWhiteSpace(text) ? GetPropertyValue(element, "Value") : text;
    }

    /// <summary>
    /// Az elemben látható adat kiolvasásához (Érték mentése változóba, Elem-kereső): először az elem saját Text/Value értéke;
    /// ha üres (pl. összetett vezérlő, amelynek AutomationId-ja a külső burkolón van, a szöveg pedig egy belső szövegmezőben),
    /// akkor a leszármazottak között keres szövegmezőt; végül az elem Name tulajdonsága (címke, TextBlock), majd a leszármazott
    /// szövegelemek Name-je. Az ellenőrző lépések (Assert) a változatlan ReadElementText-et használják.
    /// </summary>
    private static string? ReadElementTextDeep(AutomationElement? element)
    {
        if (element is null)
            return null;

        var own = ReadElementText(element);
        if (!string.IsNullOrWhiteSpace(own))
            return own;

        AutomationElement[] descendants;
        try
        {
            descendants = element.FindAllDescendants().Take(60).ToArray();
        }
        catch
        {
            descendants = Array.Empty<AutomationElement>();
        }

        foreach (var child in descendants)
        {
            string? childText = null;
            try { childText = ReadElementText(child); } catch { /* a leszármazott nem olvasható — következő */ }
            if (!string.IsNullOrWhiteSpace(childText))
                return childText;
        }

        string? name = null;
        try { name = element.Name; } catch { /* nincs Name */ }
        if (!string.IsNullOrWhiteSpace(name))
            return name;

        foreach (var child in descendants)
        {
            try
            {
                if (child.ControlType == FlaUI.Core.Definitions.ControlType.Text && !string.IsNullOrWhiteSpace(child.Name))
                    return child.Name;
            }
            catch
            {
                // a leszármazott nem olvasható — következő
            }
        }

        return own;
    }

    private static void RetryOrThrow(Func<bool> condition, TimeSpan timeout, string errorMessage)
    {
        var result = Retry.WhileFalse(condition, timeout, TimeSpan.FromMilliseconds(250));
        if (!result.Success)
            throw new TimeoutException(errorMessage);
    }

    private static bool IsSelected(AutomationElement? element)
        => element is not null && element.Patterns.SelectionItem.IsSupported && element.Patterns.SelectionItem.Pattern.IsSelected.Value;

    /// <summary>Szövegbeírás billentyű-jelölésekkel ({ENTER}, {TAB} ...). Ha nincs jelölés, a sima SetElementText fut.
    /// Ha van: az első szövegrész felülírja a mező tartalmát, a többi gépelődik; a jelölések valódi billentyűleütések.</summary>
    private static void SetElementTextWithKeys(AutomationElement element, string text)
    {
        if (!KeyTokens.HasTokens(text))
        {
            SetElementText(element, text);
            return;
        }

        var segments = KeyTokens.Parse(text);
        var first = true;
        foreach (var segment in segments)
        {
            if (segment.Text is not null)
            {
                if (first)
                    SetElementText(element, segment.Text);
                else
                {
                    FocusOrClick(element);
                    Keyboard.Type(segment.Text);
                }
            }
            else
            {
                FocusOrClick(element);
                Keyboard.Type(ToVirtualKey(segment.Key!));
            }
            first = false;
        }
    }

    private static VirtualKeyShort ToVirtualKey(string key) => key switch
    {
        "ENTER" => VirtualKeyShort.ENTER,
        "TAB" => VirtualKeyShort.TAB,
        "ESC" => VirtualKeyShort.ESCAPE,
        "BACKSPACE" => VirtualKeyShort.BACK,
        "DELETE" => VirtualKeyShort.DELETE,
        "UP" => VirtualKeyShort.UP,
        "DOWN" => VirtualKeyShort.DOWN,
        "LEFT" => VirtualKeyShort.LEFT,
        "RIGHT" => VirtualKeyShort.RIGHT,
        "HOME" => VirtualKeyShort.HOME,
        "END" => VirtualKeyShort.END,
        "PAGEUP" => VirtualKeyShort.PRIOR,
        "PAGEDOWN" => VirtualKeyShort.NEXT,
        _ => throw new InvalidOperationException($"Ismeretlen billentyű: {key}")
    };

    private static void SetElementText(AutomationElement element, string text)
    {
        if (element.Patterns.Value.IsSupported)
        {
            try { element.Patterns.Value.Pattern.SetValue(text); }
            catch { /* csak olvasható / egyedi mező — lent gépeléssel próbáljuk */ }

            if (ValueWasTaken(element, text))
                return;

            // Maszkolt vagy egyedi beviteli mező (pl. "______-_-__"): a Value minta nem tölti ki, ezért
            // valódi billentyűleütésekkel írjuk be. Először a teljes szöveggel, ha ez sem fogadja el
            // (a maszk a kötőjeleket magától teszi be), akkor csak a betűkkel/számokkal.
            TypeIntoElement(element, text);
            if (ValueWasTaken(element, text))
                return;

            var stripped = new string(text.Where(char.IsLetterOrDigit).ToArray());
            if (stripped.Length > 0 && stripped != text)
                TypeIntoElement(element, stripped);
            return;
        }

        FocusOrClick(element);
        Keyboard.Type(text);
    }

    private static string AlphaNumeric(string? s) => new string((s ?? string.Empty).Where(char.IsLetterOrDigit).ToArray());

    /// <summary>Visszaolvassa a mezőt, és összeveti a beírni kívánt szöveggel (csak betűk/számok számítanak,
    /// így a maszk kötőjelei és "_" helyőrzői nem zavarnak). Jelszómezőt nem lehet visszaolvasni — ott elfogadjuk.</summary>
    private static bool ValueWasTaken(AutomationElement element, string text)
    {
        try
        {
            if (string.IsNullOrEmpty(text))
                return true;

            if (element.Properties.IsPassword.ValueOrDefault)
                return true;

            var current = element.Patterns.Value.Pattern.Value.ValueOrDefault;
            return AlphaNumeric(current) == AlphaNumeric(text);
        }
        catch
        {
            return true;
        }
    }

    private static void TypeIntoElement(AutomationElement element, string text)
    {
        FocusOrClick(element);
        Keyboard.TypeSimultaneously(VirtualKeyShort.CONTROL, VirtualKeyShort.KEY_A);
        Keyboard.Type(VirtualKeyShort.DELETE);
        Thread.Sleep(80);
        Keyboard.Type(text);
        Thread.Sleep(80);
    }

    /// <summary>Fókuszba helyezi az elemet. Ha az elem nem fókuszálható (pl. egy TextBlock, ami csak
    /// felirat/placeholder egy beviteli mező fölött), ráklikkel — a kattintás a mögötte lévő mezőt
    /// aktiválja —, és a szöveg utána billentyűleütésekkel kerül be.</summary>
    private static void FocusOrClick(AutomationElement element)
    {
        try
        {
            element.Focus();
            return;
        }
        catch
        {
            // nem fókuszálható elem — lent kattintással próbáljuk
        }

        element.Click();
        Thread.Sleep(150);
    }

    /// <summary>
    /// Az UIA típusos tulajdonságait térképezi le egy szabad szöveges névre — ez a
    /// Selenium GetAttribute(string)-jének a megfelelője, mert FlaUI-ban nincs
    /// univerzális, string-alapú attribútum-lekérdezés.
    /// </summary>
    private static string GetPropertyValue(AutomationElement? element, string propertyName)
    {
        if (element is null)
            throw new InvalidOperationException("Az elem nem található.");

        string ValueOrName() => element.Patterns.Value.IsSupported
            ? element.Patterns.Value.Pattern.Value.Value
            : element.Name;

        return propertyName.Trim().ToLowerInvariant() switch
        {
            "name" => element.Name,
            "automationid" => element.AutomationId,
            "classname" => element.ClassName,
            "helptext" => element.HelpText,
            "isenabled" => element.IsEnabled.ToString(),
            "isoffscreen" => element.IsOffscreen.ToString(),
            "controltype" => element.ControlType.ToString(),
            "value" or "text" => ValueOrName(),
            "isselected" => element.Patterns.SelectionItem.IsSupported
                ? element.Patterns.SelectionItem.Pattern.IsSelected.Value.ToString()
                : throw new NotSupportedException("Az elem nem támogatja a kiválasztás (SelectionItem) mintát."),
            "istoggled" => element.Patterns.Toggle.IsSupported
                ? element.Patterns.Toggle.Pattern.ToggleState.Value.ToString()
                : throw new NotSupportedException("Az elem nem támogatja a Toggle mintát."),
            _ => throw new NotSupportedException(
                $"Ismeretlen attribútum: '{propertyName}'. Támogatott: Name, AutomationId, ClassName, HelpText, IsEnabled, IsOffscreen, ControlType, Value/Text, IsSelected, IsToggled.")
        };
    }

    /// <summary>Feltételes lépésekhez (Ha látszik / Amíg látszik): megvárja legfeljebb a lépés időkorlátjáig, hogy az elem
    /// (elsődleges, hiányában tartalék lokátorral) látható legyen. Hamis, ha nem jelent meg.</summary>
    public Task<bool> IsElementVisibleAsync(TestStep step, CancellationToken cancellationToken = default)
        => RunOnWindow(window =>
        {
            var index = Math.Max(0, (step.ElementIndex ?? 1) - 1);
            var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(Math.Max(0, step.TimeoutSeconds));

            bool Check(string? locator, LocatorType type)
            {
                if (string.IsNullOrWhiteSpace(locator))
                    return false;
                try
                {
                    var el = TryFind(window, locator, type, index);
                    return el is not null && !el.IsOffscreen;
                }
                catch { return false; }
            }

            while (true)
            {
                if (Check(step.Locator, step.LocatorType) || Check(step.FallbackLocator, step.FallbackLocatorType))
                    return true;
                if (DateTime.UtcNow >= deadline || cancellationToken.IsCancellationRequested)
                    return false;
                Thread.Sleep(200);
            }
        }, cancellationToken);

    /// <summary>Elemkiemeléshez: a lépés elemének (elsődleges, hiányában tartalék lokátor) képernyő-téglalapja
    /// fizikai pixelben, vagy null, ha nem található. Hibát nem dob.</summary>
    public Task<System.Drawing.Rectangle?> GetStepElementBoundsAsync(TestStep step, CancellationToken cancellationToken = default)
        => RunOnWindow(window =>
        {
            try
            {
                var index = Math.Max(0, (step.ElementIndex ?? 1) - 1);
                AutomationElement? el = null;
                if (!string.IsNullOrWhiteSpace(step.Locator))
                    el = TryFind(window, step.Locator!, step.LocatorType, index);
                if (el is null && !string.IsNullOrWhiteSpace(step.FallbackLocator))
                    el = TryFind(window, step.FallbackLocator!, step.FallbackLocatorType, index);
                if (el is null)
                    return (System.Drawing.Rectangle?)null;

                var r = el.BoundingRectangle;
                return r.Width > 0 && r.Height > 0 ? r : (System.Drawing.Rectangle?)null;
            }
            catch
            {
                return null;
            }
        }, cancellationToken);

    // ===================== SEGÉDMETÓDUSOK =====================

    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(10);

    private Task RunOnWindow(Action<Window> action, CancellationToken cancellationToken)
    {
        EnsureAppRunning();
        return Task.Run(() => action(_mainWindow!), cancellationToken);
    }

    private Task<T> RunOnWindow<T>(Func<Window, T> func, CancellationToken cancellationToken)
    {
        EnsureAppRunning();
        return Task.Run(() => func(_mainWindow!), cancellationToken);
    }

    private void EnsureAutomationReady()
    {
        if (_automation is null)
            throw new InvalidOperationException("Az UI Automation motor nincs elindítva — hívd meg előbb a StartAsync-et.");
    }

    // ===== Lista-elem kiválasztása legördülő listából =====

    /// <summary>Kiválaszt egy elemet egy legördülő listából (ComboBox) a szövege alapján.
    /// Több módszert próbál sorban, mert a vezérlők nem egyformán viselkednek:
    /// 1) a szabványos kinyitás + kiválasztás (UI Automation minta),
    /// 2) ha ez nem megy (egyedi vezérlő, nincs "kinyitás" minta), a legördülőre kattint, és
    ///    a nyíló lista elemei között keres szöveg szerint (kis/nagybetű nélkül), majd rákattint.</summary>
    private void SelectComboBoxItem(AutomationElement element, string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            throw new ArgumentException("Az Érték mezőben add meg a kiválasztandó lista-elem szövegét.");

        var combo = element.AsComboBox();

        // 1) Szabványos mód
        try
        {
            combo.Expand();
            Thread.Sleep(150);
            combo.Select(text);
            return;
        }
        catch (Exception)
        {
            // nem támogatott vagy nem találta az elemet — jöhet a kézi mód
        }

        // 2) Kézi mód: nyissuk ki kattintással, ha még nem nyílt le
        var expanded = false;
        try { expanded = combo.ExpandCollapseState == ExpandCollapseState.Expanded; } catch { }
        if (!expanded)
        {
            element.Click();
            Thread.Sleep(400);
        }

        var item = FindComboItem(element, text, out var available);
        if (item is null)
        {
            throw new InvalidOperationException(
                $"A lista-elem nem található: \"{text}\". " +
                (available.Count > 0
                    ? "A listában ezek látszanak: " + string.Join(" | ", available.Take(10)) + (available.Count > 10 ? " …" : "")
                    : "A lista nem nyílt le, vagy üres."));
        }

        try { item.Patterns.ScrollItem.PatternOrDefault?.ScrollIntoView(); } catch { }

        var selection = item.Patterns.SelectionItem.PatternOrDefault;
        if (selection is not null)
        {
            try { selection.Select(); return; }
            catch (Exception) { /* kattintás lesz */ }
        }

        item.Click();
    }

    /// <summary>A legördülő saját elemei, majd az ugyanahhoz a folyamathoz tartozó top-level
    /// ablakok (a nyíló lista gyakran külön ablak) között keres: előbb pontos, utána kis/nagybetűtől
    /// és a szélső szóközöktől független egyezés.</summary>
    private AutomationElement? FindComboItem(AutomationElement combo, string text, out List<string> available)
    {
        available = new List<string>();
        var wanted = text.Trim();

        var roots = new List<AutomationElement> { combo };
        try
        {
            var pid = combo.Properties.ProcessId.ValueOrDefault;
            roots.AddRange(_automation!.GetDesktop().FindAllChildren()
                .Where(c => c.Properties.ProcessId.ValueOrDefault == pid));
        }
        catch { /* csak a legördülő saját elemei között keresünk */ }

        foreach (var root in roots)
        {
            try
            {
                var items = root.FindAllDescendants(cf => cf.ByControlType(ControlType.ListItem));
                foreach (var candidate in items)
                {
                    var name = candidate.Name?.Trim();
                    if (!string.IsNullOrEmpty(name) && !available.Contains(name)) available.Add(name);
                    if (string.Equals(name, wanted, StringComparison.Ordinal)) return candidate;
                }

                foreach (var candidate in items)
                {
                    if (string.Equals(candidate.Name?.Trim(), wanted, StringComparison.OrdinalIgnoreCase))
                        return candidate;
                }
            }
            catch { /* ez a gyökér nem olvasható — jöhet a következő */ }
        }

        return null;
    }

    // ===== Ablak-felismerés: az elavult főablak (indító / splash / betöltő ablak) kezelése =====

    /// <summary>Visszaadja azt az ablakot, amelyben a lépés lokátora ténylegesen megtalálható.
    /// Sok alkalmazás előbb egy indító- vagy betöltő-ablakot (splash, launcher) mutat, majd azt
    /// bezárva egy MÁSIK top-level ablakot nyit — a FlaUI főablak-hivatkozása ekkor elavul, és
    /// minden kereséskor COM-hibát (pl. 0x80040201) ad. Ilyenkor végignézzük a többi top-level
    /// ablakot (a saját programunkét kihagyva), és átállunk arra, amelyik tartalmazza az elemet.</summary>
    private Window ResolveWindow(TestStep step, TimeSpan timeout)
    {
        var current = _mainWindow!;
        var locator = step.Locator;

        if (string.IsNullOrWhiteSpace(locator))
            return IsWindowAlive(current) ? current : (EnumerateOtherWindows().FirstOrDefault() ?? current);

        bool Contains(Window w) =>
            SafeContains(w, locator, step.LocatorType)
            || (!string.IsNullOrWhiteSpace(step.FallbackLocator) && SafeContains(w, step.FallbackLocator!, step.FallbackLocatorType));

        if (IsWindowAlive(current) && Contains(current))
            return current;

        var sw = Stopwatch.StartNew();
        do
        {
            foreach (var w in EnumerateOtherWindows())
            {
                if (Contains(w))
                {
                    _mainWindow = w;
                    return w;
                }
            }

            if (IsWindowAlive(current) && Contains(current))
                return current;

            Thread.Sleep(300);
        }
        while (sw.Elapsed < timeout);

        return current;
    }

    private static bool IsWindowAlive(Window window)
    {
        try
        {
            var handle = window.Properties.NativeWindowHandle.ValueOrDefault;
            return handle != IntPtr.Zero && NativeMethods.IsWindow(handle);
        }
        catch
        {
            return false;
        }
    }

    private static bool SafeContains(Window window, string locator, LocatorType type)
    {
        try { return TryFind(window, locator, type, 0) is not null; }
        catch { return false; }
    }

    /// <summary>A képernyő top-level ablakai a saját (AT Studio) folyamatunk nélkül;
    /// az előtérben lévő ablak az első, mert a frissen indult alkalmazás általában az.</summary>
    private List<Window> EnumerateOtherWindows()
    {
        var result = new List<Window>();
        try
        {
            var ownPid = Environment.ProcessId;
            var foreground = NativeMethods.GetForegroundWindow();
            foreach (var child in _automation!.GetDesktop().FindAllChildren())
            {
                try
                {
                    if (child.Properties.ControlType.ValueOrDefault != ControlType.Window) continue;
                    if (child.Properties.ProcessId.ValueOrDefault == ownPid) continue;
                    var window = child.AsWindow();
                    if (child.Properties.NativeWindowHandle.ValueOrDefault == foreground)
                        result.Insert(0, window);
                    else
                        result.Add(window);
                }
                catch { /* az ablak közben megszűnt — kihagyjuk */ }
            }
        }
        catch { /* a desktop elem nem olvasható — üres lista */ }
        return result;
    }

    private void EnsureAppRunning()
    {
        EnsureAutomationReady();
        if (_mainWindow is null)
            throw new InvalidOperationException("Nincs kezelt ablak — vegyél fel előbb egy 'LaunchApp' vagy 'AttachToWindow' lépést.");
    }

    private static string RequireLocator(string? locator)
    {
        if (string.IsNullOrWhiteSpace(locator))
            throw new ArgumentException("A lokátor (vagy érték) mező kötelező ehhez a lépéstípushoz.");
        return locator;
    }

    private static (string Key, string Value) ParseKeyValue(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw) || !raw.Contains('='))
            throw new ArgumentException("Az Érték mezőben 'attribútum=érték' formátum szükséges, pl. IsEnabled=True.");

        var idx = raw.IndexOf('=');
        return (raw[..idx].Trim(), raw[(idx + 1)..].Trim());
    }

    // A WaitStrategyRunner számára: az elem pillanatnyi állapota; null, ha az elem közben megszűnt.
    private static ElementProbe? ProbeElement(AutomationElement element)
    {
        try
        {
            var bounds = element.BoundingRectangle;
            return new ElementProbe(!element.IsOffscreen, element.IsEnabled, bounds.X, bounds.Y, bounds.Width, bounds.Height);
        }
        catch (COMException)
        {
            return null;
        }
    }

    // Átmeneti hibák, amelyeknél érdemes a timeout-on belül újrapróbálni az interakciót
    // (a FlaUI "nincs kattintható pont" kivétele típusnév alapján, hogy ne függjünk a pontos névtértől).
    private static bool IsRetryableInteractionError(Exception ex) =>
        ex is COMException || ex.GetType().Name is "NoClickablePointException" or "ElementNotAvailableException";

    private static AutomationElement FindElement(Window window, string locator, LocatorType type, TimeSpan timeout, int elementIndex = 0)
    {
        var result = Retry.WhileNull(() => TryFind(window, locator, type, elementIndex), timeout, TimeSpan.FromMilliseconds(250));
        return result.Result ?? throw new TimeoutException(
            $"Az elem nem található: {locator}" + (elementIndex > 0 ? $" ({elementIndex + 1}. találat)" : ""));
    }

    /// <summary>elementIndex esetén az összes találatot lekéri (FindAllDescendants), és a
    /// megadott 0-alapú indexűt adja vissza — XPath-nál ez nem támogatott, mert az XPath
    /// eleve egyetlen, konkrét elemre mutat, nincs értelme "hányadik találat"-ot kérni rá.</summary>
    private static AutomationElement? TryFind(Window window, string locator, LocatorType type, int elementIndex = 0)
    {
        if (type == LocatorType.XPath)
        {
            if (elementIndex > 0)
                throw new NotSupportedException("XPath lokátornál nem támogatott az elem-index — az XPath eleve egyetlen elemre mutat.");
            return window.FindFirstByXPath(locator);
        }

        var matches = type switch
        {
            LocatorType.Id => window.FindAllDescendants(cf => cf.ByAutomationId(locator)),
            LocatorType.Name => window.FindAllDescendants(cf => cf.ByName(locator)),
            LocatorType.ClassName => window.FindAllDescendants(cf => cf.ByClassName(locator)),
            _ => throw new NotSupportedException($"'{type}' lokátor-típus nem támogatott desktop automatizálásnál (Id, Name, ClassName, XPath közül választhatsz).")
        };

        return elementIndex < matches.Length ? matches[elementIndex] : null;
    }

    public void Dispose()
    {
        if (_weLaunchedApp)
        {
            try { _app?.Close(); } catch { /* ignore */ }
        }

        _app?.Dispose();
        _automation?.Dispose();
    }

    private static class NativeMethods
    {
        [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Auto)]
        public static extern IntPtr FindWindow(string? lpClassName, string lpWindowName);

        [DllImport("user32.dll")]
        public static extern bool IsWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        public static extern IntPtr GetForegroundWindow();

        // ===== Felvevő mód: alacsony szintű egér-/billentyűzet-hook =====

        public const int WH_MOUSE_LL = 14;
        public const int WH_KEYBOARD_LL = 13;
        public const int WM_LBUTTONDOWN = 0x0201;
        public const int WM_LBUTTONUP = 0x0202;
        public const int WM_RBUTTONDOWN = 0x0204;
        public const int WM_KEYDOWN = 0x0100;
        public const uint VK_RETURN = 0x0D;
        public const uint VK_TAB = 0x09;
        public const uint VK_BACK = 0x08;
        public const uint VK_DELETE = 0x2E;

        // A dupla kattintás detektálásához: a WH_MOUSE_LL hook NEM kapja meg a
        // WM_LBUTTONDBLCLK üzenetet (azt csak egy konkrét ablak ablak-eljárása
        // szintetizálja, CS_DBLCLKS stílus esetén, a hook-feldolgozás UTÁN) — ezért
        // a két egymást követő WM_LBUTTONDOWN időbeli és térbeli közelségéből MAGUNKNAK
        // kell eldöntenünk, hogy az dupla kattintásnak számít-e, a rendszer saját
        // dupla kattintás-beállításai (idő/távolság-tolerancia) alapján.
        public const int SM_CXDOUBLECLK = 36;
        public const int SM_CYDOUBLECLK = 37;

        // A húzás-és-elengedés (drag&drop) felismeréséhez: a rendszer saját "húzási
        // küszöbét" (hány pixelt kell elmozdulni lenyomott gomb mellett ahhoz, hogy az
        // már húzásnak számítson, nem csak egy remegő kattintásnak) használjuk — ez
        // dönti el, hogy egy WM_LBUTTONDOWN + WM_LBUTTONUP pár sima kattintásnak vagy
        // húzásnak számít-e.
        public const int SM_CXDRAG = 68;
        public const int SM_CYDRAG = 69;

        [DllImport("user32.dll")]
        public static extern uint GetDoubleClickTime();

        [DllImport("user32.dll")]
        public static extern int GetSystemMetrics(int nIndex);

        public delegate IntPtr LowLevelMouseProc(int nCode, IntPtr wParam, IntPtr lParam);
        public delegate IntPtr LowLevelKeyboardProc(int nCode, IntPtr wParam, IntPtr lParam);

        [StructLayout(LayoutKind.Sequential)]
        public struct POINT
        {
            public int x;
            public int y;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct MSLLHOOKSTRUCT
        {
            public POINT pt;
            public uint mouseData;
            public uint flags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct KBDLLHOOKSTRUCT
        {
            public uint vkCode;
            public uint scanCode;
            public uint flags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        [DllImport("user32.dll", SetLastError = true)]
        public static extern IntPtr SetWindowsHookEx(int idHook, LowLevelMouseProc lpfn, IntPtr hMod, uint dwThreadId);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern IntPtr SetWindowsHookEx(int idHook, LowLevelKeyboardProc lpfn, IntPtr hMod, uint dwThreadId);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool UnhookWindowsHookEx(IntPtr hhk);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

        [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        public static extern IntPtr GetModuleHandle(string? lpModuleName);

        [DllImport("user32.dll")]
        public static extern bool GetKeyboardState(byte[] lpKeyState);

        [DllImport("user32.dll")]
        public static extern uint MapVirtualKey(uint uCode, uint uMapType);

        [DllImport("user32.dll")]
        public static extern IntPtr GetKeyboardLayout(uint idThread);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern int ToUnicodeEx(
            uint wVirtKey, uint wScanCode, byte[] lpKeyState,
            [Out, MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder pwszBuff,
            int cchBuff, uint wFlags, IntPtr dwhkl);

        /// <summary>Egy virtuális billentyűkódot ("VK_...") a jelenlegi billentyűzet-
        /// kiosztás és Shift/CapsLock állapot szerint tényleges karakterré alakít — pl.
        /// Shift+'a' VK-ból 'A'-t ad. Null-t ad vissza vezérlő-/funkcióbillentyűknél
        /// (F1-F12, nyilak, stb.), amikhez nincs értelmes karakter-megfelelő.</summary>
        public static char? VirtualKeyToChar(uint vkCode)
        {
            try
            {
                var keyboardState = new byte[256];
                if (!GetKeyboardState(keyboardState))
                    return null;

                var scanCode = MapVirtualKey(vkCode, 0);
                var sb = new System.Text.StringBuilder(4);
                var result = ToUnicodeEx(vkCode, scanCode, keyboardState, sb, sb.Capacity, 0, GetKeyboardLayout(0));

                return result > 0 && sb.Length > 0 ? sb[0] : (char?)null;
            }
            catch
            {
                return null;
            }
        }
    }

    /// <summary>
    /// A képernyő adott pontján lévő elemet adja vissza — ez a mechanizmus a teljes
    /// képernyőn működik, NEM csak a mi elindított/csatolt ablakunk fáján belül, ezért
    /// felugró menükben, context menu-kben, tooltipekben is használható, kattintás nélkül.
    /// </summary>
    public Task<DesktopElementNode?> GetElementAtPointAsync(int x, int y, CancellationToken cancellationToken = default)
    {
        if (_automation is null)
            return Task.FromResult<DesktopElementNode?>(null);

        return Task.Run(() =>
        {
            try
            {
                var element = _automation.FromPoint(new System.Drawing.Point(x, y));
                if (element is null)
                    return null;

                var automationId = SafeGet(() => element.AutomationId);
                var name = SafeGet(() => element.Name);
                var className = SafeGet(() => element.ClassName);
                var controlType = SafeGet(() => element.ControlType.ToString());

                var (automationIdIndex, automationIdCount) = ComputeMatchInfo(element, automationId, e => SafeGet(() => e.AutomationId));
                var (nameIndex, nameCount) = ComputeMatchInfo(element, name, e => SafeGet(() => e.Name));
                var (classNameIndex, classNameCount) = ComputeMatchInfo(element, className, e => SafeGet(() => e.ClassName));

                // Összetett vezérlőknél (pl. maszkolt szövegmező) az egér alatt a BELSŐ elem van
                // (pl. AutomationId="DisplayText"), a fejlesztő x:Name-je viszont a KÜLSŐ vezérlőn.
                // Ezért a szülők közül is felajánljuk azokat, amelyeknek van AutomationId-ja.
                var ancestors = new List<DesktopElementNode>();
                try
                {
                    var parent = element.Parent;
                    for (var hops = 0; parent is not null && hops < 8 && ancestors.Count < 4; hops++, parent = parent.Parent)
                    {
                        var parentType = SafeGet(() => parent.ControlType.ToString());
                        // A top-level ablak (és az üres azonosítójú Pane) már nem "elem", hanem környezet — ott megállunk.
                        if (parentType == "Window" || (parentType == "Pane" && string.IsNullOrWhiteSpace(SafeGet(() => parent.AutomationId))))
                            break;

                        var parentId = SafeGet(() => parent.AutomationId);
                        if (string.IsNullOrWhiteSpace(parentId) || parentId == automationId)
                            continue;

                        var parentRef = parent;
                        var (parentIndex, parentCount) = ComputeMatchInfo(parentRef, parentId, e => SafeGet(() => e.AutomationId));
                        ancestors.Add(new DesktopElementNode
                        {
                            AutomationId = parentId,
                            Name = SafeGet(() => parentRef.Name),
                            ClassName = SafeGet(() => parentRef.ClassName),
                            ControlType = parentType,
                            AutomationIdMatchIndex = parentIndex,
                            AutomationIdMatchCount = parentCount
                        });
                    }
                }
                catch
                {
                    // a szülők listája csak kiegészítő információ
                }

                var extraXPaths = BuildExtraXPaths(element, automationId, name, className, controlType);

                var shownText = "";
                try
                {
                    shownText = (ReadElementTextDeep(element) ?? "").Replace("\r", " ").Replace("\n", " ").Trim();
                    if (shownText.Length > 300)
                        shownText = shownText[..300] + "…";
                }
                catch
                {
                    // a kiolvasott érték csak kiegészítő információ
                }

                return new DesktopElementNode
                {
                    Text = shownText,
                    Ancestors = ancestors,
                    ExtraXPaths = extraXPaths,
                    AutomationId = automationId,
                    Name = name,
                    ClassName = className,
                    ControlType = controlType,
                    AutomationIdMatchIndex = automationIdIndex,
                    AutomationIdMatchCount = automationIdCount,
                    NameMatchIndex = nameIndex,
                    NameMatchCount = nameCount,
                    ClassNameMatchIndex = classNameIndex,
                    ClassNameMatchCount = classNameCount
                };
            }
            catch
            {
                return null;
            }
        }, cancellationToken);
    }

    /// <summary>Többtulajdonságú és név-alapú XPath-jelöltek. Csak olyan kerül a listába, amelyik
    /// ténylegesen megtalálja a kijelölt elemet — és megadja, hányadik az egyező elemek között.</summary>
    private List<DesktopLocatorExtra> BuildExtraXPaths(AutomationElement element, string automationId, string name, string className, string controlType)
    {
        var result = new List<DesktopLocatorExtra>();
        if (string.IsNullOrWhiteSpace(controlType))
            return result;

        static string Lit(string s) => s.Contains('"') ? "'" + s + "'" : "\"" + s + "\"";

        var candidates = new List<(string Label, string XPath)>();
        var hasId = !string.IsNullOrWhiteSpace(automationId);
        var hasName = !string.IsNullOrWhiteSpace(name);
        var hasClass = !string.IsNullOrWhiteSpace(className);

        if (hasId && hasName)
            candidates.Add(("XPath (AutomationId + Name)", $"//{controlType}[@AutomationId={Lit(automationId)} and @Name={Lit(name)}]"));
        if (hasName)
            candidates.Add(("XPath (Name)", $"//{controlType}[@Name={Lit(name)}]"));
        if (hasClass && hasName)
            candidates.Add(("XPath (ClassName + Name)", $"//{controlType}[@ClassName={Lit(className)} and @Name={Lit(name)}]"));

        FlaUI.Core.AutomationElements.AutomationElement? root;
        try { root = FindTopLevelWindow(element) ?? _mainWindow; }
        catch { root = _mainWindow; }
        if (root is null)
            return result;

        foreach (var (label, xpath) in candidates)
        {
            try
            {
                var matches = root.FindAllByXPath(xpath);
                var index = Array.FindIndex(matches, e => e.Equals(element));
                if (index < 0)
                    continue;

                result.Add(new DesktopLocatorExtra
                {
                    Label = label,
                    Value = xpath,
                    MatchIndex = index + 1,
                    MatchCount = matches.Length
                });
            }
            catch
            {
                // egy hibás/nem támogatott XPath ne akassza meg a többit
            }
        }

        return result;
    }

    /// <summary>Megszámolja, hány elem osztozik ugyanazon a tulajdonság-értéken a target
    /// ELEM TÉNYLEGES top-level ablakán belül, és hányadik a talált (target) elem
    /// közöttük. FONTOS: szándékosan NEM a driver _mainWindow mezőjét használja
    /// keresési körnek, hanem a target szülőláncán felfelé sétálva megkeresi a
    /// ténylegesen őt tartalmazó Window-t — enélkül több-ablakos vagy lapozott
    /// alkalmazásoknál (pl. Windows Beállítások, ahol navigáció közben új top-level
    /// ablak jöhet létre, vagy a tartalom más ablakba kerül) a _mainWindow elavulhat,
    /// és a keresés hamisan 0 találatot adna vissza olyan elemeknél is, amikből
    /// ténylegesen több van a képernyőn. Az Index 1-alapú, emberi számozású
    /// (1 = első találat).</summary>
    private (int Index, int Count) ComputeMatchInfo(AutomationElement target, string value, Func<AutomationElement, string> selector)
    {
        if (string.IsNullOrWhiteSpace(value))
            return (0, 0);

        try
        {
            var root = FindTopLevelWindow(target) ?? _mainWindow;
            if (root is null)
                return (0, 0);

            var all = root.FindAllDescendants();
            var matches = all.Where(e => selector(e) == value).ToArray();
            var zeroBasedIndex = Array.FindIndex(matches, e => e.Equals(target));
            return (Math.Max(0, zeroBasedIndex) + 1, matches.Length);
        }
        catch
        {
            return (0, 0);
        }
    }

    /// <summary>Felfelé sétál a target szülőláncán, amíg egy Window ControlType-ú elemet
    /// nem talál — ez a target elemet TÉNYLEGESEN tartalmazó, aktuális top-level ablak.
    /// Null-t ad vissza, ha valamiért nem sikerül (pl. az elem közben eltűnt) — ilyenkor
    /// a hívó a driver _mainWindow mezőjére esik vissza, tartalék megoldásként.</summary>
    private static Window? FindTopLevelWindow(AutomationElement element)
    {
        try
        {
            var current = element;
            while (current is not null)
            {
                if (current.ControlType == FlaUI.Core.Definitions.ControlType.Window)
                    return current.AsWindow();

                current = current.Parent;
            }
        }
        catch
        {
            // ha a szülőlánc bejárása közben bármi hibázik (pl. az elem közben
            // eltűnt/invalidálódott), csendben null-t adunk vissza — a hívó tud
            // ezzel mit kezdeni (visszaesik _mainWindow-ra).
        }

        return null;
    }

    private static string SafeGet(Func<string?> getter)
    {
        try { return getter() ?? ""; }
        catch { return ""; }
    }

}