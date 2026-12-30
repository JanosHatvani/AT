using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using AT.App.Models;
using AT.App.Services;
using AT.Automation.Mobile;
using AT.Core.Contracts;
using AT.Core.Models;
using AT.Infrastructure;
using AT.App.Views;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AT.App.ViewModels;

public sealed partial class MobileTestViewModel : ObservableObject, INavigationAware
{
    private readonly MobileAutomationDriver _driver;
    private readonly INotificationService _notificationService;
    private readonly AT.Infrastructure.ITestSuiteFileService _fileService;
    private readonly AT.Infrastructure.ISavedTestsService _savedTestsService;
    private readonly AT.Infrastructure.ISettingsService _settingsService;
    private readonly IMobileMirrorWindowService _mirrorWindowService;
    private readonly ITestRunHistoryService _historyService;
    private readonly ITestReportService _reportService;
    private readonly DispatcherTimer _mirrorTimer;
    private bool _isRefreshingDeviceStatus;
    private readonly DispatcherTimer _deviceStatusTimer;
    private readonly IScheduledTaskService _scheduledTaskService;
    private readonly ISchedulerService _schedulerService;
    private readonly ITestCategoryService _categoryService;
    private readonly IAndroidSdkInstallerService _androidSdkInstallerService;

    /// <summary>
    /// Amíg egy szövegmezőt figyelünk (_pendingTypingTarget), a billentyűzet-zónában
    /// (a képernyő alsó ~45%-a) történő koppintásokat kiszűrjük — DE a szoftveres
    /// billentyűzet "Kész/Tovább/Küldés" (Return/Submit) gombja IS ebben a zónában van,
    /// és ennek megnyomását nem tudjuk közvetlenül, megbízhatóan érzékelni (az Android
    /// IME-rétegében történik, nem a nyers érintés-eseményekben). Ehelyett minden
    /// kiszűrt billentyűzet-koppintásnál ÚJRAINDÍTJUK ezt az időzítőt — ha egy rövid
    /// ideig (lásd TypingFlushDebounceDelay) nem érkezik újabb billentyűzet-koppintás,
    /// feltételezzük, hogy a felhasználó végzett a gépeléssel (akár Return-nel/"Kész"
    /// gombbal zárta le, akár csak szünetet tartott), és AUTOMATIKUSAN lezárjuk a mezőt.
    /// </summary>
    private readonly DispatcherTimer _typingFlushDebounceTimer;

    private static readonly TimeSpan TypingFlushDebounceDelay = TimeSpan.FromMilliseconds(800);

    /// <summary>
    /// Igaz, ha nincs telepített/beállított Android SDK — a nézet ekkor egy
    /// figyelmeztető sávot mutat, és a Futtatás/Mentés/Ütemezés gombok inaktívak
    /// maradnak (lásd CanRun()). A MainViewModel navigáláskor (RefreshAndroidSdkStatusCommand)
    /// és a felvett SDK-telepítő dialógus lezárása után is frissíti ezt az állapotot.
    /// </summary>
    [ObservableProperty]
    private bool isAndroidSdkMissing;

    partial void OnIsAndroidSdkMissingChanged(bool value) => RunStepsCommand.NotifyCanExecuteChanged();

    [RelayCommand]
    private void RefreshAndroidSdkStatus()
    {
        IsAndroidSdkMissing = !_androidSdkInstallerService.IsInstalled();
    }

    /// <summary>A figyelmeztető sáv "Telepítés most" gombja — ugyanazt a dialógust nyitja meg,
    /// mint a navigáció-elfogás (MainViewModel), hogy a nézeten belül maradva is pótolható
    /// legyen a hiányzó SDK, nem csak a menüpontra való (újra-)kattintással.</summary>
    [RelayCommand]
    private void OpenAndroidSdkSetup()
    {
        AT.App.Views.AndroidSdkSetupWindow.Show(Application.Current.MainWindow, _androidSdkInstallerService);
        RefreshAndroidSdkStatus();
    }

    /// <summary>A folyamatban lévő (vagy legutóbb befejezett) futtatás képernyőkép-mappája — null, ha ehhez a futtatáshoz nem készül kép.</summary>
    private string? _currentRunScreenshotFolder;
    private string? _lastVideoPath;
    private AT.App.Services.RunProgressHandle? _progress;

    /// <summary>A legutóbbi futtatás összegzése — a "Riport exportálása" gomb ezt írja ki HTML-be.</summary>
    private TestRunRecord? _lastRunRecord;

    public bool HasLastRun => _lastRunRecord is not null;

    // ===================== ESZKÖZ-ÁLLAPOT (Csatlakoztatva: <telefon neve> sáv) =====================

    /// <summary>Igaz, ha az utolsó ellenőrzéskor volt egy használható (nem unauthorized/offline)
    /// ADB-eszköz csatlakoztatva. A nézet ez alapján dönt zöld/piros jelző-pötty között.</summary>
    [ObservableProperty]
    private bool isDeviceConnected;

    /// <summary>Emberi olvasásra szánt állapot-szöveg, pl. "Csatlakoztatva: SM-S911B (R58N70ABCDE)",
    /// "Az eszköz engedélyre vár a telefonon" vagy "Nincs csatlakoztatott eszköz".</summary>
    [ObservableProperty]
    private string deviceStatusText = "Eszközállapot ellenőrzése…";

    /// <summary>
    /// Újra lekérdezi az ADB-n keresztül csatlakoztatott eszköz állapotát — a nézet
    /// betöltésekor (konstruktor), a "Frissítés" gomb kattintására, VALAMINT a
    /// _deviceStatusTimer-en keresztül automatikusan, 3 másodpercenként. A
    /// _isRefreshingDeviceStatus reentrancy-védelem biztosítja, hogy egyszerre
    /// legfeljebb egy lekérdezés (adb-folyamat) fusson — ha egy korábbi hívás még
    /// nem fejeződött be, a következő tick/kattintás egyszerűen kimarad.
    /// </summary>
    [RelayCommand]
    private async Task RefreshDeviceStatusAsync()
    {
        if (_isRefreshingDeviceStatus)
            return;

        _isRefreshingDeviceStatus = true;
        try
        {
            DeviceStatusText = "Eszközállapot ellenőrzése…";

            MobileDeviceInfo info;
            try
            {
                info = await _driver.GetConnectedDeviceInfoAsync();
            }
            catch (Exception ex)
            {
                IsDeviceConnected = false;
                DeviceStatusText = $"Eszközállapot lekérdezése sikertelen: {ex.Message}";
                return;
            }

            if (info.IsConnected)
            {
                IsDeviceConnected = true;
                DeviceStatusText = string.IsNullOrWhiteSpace(info.DeviceModel)
                    ? $"Csatlakoztatva ({info.SerialNumber})"
                    : $"Csatlakoztatva: {info.DeviceModel} ({info.SerialNumber})";
            }
            else if (info.IsUnauthorizedOrOffline)
            {
                IsDeviceConnected = false;
                DeviceStatusText = $"Az eszköz ({info.SerialNumber}) csatlakoztatva van, de engedélyre vár — " +
                                    "fogadd el az USB-hibakeresési engedélykérést a telefon képernyőjén.";
            }
            else
            {
                IsDeviceConnected = false;
                DeviceStatusText = "Nincs csatlakoztatott eszköz — csatlakoztass egy telefont USB-n, és engedélyezd rajta az USB-hibakeresést.";
            }
        }
        finally
        {
            _isRefreshingDeviceStatus = false;
        }
    }

    // StartEmulator/StopEmulator kikommentelve: jelenleg valós, USB-n csatlakoztatott
    // Android eszközzel dolgozunk emulátor helyett, nincs szükség AVD-indításra.
    // Az enum-értékek és a driver-oldali logika megmaradnak, csak a UI-oldali
    // kényszerítő hivatkozásokat vettük ki, hogy StartEmulator nélkül is helyesen
    // működjön minden (alapértelmezett művelet, lokátor/érték-szükséglet stb.).
    private static readonly MobileStepAction[] NoLocatorActions =
    {
        MobileStepAction.RepeatTimes, MobileStepAction.EndBlock,
        //MobileStepAction.StartEmulator,
        MobileStepAction.LaunchApp, MobileStepAction.Swipe,
        MobileStepAction.TapPoint, MobileStepAction.LongPressPoint, MobileStepAction.SwipePoints,
        MobileStepAction.PinchOpen, MobileStepAction.PinchClose,
        MobileStepAction.Wait, MobileStepAction.Close, MobileStepAction.AssertScreenshot, MobileStepAction.RunMacro,
        //MobileStepAction.StopEmulator
    };

    private static readonly MobileStepAction[] NoValueActions =
    {
        MobileStepAction.IfVisible, MobileStepAction.IfNotVisible, MobileStepAction.WhileVisible, MobileStepAction.EndBlock,
        MobileStepAction.Click, MobileStepAction.LongPress, MobileStepAction.Clear,
        MobileStepAction.ScrollToElement, MobileStepAction.WaitVisible, MobileStepAction.WaitPresent,
        MobileStepAction.WaitAbsent, MobileStepAction.Wait, MobileStepAction.Close,
        MobileStepAction.AssertVisible, MobileStepAction.AssertNotVisible,
        //MobileStepAction.StopEmulator
    };

    private static readonly LocatorType[] SupportedLocatorTypes =
        { LocatorType.Id, LocatorType.XPath, LocatorType.ClassName, LocatorType.Name, LocatorType.AccessibilityId };

    public string Title => "Mobil (Android) tesztelés";
    public string Description => "";

    public ObservableCollection<TestStepRow> Steps { get; } = new();

    [ObservableProperty]
    private string testName = "";

    // A teszt leírása (legfeljebb 500 karakter) — az XML-be is mentődik.
    [ObservableProperty]
    private string testDescription = "";

    public int TestDescriptionLength => TestDescription?.Length ?? 0;

    partial void OnTestDescriptionChanged(string value) => OnPropertyChanged(nameof(TestDescriptionLength));

    // A szerkesztett lépés rövid megjegyzése.
    [ObservableProperty]
    private string newNote = "";

    [ObservableProperty]
    private string selectedCategoryId = "";

    /// <summary>Csak az Android platformra engedélyezett kategóriák — lásd Beállítások, Teszt-kategóriák.</summary>
    public ObservableCollection<TestCategory> AvailableCategories { get; } = new();

    private void LoadAvailableCategories()
    {
        AvailableCategories.Clear();
        foreach (var category in _categoryService.GetCategoriesForTarget(AutomationTarget.Android))
            AvailableCategories.Add(category);

        if (AvailableCategories.All(c => c.Id != SelectedCategoryId))
            SelectedCategoryId = AvailableCategories.FirstOrDefault()?.Id ?? "";
    }

    partial void OnSelectedCategoryIdChanged(string value) => RunStepsCommand.NotifyCanExecuteChanged();

    public IReadOnlyList<MobileStepAction> AvailableActions { get; } = Enum.GetValues<MobileStepAction>();
    public IReadOnlyList<LocatorType> AvailableLocatorTypes { get; } = SupportedLocatorTypes;
    public IReadOnlyList<string> SwipeDirections { get; } = new[] { "Fel", "Le", "Balra", "Jobbra" };

    // Az alapértelmezett művelet StartEmulator helyett LaunchApp — mivel valós
    // eszközzel dolgozunk, a lépéssor jellemzően LaunchApp-pal kezdődik.
    // A mező (és a belőle generált NewAction property) NEM kommentelhető ki:
    // erre épül IsLocatorNeeded, IsValueNeeded, IsSwipeDirection, AddStep,
    // EditStep, CancelEdit és a lépésnév-építés is.
    [ObservableProperty]
    private MobileStepAction newAction = MobileStepAction.LaunchApp;

    [ObservableProperty]
    private LocatorType newLocatorType = LocatorType.Id;

    [ObservableProperty]
    private string newLocator = string.Empty;

    [ObservableProperty]
    private string newValue = string.Empty;

    [ObservableProperty]
    private int newTimeoutSeconds = 10;

    /// <summary>Ha a lokátor több elemre is illik (pl. egy lista minden sorában ugyanaz az
    /// AutomationId ismétlődik), ez adja meg, hányadik találattal dolgozzon a lépés
    /// — 1-alapú, EMBERI számozás (1 = első elem) — üresen az első találat. Szövegként tárolva, mert szabad
    /// szöveges beviteli mező; az AddStep-ben alakul TestStep.ElementIndex-szé.</summary>
    [ObservableProperty]
    private string newElementIndex = "";

    /// <summary>Hiba esetén ennyiszer próbálja újra a lépést, mielőtt véglegesen hibásnak
    /// jelölné — lásd TestStep.RetryCount.</summary>
    [ObservableProperty]
    private int newRetryCount;

    // Várakozás a lépés sikeres lefutása után (mp) — lásd TestStep.DelayAfterSeconds.
    [ObservableProperty]
    private int newDelayAfterSeconds;

    // Várakozási stratégia az elem-interakció előtt — lásd TestStep.WaitStrategy. Új lépéseknél
    // alapból "Kattintható" (stabilabb tesztek); a régi, betöltött lépéseknél az eredeti érték marad.
    [ObservableProperty]
    private WaitStrategy newWaitStrategy = WaitStrategy.Clickable;

    /// <summary>"Self-healing" tartalék lokátor — lásd TestStep.FallbackLocator.</summary>
    [ObservableProperty]
    private string newFallbackLocator = "";

    [ObservableProperty]
    private LocatorType newFallbackLocatorType = LocatorType.Id;

    /// <summary>Ha be van jelölve, a lépés hibája NEM szakítja meg a futtatást.</summary>
    [ObservableProperty]
    private bool newContinueOnError;

    // "Várt hiba": a lépésnek hibára kell futnia (lásd TestStep.ExpectFailure).
    [ObservableProperty]
    private bool newExpectFailure;

    // „Mindig lefut” lépés: hiba után is lefut (lásd TestStep.AlwaysRun).
    [ObservableProperty]
    private bool newAlwaysRun;

    // Teljesítménymérés: legfeljebb ennyi mp-ig tarthat a lépés (üres/0 = nincs korlát) — lásd TestStep.MaxDurationSeconds.
    [ObservableProperty]
    private string newMaxDuration = "";

    /// <summary>Ha be van jelölve, a lépést a futtatás átugorja — meg sem kísérli végrehajtani.</summary>
    [ObservableProperty]
    private bool newSkip;

    /// <summary>A lépés saját azonosító címkéje — automatikusan generált, felülírható.</summary>
    [ObservableProperty]
    private string newLabel = "";

    /// <summary>Siker esetén ugrás célja (másik lépés Label-je) — üresen a normál, következő lépés jön.</summary>
    [ObservableProperty]
    private string? newOnSuccessGoToLabel;

    /// <summary>Hiba esetén ugrás célja (másik lépés Label-je) — üresen a ContinueOnError dönt.</summary>
    [ObservableProperty]
    private string? newOnFailureGoToLabel;

    /// <summary>A lépéslistában szereplő Label-ek + egy "— következő —" opció, ugrás-célpont választáshoz a ComboBox-okban.</summary>
    public IEnumerable<string> AvailableGoToLabels =>
        new[] { "" }.Concat(Steps.Select(s => s.Step.Label).Where(l => !string.IsNullOrWhiteSpace(l)));

    [ObservableProperty]
    private bool isRunning;

    [ObservableProperty]
    private BitmapSource? screenImage;

    [ObservableProperty]
    private bool isMirroring;

    [ObservableProperty]
    private bool isPicking;

    /// <summary>Igaz, amíg a Felvevő mód aktív — lásd ToggleRecordingCommand.</summary>
    [ObservableProperty]
    private bool isRecording;

    /// <summary>Igaz, ha az Élő kijelző önálló ablaka jelenleg látható. A fő nézet ez alapján
    /// dönti el, hogy mutassa-e az "Élő kijelző megnyitása" gombot.</summary>
    [ObservableProperty]
    private bool isMirrorWindowOpen;

    public ObservableCollection<LocatorCandidate> InspectorCandidates { get; } = new();

    public bool HasInspectorResult => InspectorCandidates.Count > 0;

    /// <summary>
    /// A lépéslistában kijelölt sor — sorra kattintva állítódik be (lásd MobileTestView.xaml,
    /// SelectStepCommand). A billentyűparancsok (Delete, Ctrl+D, Ctrl+↑/↓, F5-ös "Innentől"
    /// nincs erre kötve, mert az egy külön gomb, de a Delete/Duplikálás/Mozgatás igen) ezen
    /// keresztül tudják, melyik lépésre vonatkozzanak.
    /// </summary>
    [ObservableProperty]
    private TestStepRow? selectedStep;

    [RelayCommand]
    private void SelectStep(TestStepRow? row) => SelectedStep = row;

    // ===================== BESZÚRÁS A KIJELÖLT UTÁN + FELVÉTEL SZÜNET =====================

    /// <summary>Ha be van kapcsolva, az új (kézzel felvett vagy rögzített) lépés a kijelölt lépés UTÁN kerül
    /// be a listába, nem a végére; az új lépés kijelölődik, így a következő is utána jön.</summary>
    [ObservableProperty]
    private bool insertAfterSelected = true;

    /// <summary>A felvétel szüneteltetve van: a Felvevő módban végzett műveleteket nem rögzíti.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PauseButtonLabel))]
    private bool isRecordingPaused;

    public string PauseButtonLabel => IsRecordingPaused ? "Folytatás" : "Szünet";

    partial void OnIsRecordingChanged(bool value)
    {
        if (!value)
            IsRecordingPaused = false;
    }

    [RelayCommand]
    private void TogglePauseRecording()
    {
        if (!IsRecording)
            return;

        IsRecordingPaused = !IsRecordingPaused;
        _notificationService.Show(
            IsRecordingPaused ? "Felvétel szüneteltetve — a műveletek nem kerülnek rögzítésre." : "Felvétel folytatódik.",
            NotificationType.Info);
    }

    /// <summary>Lépés felvétele a listába a "Beszúrás a kijelölt után" beállítás szerint.</summary>
    private void AddStepRow(TestStepRow row)
    {
        var index = SelectedStep is null ? -1 : Steps.IndexOf(SelectedStep);
        if (InsertAfterSelected && index >= 0)
        {
            Steps.Insert(index + 1, row);
            SelectedStep = row;
        }
        else
        {
            Steps.Add(row);
        }
    }

    /// <summary>Rögzített lépés felvétele — szünet alatt eldobja.</summary>
    private void AddRecordedStepRow(TestStepRow row)
    {
        if (IsRecordingPaused)
            return;

        AddStepRow(row);
    }


    // ===================== FUTÁSIDŐ-BECSLÉS =====================

    /// <summary>"Becsült futásidő: kb. 12 mp" — a korábbi futások alapján, a lépéslista fejlécében.</summary>
    [ObservableProperty]
    private string estimateText = "";

    private CancellationTokenSource? _estimateCts;

    partial void OnTestNameChanged(string value) => _ = RefreshEstimateAsync(delay: true);

    private async Task RefreshEstimateAsync(bool delay = false)
    {
        _estimateCts?.Cancel();
        var cts = _estimateCts = new CancellationTokenSource();
        try
        {
            if (delay)
                await Task.Delay(700, cts.Token);

            var name = TestName?.Trim() ?? "";
            var estimate = name.Length == 0
                ? null
                : await AT.Infrastructure.RunEstimator.EstimateAsync(_historyService, name, AutomationTarget.Android);
            if (cts.IsCancellationRequested)
                return;

            EstimateText = estimate is { } value ? $"· becsült futásidő: kb. {AT.Infrastructure.RunEstimator.Format(value)}" : "";
        }
        catch (OperationCanceledException)
        {
        }
        catch
        {
            // a becslés nem kritikus
        }
    }

    private async Task SetRunEstimateAsync(AT.App.Services.RunProgressHandle? progress)
    {
        if (progress is null)
            return;

        try
        {
            progress.SetEstimate(await AT.Infrastructure.RunEstimator.EstimateAsync(_historyService, TestName, AutomationTarget.Android));
        }
        catch
        {
            // a becslés nem kritikus
        }
    }

    // ===================== ELEMTÁR (elnevezett lokátorok) =====================

    /// <summary>Az Elemtár ehhez a modulhoz felvett elemei — a lépésszerkesztő "Elemtárból…" listája.</summary>
    public ObservableCollection<ElementDefinition> CatalogElements { get; } = new();

    /// <summary>Be van jelölve: a lépés az Elemtár elemére hivatkozik (követi a változásait). Alapból az elem adatai a mezőkbe másolódnak.</summary>
    [ObservableProperty]
    private bool catalogLinkAsReference;

    /// <summary>A legutóbb az Elemtárból kiválasztott elem (a lépésszerkesztőben jelzi, mi lett kiválasztva).</summary>
    [ObservableProperty]
    private string? pickedElementText;

    private ElementDefinition? _pickedElement;

    // Az Elemtár elem-kiválasztó ablaka: csoportfa + kereső, sok elemnél is áttekinthető.
    [RelayCommand]
    private void PickCatalogElement()
    {
        var window = new AT.App.Views.ElementPickerWindow(ElementCatalog.Entries.Where(e => e.Target == AutomationTarget.Android))
        {
            Owner = System.Windows.Application.Current.MainWindow
        };

        if (window.ShowDialog() == true && window.SelectedElement is { } element)
            ApplyCatalogElement(element);
    }

    private void ApplyCatalogElement(ElementDefinition value)
    {
        if (CatalogLinkAsReference)
        {
            // Hivatkozás: a lépés az elem nevére mutat, a lokátort és a tartalékot futáskor az Elemtárból veszi.
            NewLocatorType = value.LocatorType;
            NewLocator = ElementCatalog.ToReference(value);
        }
        else
        {
            // Másolat: az elem adatai a lépés mezőibe kerülnek (a lépés ettől függetlenül működik, az Elemtár későbbi módosítását nem követi).
            NewLocatorType = value.LocatorType;
            NewLocator = value.Locator;
            NewFallbackLocatorType = value.FallbackLocatorType;
            NewFallbackLocator = value.FallbackLocator ?? string.Empty;
        }

        _pickedElement = value;
        PickedElementText = $"{value.FullName} ({(CatalogLinkAsReference ? "hivatkozás" : "másolat")})";
    }

    /// <summary>A lépés lokátora az Elemtár egy elemére hivatkozik ("@Név")? Ilyenkor a tényleges lokátor és tartalék az Elemtárból jön.</summary>
    public bool IsCatalogReference => !string.IsNullOrEmpty(CatalogReferenceInfo);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCatalogReference))]
    private string? catalogReferenceInfo;

    partial void OnNewLocatorChanged(string value)
    {
        // Ha a lokátort kézzel átírják, már nem a kiválasztott elem adata.
        if (_pickedElement is not null && value != _pickedElement.Locator && value != ElementCatalog.ToReference(_pickedElement))
        {
            _pickedElement = null;
            PickedElementText = null;
        }

        RefreshCatalogReferenceInfo();
    }

    private void RefreshCatalogReferenceInfo()
        => CatalogReferenceInfo = ElementCatalog.IsReference(NewLocator)
            ? AT.App.Converters.ElementReferenceInfoConverter.Describe(NewLocator, AutomationTarget.Android, singleLine: false)
            : null;

    private void RefreshCatalogElements()
    {
        CatalogElements.Clear();
        foreach (var element in ElementCatalog.Entries.Where(e => e.Target == AutomationTarget.Android).OrderBy(e => e.FullName, StringComparer.CurrentCultureIgnoreCase))
            CatalogElements.Add(element);
    }

    private TestStepRow? _editingRow;

    /// <summary>A blokk-lépések (Ha / Ismételd / Amíg … Blokk vége) behúzásának frissítése a lépéslistában.</summary>
    private void RefreshBlockIndents()
    {
        var indents = AT.Infrastructure.BlockFlow.ComputeIndents(Steps.Select(r => r.Step).ToList());
        for (var i = 0; i < Steps.Count && i < indents.Length; i++)
            Steps[i].IndentLevel = indents[i];
    }

    public bool IsEditing => _editingRow is not null;

    /// <summary>A jelenleg szerkesztett lépéssor (null, ha nincs szerkesztés) — a nézet ehhez görget vissza.</summary>
    public TestStepRow? EditingRow => _editingRow;
    public string AddButtonLabel => IsEditing ? "Mentés" : "Hozzáadás";

    public bool IsLocatorNeeded => !NoLocatorActions.Contains(NewAction);
    public bool IsValueNeeded => !NoValueActions.Contains(NewAction);

    // Formátum-súgó az Érték mező alatt (csak az ellenőrző lépéseknél).
    public string? ValueHint => IsStoreTextAction ? null : AT.Core.Assertions.AssertionHints.For(NewAction.ToString());
    public bool HasValueHint => ValueHint is not null;
    public bool IsSwipeDirection => NewAction == MobileStepAction.Swipe;

    private readonly int _defaultTimeoutSeconds;
    private readonly string? _defaultAvdName;
    private readonly string? _defaultApkPath;

    public MobileTestViewModel(
        MobileAutomationDriver driver,
        INotificationService notificationService,
        AT.Infrastructure.ISettingsService settingsService,
        AT.Infrastructure.ITestSuiteFileService fileService,
        AT.Infrastructure.ISavedTestsService savedTestsService,
        IMobileMirrorWindowService mirrorWindowService,
        ITestRunHistoryService historyService,
        ITestReportService reportService,
        IScheduledTaskService scheduledTaskService,
        ISchedulerService schedulerService,
        ITestCategoryService categoryService,
        IAndroidSdkInstallerService androidSdkInstallerService)
    {
        _driver = driver;
        _notificationService = notificationService;
        DraftService.Instance.Register(
            AutomationTarget.Android, "Mobil teszt",
            () => new DraftSnapshot(TestName ?? "", TestDescription ?? "", SelectedCategoryId,
                Steps.Select(r => r.Step).ToList(), Variables.ToModels().ToList(), _currentFilePath),
            RestoreDraft);
        TestStepRow.CheckedChanged += (_, _) => RefreshStepSelectionInfo();
        Steps.CollectionChanged += (_, _) => { RefreshStepSelectionInfo(); RefreshBlockIndents(); };
        ElementCatalog.Changed += (_, _) => { RefreshCatalogElements(); RefreshCatalogReferenceInfo(); };
        RefreshCatalogElements();
        _fileService = fileService;
        _savedTestsService = savedTestsService;
        _settingsService = settingsService;
        _mirrorWindowService = mirrorWindowService;
        _historyService = historyService;
        _reportService = reportService;
        _scheduledTaskService = scheduledTaskService;
        _schedulerService = schedulerService;
        _categoryService = categoryService;
        _androidSdkInstallerService = androidSdkInstallerService;
        _mirrorWindowService.Closed += OnMirrorWindowClosed;

        Steps.CollectionChanged += (_, _) =>
        {
            RunStepsCommand.NotifyCanExecuteChanged();
            OnPropertyChanged(nameof(AvailableGoToLabels));
        };

        _mirrorTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
        _mirrorTimer.Tick += async (_, _) => await RefreshScreenAsync();

        // Az eszközállapot (Csatlakoztatva: ... sáv) automatikus, időzített frissítése —
        // 3 másodperces intervallum: elég gyors ahhoz, hogy csatlakoztatás/kihúzás/
        // engedélyezés után hamar frissüljön a UI, de nem terheli feleslegesen az adb-t
        // (minden tick egy külön "adb devices" + esetleg "adb shell getprop" folyamatindítás).
        _deviceStatusTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        _deviceStatusTimer.Tick += async (_, _) => await RefreshDeviceStatusAsync();

        // Egyszeri lefutású (Stop() hívjuk azonnal a Tick elején) — minden
        // billentyűzet-koppintásnál újraindítjuk (lásd OnDeviceTapGestureDetected),
        // hogy csak akkor süljön el, ha VALÓBAN elcsendesedett a gépelés.
        _typingFlushDebounceTimer = new DispatcherTimer { Interval = TypingFlushDebounceDelay };
        _typingFlushDebounceTimer.Tick += async (_, _) =>
        {
            _typingFlushDebounceTimer.Stop();
            await FlushPendingTypingTargetAsync();
        };

        var defaults = settingsService.Current;
        _defaultTimeoutSeconds = defaults.DefaultTimeoutSeconds;
        _defaultAvdName = defaults.DefaultAvdName;
        _defaultApkPath = defaults.DefaultApkPath;
        NewTimeoutSeconds = _defaultTimeoutSeconds;
        _driver.SdkRootOverride = defaults.AndroidSdkRoot;
        _driver.UnlockPin = defaults.PhoneUnlockPin;

        LoadAvailableCategories();
        RefreshAndroidSdkStatus();
        _ = RefreshDeviceStatusAsync();
        _deviceStatusTimer.Start();

        // Az Élő kijelző ablak a nézet betöltésekor automatikusan megnyílik.
        OpenMirrorWindow();
    }

    // ===================== MAKRÓ VÁLASZTÓ (csak az ehhez a modulhoz készült makrók) =====================

    public ObservableCollection<string> AvailableMacros { get; } = new();

    public bool IsMacroAction => NewAction == MobileStepAction.RunMacro;
    // „Érték mentése változóba” lépés: az Érték mezőt a Capture szerkesztő tölti ki (változó, szöveg/attribútum, sor/cella, minta).
    public bool IsStoreTextAction => NewAction == MobileStepAction.StoreText;
    public bool IsPlainValueField => IsPlainValue && !IsStoreTextAction;

    /// <summary>A „Változó beszúrása” listából választott név — kiválasztáskor {{név}} alakban az Érték mező végére kerül.</summary>
    private string? _insertVariableName;

    public string? InsertVariableName
    {
        get => _insertVariableName;
        set
        {
            if (string.IsNullOrEmpty(value))
            {
                SetProperty(ref _insertVariableName, null);
                return;
            }

            NewValue = (NewValue ?? string.Empty) + "{{" + value + "}}";

            // A lista a beszúrás után visszaáll üresre, hogy ugyanaz a név újra választható legyen.
            _insertVariableName = null;
            OnPropertyChanged(nameof(InsertVariableName));
        }
    }

    private CaptureSpecEditor? _capture;
    public CaptureSpecEditor Capture => _capture ??= CreateCapture();

    private CaptureSpecEditor CreateCapture()
    {
        var editor = new CaptureSpecEditor(new[] { "text", "resource-id", "content-desc", "value", "name" });
        editor.Changed += () =>
        {
            if (IsStoreTextAction)
                NewValue = editor.Spec;
        };
        return editor;
    }

    public bool IsPlainValue => !IsMacroAction && !IsSwipeDirection;
    public bool HasNoMacros => IsMacroAction && AvailableMacros.Count == 0;

    [ObservableProperty]
    private string? selectedMacro;

    /// <summary>A makró paraméterei ("név=érték; név=érték") — a lépés Érték mezőjébe a makró neve után, zárójelben kerülnek.</summary>

    // A lépés-szerkesztő fülei (Lépés / Várakozás és hibakezelés / Folyamat és megjegyzés)
    [ObservableProperty]
    private bool showTabMain = true;

    [ObservableProperty]
    private bool showTabWait;

    [ObservableProperty]
    private bool showTabFlow;

    // Alapból a makró lépései másolatként kerülnek a tesztbe (módosíthatók). Ha be van jelölve,
    // egyetlen "Makró futtatása" lépés lesz, ami futáskor a Makrók oldalon lévő aktuális változatot használja.
    [ObservableProperty]
    private bool insertMacroAsReference;

    private async Task InsertMacroStepsAsync(string macroName, int? replaceIndex)
    {
        var service = MacroService.Current;
        if (service is null)
            return;

        var existing = Steps.Select(r => r.Step).ToList();
        if (replaceIndex is int removeAt && removeAt >= 0 && removeAt < existing.Count)
            existing.RemoveAt(removeAt);

        var copies = await service.CreateStepCopiesAsync(macroName, AutomationTarget.Android, existing);
        if (copies is null)
        {
            _notificationService.Show($"A(z) „{macroName}” makró nem található.", NotificationType.Error);
            return;
        }

        var at = replaceIndex ?? Steps.Count;
        if (replaceIndex is int idx && idx >= 0 && idx < Steps.Count)
            Steps.RemoveAt(idx);
        else
            at = Steps.Count;

        foreach (var copy in copies)
            Steps.Insert(at++, new TestStepRow { Step = copy });

        _notificationService.Show($"A(z) „{macroName}” makró {copies.Count} lépése beillesztve — most már módosíthatók.", NotificationType.Success);
    }

    [RelayCommand]
    private async Task ExpandMacroStepAsync(TestStepRow? row)
    {
        if (row is null || row.Step.Action != MacroService.ActionName)
            return;

        await InsertMacroStepsAsync(row.Step.Value ?? string.Empty, Steps.IndexOf(row));
    }

    partial void OnSelectedMacroChanged(string? value)
    {
        if (!string.IsNullOrEmpty(value))
            NewValue = value;
    }

    private async Task RefreshMacrosAsync()
    {
        var service = MacroService.Current;
        if (service is null)
            return;

        try
        {
            var (macros, _) = await service.LoadAllAsync();
            AvailableMacros.Clear();
            foreach (var macro in macros.Where(x => x.Target == AutomationTarget.Android))
                AvailableMacros.Add(macro.Name);

            SelectedMacro = AvailableMacros.FirstOrDefault(n => string.Equals(n, NewValue, StringComparison.CurrentCultureIgnoreCase));
        }
        catch (Exception)
        {
            AvailableMacros.Clear();
        }

        OnPropertyChanged(nameof(HasNoMacros));
    }

    partial void OnNewActionChanged(MobileStepAction value)
    {
        OnPropertyChanged(nameof(IsMacroAction));
        OnPropertyChanged(nameof(IsPlainValue));
        OnPropertyChanged(nameof(IsStoreTextAction));
        OnPropertyChanged(nameof(IsPlainValueField));
        if (IsStoreTextAction)
        {
            Capture.Load(NewValue);
            NewValue = Capture.Spec;
        }
        OnPropertyChanged(nameof(HasNoMacros));
        if (IsMacroAction)
            _ = RefreshMacrosAsync();
        OnPropertyChanged(nameof(IsLocatorNeeded));
        OnPropertyChanged(nameof(IsValueNeeded));
        OnPropertyChanged(nameof(ValueHint));
        OnPropertyChanged(nameof(HasValueHint));
        OnPropertyChanged(nameof(IsSwipeDirection));

        if (string.IsNullOrWhiteSpace(NewValue))
        {
            // StartEmulator-ági automatikus AVD-név-kitöltés kikommentelve —
            // lásd a fenti megjegyzést: emulátor helyett valós eszközzel dolgozunk.
            //if (value == MobileStepAction.StartEmulator && !string.IsNullOrWhiteSpace(_defaultAvdName))
            //    NewValue = _defaultAvdName;
            if (value == MobileStepAction.LaunchApp && !string.IsNullOrWhiteSpace(_defaultApkPath))
                NewValue = _defaultApkPath;
        }
    }

    // ===================== ÉLŐ KIJELZŐ ABLAK =====================

    /// <summary>
    /// Megnyitja (vagy előtérbe hozza) az Élő kijelző önálló ablakát. A ViewModel nem
    /// hoz létre WPF Window-t közvetlenül — ezt az IMobileMirrorWindowService végzi,
    /// aminek a DataContext-jeként saját magát (this) adja át.
    /// </summary>
    [RelayCommand]
    private void OpenMirrorWindow()
    {
        _mirrorWindowService.ShowOrActivate(this);
        IsMirrorWindowOpen = true;
    }

    /// <summary>
    /// A NavigationService hívja meg, mielőtt ezt a ViewModel-t lecseréli egy másikra
    /// (pl. a felhasználó egy másik oldalra navigál). A MobileTestViewModel Singleton,
    /// tehát ugyanaz a példány marad meg — itt csak azt kell leállítani, ami zavaró
    /// lenne, amíg a felhasználó másik oldalon van: a háttérben futó mirror- és
    /// eszközállapot-timert, és el kell rejteni a mirror-ablakot, hogy ne látszódjon
    /// feleslegesen.
    /// FONTOS: nem iratkozunk le a Closed eseményről itt — mivel ez a ViewModel
    /// Singleton, a konstruktorban történő feliratkozás egyszeri és végleges kell
    /// legyen; egy itteni leiratkozás visszavonhatatlanul megszüntetné a Closed
    /// figyelését minden jövőbeli visszanavigálás után.
    /// </summary>
    public void OnNavigatedFrom()
    {
        _mirrorTimer.Stop();
        _deviceStatusTimer.Stop();
        _mirrorWindowService.Hide();
    }

    private void OnMirrorWindowClosed(object? sender, EventArgs e) => IsMirrorWindowOpen = false;

    // ===================== ÉLŐ KIJELZŐ-TÜKRÖZÉS =====================
    // A régi DeviceDisplayManager egy sosem írt fájlt (device_screen.png) figyelt —
    // itt ténylegesen az Appium driver ad vissza egy valódi PNG-t minden ütemben.
    // Session nélkül (LaunchApp előtt) az adb-alapú TryGetScreenshotViaAdbAsync veszi
    // át a szerepet, amíg csak csatlakoztatott eszköz van, aktív Appium-session nincs.

    [RelayCommand]
    private async Task ToggleMirroring()
    {
        if (IsMirroring)
        {
            _mirrorTimer.Stop();
            IsMirroring = false;
            return;
        }

        if (!_driver.IsRunning)
            await RefreshDeviceStatusAsync();

        if (!_driver.IsRunning && !IsDeviceConnected)
        {
            _notificationService.Show("Nincs csatlakoztatott eszköz és nincs aktív session sem.", NotificationType.Warning);
            return;
        }

        _mirrorTimer.Start();
        IsMirroring = true;
    }

    // Igaz, amíg egy képkocka lekérése tart — az időzítő ilyenkor kihagyja az újabb ütemet,
    // így a lekérések nem torlódnak és nem érkeznek rossz sorrendben; a tükrözés a telefon
    // és az USB valós sebességén megy, nem egy fix 800 ms-os ütemen.
    private bool _isRefreshingScreen;

    private async Task RefreshScreenAsync()
    {
        if (_isRefreshingScreen)
            return;

        _isRefreshingScreen = true;
        try
        {
            // 1. Gyors út: nyers képkocka ADB-vel (PNG-tömörítés nélkül), akkor is, ha van
            //    Appium-session — így a tükrözés nem terheli az Appium-szervert.
            if (IsDeviceConnected || _driver.IsRunning)
            {
                var frame = await _driver.TryGetMirrorFrameViaAdbAsync();
                if (frame is not null)
                {
                    ScreenImage = ToBitmapSource(frame);
                    return;
                }
            }

            // 2. Tartalék: PNG (Appium vagy ADB), ha a nyers képkocka nem érhető el.
            byte[]? bytes;

            if (_driver.IsRunning)
            {
                bytes = await _driver.TryGetScreenshotAsync();
            }
            else if (IsDeviceConnected)
            {
                bytes = await _driver.TryGetScreenshotViaAdbAsync();
            }
            else
            {
                _mirrorTimer.Stop();
                IsMirroring = false;
                return;
            }

            if (bytes is null)
                return; // átmeneti hiba - egy frame-et kihagyunk, nem szakítjuk meg a tükrözést

            ScreenImage = ToBitmapImage(bytes);
        }
        finally
        {
            _isRefreshingScreen = false;
        }
    }

    private static BitmapSource ToBitmapSource(MirrorFrame frame)
    {
        var bitmap = BitmapSource.Create(
            frame.Width, frame.Height, 96, 96,
            System.Windows.Media.PixelFormats.Bgr32, null,
            frame.Bgra, frame.Width * 4);
        bitmap.Freeze();
        return bitmap;
    }

    private static BitmapImage ToBitmapImage(byte[] bytes)
    {
        var image = new BitmapImage();
        using var stream = new MemoryStream(bytes);
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.StreamSource = stream;
        image.EndInit();
        image.Freeze();
        return image;
    }

    // ===================== LÉPÉSLISTA =====================

    [RelayCommand]
    private void AddStep()
    {
        if (IsMacroAction && !AvailableMacros.Contains(NewValue ?? ""))
        {
            _notificationService.Show("Válassz egy makrót a listából (a Makrók oldalon hozhatsz létre ehhez a modulhoz).", NotificationType.Warning);
            return;
        }

        if (IsMacroAction && !InsertMacroAsReference && _editingRow is null)
        {
            var macroName = NewValue ?? "";
            _ = InsertMacroStepsAsync(macroName, null);
            CancelEdit();
            return;
        }

        if (IsLocatorNeeded && string.IsNullOrWhiteSpace(NewLocator))
        {
            _notificationService.Show("A lokátor mező kötelező ehhez a lépéstípushoz.", NotificationType.Warning);
            return;
        }

        // StartEmulator kikommentelve az ellenőrzésből — csak LaunchApp esetén
        // kötelező az Érték mező (az .apk elérési útja). Ha később visszaveszed
        // a StartEmulator-t használatba, a feltételt is vissza kell bővíteni:
        // (NewAction == MobileStepAction.StartEmulator || NewAction == MobileStepAction.LaunchApp)
        if (NewAction == MobileStepAction.LaunchApp && string.IsNullOrWhiteSpace(NewValue))
        {
            _notificationService.Show("Add meg az .apk elérési útját az érték mezőben.", NotificationType.Warning);
            return;
        }

        if (IsStoreTextAction)
        {
            if (string.IsNullOrWhiteSpace(Capture.VariableName) || Capture.HasProblem)
            {
                _notificationService.Show(Capture.Problem ?? "Add meg a változó nevét, amibe a kiolvasott érték kerül.", NotificationType.Warning);
                return;
            }

            NewValue = Capture.Spec;
            Variables.EnsureCaptured(Capture.VariableName);
        }

        var step = new TestStep
        {
            Id = _editingRow?.Step.Id ?? Guid.NewGuid().ToString("N"),
            Name = BuildStepName(NewAction, NewLocator ?? string.Empty, NewValue ?? string.Empty),
            Target = AutomationTarget.Android,
            Action = NewAction.ToString(),
            Locator = NewLocator,
            LocatorType = NewLocatorType,
            Value = NewValue,
            TimeoutSeconds = NewTimeoutSeconds,
            ElementIndex = string.IsNullOrWhiteSpace(NewElementIndex) ? null
                : (int.TryParse(NewElementIndex, out var parsedIndex) ? parsedIndex : null),
            RetryCount = Math.Max(0, NewRetryCount),
            DelayAfterSeconds = Math.Max(0, NewDelayAfterSeconds),
            WaitStrategy = NewWaitStrategy,
            FallbackLocator = string.IsNullOrWhiteSpace(NewFallbackLocator) ? null : NewFallbackLocator,
            FallbackLocatorType = NewFallbackLocatorType,
            ContinueOnError = NewContinueOnError,
            ExpectFailure = NewExpectFailure,
            AlwaysRun = NewAlwaysRun,
            MaxDurationSeconds = double.TryParse((NewMaxDuration ?? "").Replace(',', '.'),
                System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var parsedMaxDuration) && parsedMaxDuration > 0
                ? parsedMaxDuration : 0,
            Skip = NewSkip,
            Label = string.IsNullOrWhiteSpace(NewLabel)
                ? AT.Infrastructure.StepFlowResolver.GenerateNextLabel(Steps.Select(r => r.Step).ToList())
                : NewLabel,
            OnSuccessGoToLabel = string.IsNullOrWhiteSpace(NewOnSuccessGoToLabel) ? null : NewOnSuccessGoToLabel,
            OnFailureGoToLabel = string.IsNullOrWhiteSpace(NewOnFailureGoToLabel) ? null : NewOnFailureGoToLabel,
            Note = string.IsNullOrWhiteSpace(NewNote) ? null : NewNote.Trim()
        };

        if (_editingRow is not null)
        {
            _editingRow.Step = step;
            RefreshBlockIndents();
            _editingRow.Status = TestStatus.NotRun;
            _editingRow.Message = null;
            _editingRow.Duration = null;
            _notificationService.Show("Lépés frissítve.", NotificationType.Success);
        }
        else
        {
            AddStepRow(new TestStepRow { Step = step });
        }

        CancelEdit();
    }

    [RelayCommand]
    private void EditStep(TestStepRow row)
    {
        _editingRow = row;

        NewAction = Enum.Parse<MobileStepAction>(row.Step.Action);
        NewLocatorType = row.Step.LocatorType;
        NewLocator = row.Step.Locator ?? string.Empty;
        NewValue = row.Step.Value ?? string.Empty;
        if (IsStoreTextAction)
            Capture.Load(NewValue);
        NewTimeoutSeconds = row.Step.TimeoutSeconds;
        NewElementIndex = row.Step.ElementIndex?.ToString() ?? "";
        NewRetryCount = row.Step.RetryCount;
        NewDelayAfterSeconds = row.Step.DelayAfterSeconds;
        NewWaitStrategy = row.Step.WaitStrategy;
        NewFallbackLocator = row.Step.FallbackLocator ?? string.Empty;
        NewFallbackLocatorType = row.Step.FallbackLocatorType;
        NewContinueOnError = row.Step.ContinueOnError;
        NewExpectFailure = row.Step.ExpectFailure;
        NewAlwaysRun = row.Step.AlwaysRun;
        NewMaxDuration = row.Step.MaxDurationSeconds > 0
            ? row.Step.MaxDurationSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture) : "";
        NewSkip = row.Step.Skip;
        NewLabel = row.Step.Label;
        NewOnSuccessGoToLabel = row.Step.OnSuccessGoToLabel;
        NewOnFailureGoToLabel = row.Step.OnFailureGoToLabel;
        NewNote = row.Step.Note ?? string.Empty;

        OnPropertyChanged(nameof(IsEditing));
        OnPropertyChanged(nameof(AddButtonLabel));
    }

    [RelayCommand]
    private void CancelEdit()
    {
        _editingRow = null;
        ShowTabMain = true;

        // StartEmulator helyett LaunchApp az alapértelmezett visszaállási érték is,
        // hogy szerkesztés/megszakítás után is a valós-eszközös munkafolyamathoz
        // illeszkedő művelet legyen kiválasztva.
        NewAction = MobileStepAction.LaunchApp;
        NewLocator = string.Empty;
        NewValue = string.Empty;
        NewTimeoutSeconds = _defaultTimeoutSeconds;
        NewElementIndex = "";
        NewRetryCount = 0;
        NewDelayAfterSeconds = 0;
        NewWaitStrategy = WaitStrategy.Clickable;
        NewFallbackLocator = "";
        NewFallbackLocatorType = LocatorType.Id;
        NewContinueOnError = false;
        NewExpectFailure = false;
        NewAlwaysRun = false;
        NewMaxDuration = "";
        NewSkip = false;
        NewLabel = "";
        NewOnSuccessGoToLabel = null;
        NewOnFailureGoToLabel = null;
        NewNote = string.Empty;

        OnPropertyChanged(nameof(IsEditing));
        OnPropertyChanged(nameof(AddButtonLabel));
    }

    /// <summary>
    /// "Új teszt" — teljesen letisztázza a nézetet: kiüríti a lépéslistát, a teszt
    /// nevét, és megszakít egy esetleg folyamatban lévő szerkesztést, hogy a felhasználó
    /// nulláról kezdhessen egy új lépéssorozatot. Ha már van felvett lépés, előbb
    /// megerősítést kér, hogy véletlenül ne veszítsen el munkát.
    /// </summary>
    [RelayCommand]
    private void NewTest()
    {
        if (Steps.Count > 0)
        {
            var confirmed = AT.App.Views.ConfirmDialog.Show(
                Application.Current.MainWindow,
                "Új teszt",
                "Biztosan törlöd a jelenlegi lépéssort? A nem mentett lépések elvesznek.",
                confirmButtonText: "Törlés",
                isDestructive: true);

            if (!confirmed)
                return;
        }

        CancelEdit();
        Steps.Clear();
        TestName = "";
        TestDescription = "";
        Variables.Clear();
        _currentFilePath = null;
        LoadAvailableCategories();
        DraftService.Instance.MarkClean(AutomationTarget.Android);
        _notificationService.Show("Új, üres lépéssor létrehozva.", NotificationType.Info);
    }

    [RelayCommand]
    private async Task ScheduleTaskAsync()
    {
        if (Steps.Count == 0)
        {
            _notificationService.Show("Nincs felvett lépés — előbb vegyél fel legalább egy lépést.", NotificationType.Warning);
            return;
        }

        if (string.IsNullOrWhiteSpace(SelectedCategoryId))
        {
            _notificationService.Show("Válassz kategóriát az ütemezés létrehozása előtt.", NotificationType.Warning);
            return;
        }

        var task = AT.App.Views.ScheduleTaskDialog.Show(
            Application.Current.MainWindow,
            TestName,
            SelectedCategoryId,
            AutomationTarget.Android,
            Steps.Select(r => r.Step).ToList());

        if (task is null)
            return;

        await _scheduledTaskService.AddAsync(task);
        _schedulerService.RecalculateNextRun(task);
        await _scheduledTaskService.UpdateAsync(task);

        _notificationService.Show("Ütemezés létrehozva.", NotificationType.Success);
    }

    // ===================== AUTOMATIKUS MENTÉS: HELYREÁLLÍTÁS =====================

    private void RestoreDraft(AT.Infrastructure.TestSuiteFile file, string? originalFilePath)
    {
        CancelEdit();
        Steps.Clear();
        foreach (var dto in file.Steps)
            Steps.Add(new TestStepRow { Step = AT.Infrastructure.TestSuiteMapper.ToTestStep(dto, AutomationTarget.Android) });

        TestName = file.Name ?? "";
        TestDescription = file.Description ?? "";
        Variables.Load(file.Variables.Select(AT.Infrastructure.TestSuiteMapper.ToVariable));
        _currentFilePath = originalFilePath;

        LoadAvailableCategories();
        if (!string.IsNullOrWhiteSpace(file.CategoryId) && AvailableCategories.Any(c => c.Id == file.CategoryId))
            SelectedCategoryId = file.CategoryId;

        _notificationService.Show($"{file.Steps.Count} lépés helyreállítva a piszkozatból.", NotificationType.Success);
    }

    // ===================== LÉPÉSLISTA: KERESÉS, SZŰRÉS, TÖBBES KIJELÖLÉS =====================

    [ObservableProperty]
    private string stepSearchText = string.Empty;

    [ObservableProperty]
    private bool showOnlyFailedSteps;

    private System.ComponentModel.ICollectionView StepsView => System.Windows.Data.CollectionViewSource.GetDefaultView(Steps);

    public bool IsStepFilterActive => !string.IsNullOrWhiteSpace(StepSearchText) || ShowOnlyFailedSteps;
    public int CheckedStepCount => Steps.Count(r => r.IsChecked);
    public bool HasCheckedSteps => CheckedStepCount > 0;
    public string CheckedStepsText => $"{CheckedStepCount} lépés kijelölve";
    public string StepFilterSummary => $"{StepsView.Cast<object>().Count()} / {Steps.Count} lépés látszik";

    partial void OnStepSearchTextChanged(string value) => ApplyStepFilter();
    partial void OnShowOnlyFailedStepsChanged(bool value) => ApplyStepFilter();

    private bool StepMatchesFilter(object item)
    {
        if (item is not TestStepRow row)
            return true;

        if (ShowOnlyFailedSteps && row.Status != TestStatus.Failed)
            return false;

        var text = StepSearchText?.Trim();
        if (string.IsNullOrEmpty(text))
            return true;

        var step = row.Step;
        foreach (var part in new[] { step.Name, step.Locator, step.Value, step.Label, step.Note, step.Action, step.TargetLocator, row.Message })
        {
            if (!string.IsNullOrEmpty(part) && part.Contains(text, StringComparison.CurrentCultureIgnoreCase))
                return true;
        }

        return false;
    }

    private void ApplyStepFilter()
    {
        StepsView.Filter = IsStepFilterActive ? StepMatchesFilter : null;
        StepsView.Refresh();
        RefreshStepSelectionInfo();
    }

    /// <summary>A futás végén hívjuk: a "csak hibás" szűrő az új státuszokhoz igazodik.</summary>
    private void RefreshStepFilterAfterRun()
    {
        OnPropertyChanged(nameof(HasFailedStep));

        if (ShowOnlyFailedSteps)
            ApplyStepFilter();
    }

    private void RefreshStepSelectionInfo()
    {
        OnPropertyChanged(nameof(HasFailedStep));
        OnPropertyChanged(nameof(IsStepFilterActive));
        OnPropertyChanged(nameof(CheckedStepCount));
        OnPropertyChanged(nameof(HasCheckedSteps));
        OnPropertyChanged(nameof(CheckedStepsText));
        OnPropertyChanged(nameof(StepFilterSummary));
    }

    [RelayCommand]
    private void ClearStepFilter()
    {
        StepSearchText = string.Empty;
        ShowOnlyFailedSteps = false;
    }

    /// <summary>A jelenleg látható (szűrt) sorokat jelöli ki; ha már mind ki van jelölve, megszünteti.</summary>
    [RelayCommand]
    private void ToggleCheckAllVisibleSteps()
    {
        var visible = StepsView.Cast<TestStepRow>().ToList();
        var allChecked = visible.Count > 0 && visible.All(r => r.IsChecked);
        foreach (var row in visible)
            row.IsChecked = !allChecked;
    }

    [RelayCommand]
    private void ClearCheckedSteps()
    {
        foreach (var row in Steps)
            row.IsChecked = false;
    }

    private List<TestStepRow> CheckedRows() => Steps.Where(r => r.IsChecked).ToList();

    [RelayCommand]
    private void DeleteCheckedSteps()
    {
        var rows = CheckedRows();
        if (rows.Count == 0)
            return;

        var confirmed = ConfirmDialog.Show(
            Application.Current.MainWindow,
            "Kijelölt lépések törlése",
            $"Biztosan törlöd a kijelölt {rows.Count} lépést?",
            confirmButtonText: "Törlés",
            isDestructive: true);

        if (!confirmed)
            return;

        foreach (var row in rows)
        {
            if (_editingRow == row)
                CancelEdit();

            Steps.Remove(row);
        }

        RefreshStepSelectionInfo();
        _notificationService.Show($"{rows.Count} lépés törölve.", NotificationType.Success);
    }

    /// <summary>Ha a kijelöltek között van aktív lépés, mindet kihagyja; ha mind ki van hagyva, visszakapcsolja őket.</summary>
    [RelayCommand]
    private void ToggleSkipCheckedSteps()
    {
        var rows = CheckedRows();
        if (rows.Count == 0)
            return;

        var skip = rows.Any(r => !r.Step.Skip);
        foreach (var row in rows)
        {
            // Új Step-példány (ugyanazzal az azonosítóval), hogy a lista címkéi frissüljenek.
            var copy = row.Step.CloneWithId(row.Step.Id);
            copy.Skip = skip;
            row.Step = copy;
            row.Status = TestStatus.NotRun;
            row.Message = null;
        }

        _notificationService.Show(skip ? $"{rows.Count} lépés kihagyva." : $"{rows.Count} lépés újra aktív.", NotificationType.Success);
    }

    [RelayCommand]
    private void MoveCheckedStepsUp()
    {
        // Fentről lefelé haladva minden kijelölt lépés eggyel feljebb lép, a blokk egybe marad.
        for (var i = 1; i < Steps.Count; i++)
        {
            if (Steps[i].IsChecked && !Steps[i - 1].IsChecked)
                Steps.Move(i, i - 1);
        }
    }

    [RelayCommand]
    private void MoveCheckedStepsDown()
    {
        for (var i = Steps.Count - 2; i >= 0; i--)
        {
            if (Steps[i].IsChecked && !Steps[i + 1].IsChecked)
                Steps.Move(i, i + 1);
        }
    }

    // ===================== FUTTATÁS EDDIG + TÖRÉSPONT =====================

    [ObservableProperty]
    private bool isBreakpointPaused;

    // A futás aktuális sablonja (változóértékek) — töréspontnál innen készül a "Változók" panel.
    private TemplateRun? _runTemplate;

    /// <summary>Töréspontnál megállt futás: a változók eddigi értékei (a titkosak "***"-gal).</summary>
    public System.Collections.ObjectModel.ObservableCollection<VariableSnapshot> BreakpointVariables { get; } = new();

    [ObservableProperty]
    private bool hasBreakpointVariables;

    private void RefreshBreakpointVariables()
    {
        BreakpointVariables.Clear();
        if (_runTemplate is not null)
        {
            foreach (var item in _runTemplate.Snapshot())
                BreakpointVariables.Add(item);
        }

        HasBreakpointVariables = BreakpointVariables.Count > 0;
    }

    [ObservableProperty]
    private string breakpointStepName = string.Empty;

    // "Egy lépés": a következő lépés előtt újra megáll
    private bool _stepOnce;

    [RelayCommand(CanExecute = nameof(CanRun))]
    private Task RunToStepAsync(TestStepRow? row)
    {
        var endIndex = row is null ? -1 : Steps.IndexOf(row);
        if (endIndex < 0)
            return Task.CompletedTask;

        return RunStepsCoreAsync(startIndex: 0, endIndex: endIndex);
    }

    [RelayCommand]
    private void ToggleBreakpoint(TestStepRow? row)
    {
        if (row is not null)
            row.HasBreakpoint = !row.HasBreakpoint;
    }

    [RelayCommand]
    private void ClearBreakpoints()
    {
        foreach (var row in Steps)
            row.HasBreakpoint = false;
    }

    private async Task PauseAtBreakpointAsync(TestStepRow row)
    {
        if (_progress is null)
            return;

        _stepOnce = false;
        BreakpointStepName = row.Step.Name;
        RefreshBreakpointVariables();
        IsBreakpointPaused = true;
        SelectedStep = row;
        _progress.PauseAtBreakpoint(row.Step.Name);

        await _progress.WaitIfPausedAsync();

        IsBreakpointPaused = false;
        if (_progress.StopRequested)
        {
            _abortRequested = true;
            _notificationService.Show("A futtatás leállítva.", NotificationType.Warning);
        }
    }

    [RelayCommand]
    private void ContinueFromBreakpoint()
    {
        _stepOnce = false;
        _progress?.Resume();
    }

    [RelayCommand]
    private void StepOnce()
    {
        _stepOnce = true;
        _progress?.Resume();
    }

    [RelayCommand]
    private void StopFromBreakpoint() => _progress?.RequestStop();

    [RelayCommand]
    private void RemoveStep(TestStepRow row)
    {
        if (_editingRow == row)
            CancelEdit();

        Steps.Remove(row);
    }

    [RelayCommand]
    private void MoveStepUp(TestStepRow row)
    {
        var index = Steps.IndexOf(row);
        if (index > 0)
            Steps.Move(index, index - 1);
    }

    [RelayCommand]
    private void MoveStepDown(TestStepRow row)
    {
        var index = Steps.IndexOf(row);
        if (index >= 0 && index < Steps.Count - 1)
            Steps.Move(index, index + 1);
    }

    /// <summary>
    /// Egy lépés áthelyezése tetszőleges pozícióra — a drag&amp;drop átrendezéshez
    /// (lásd MobileTestView.xaml.cs). A ↑/↓ gombokkal ellentétben ez nem csak
    /// szomszédos cserét végez, hanem a lista bármely pontjára mozgathat egy lépést.
    /// </summary>
    public void MoveStepTo(TestStepRow row, int targetIndex)
    {
        var currentIndex = Steps.IndexOf(row);
        if (currentIndex < 0)
            return;

        targetIndex = Math.Clamp(targetIndex, 0, Steps.Count - 1);
        if (currentIndex == targetIndex)
            return;

        Steps.Move(currentIndex, targetIndex);
    }

    [RelayCommand]
    private void DuplicateStep(TestStepRow row)
    {
        var original = row.Step;
        var copy = new TestStep
        {
            Id = Guid.NewGuid().ToString("N"),
            Name = original.Name,
            Target = original.Target,
            Action = original.Action,
            Locator = original.Locator,
            LocatorType = original.LocatorType,
            Value = original.Value,
            TargetLocator = original.TargetLocator,
            TargetLocatorType = original.TargetLocatorType,
            TimeoutSeconds = original.TimeoutSeconds,
            WaitStrategy = original.WaitStrategy,
            ElementIndex = original.ElementIndex,
            RetryCount = original.RetryCount,
            DelayAfterSeconds = original.DelayAfterSeconds,
            FallbackLocator = original.FallbackLocator,
            FallbackLocatorType = original.FallbackLocatorType,
            Note = original.Note,
            ContinueOnError = original.ContinueOnError,
            ExpectFailure = original.ExpectFailure,
            AlwaysRun = original.AlwaysRun,
            MaxDurationSeconds = original.MaxDurationSeconds,
            Skip = original.Skip
        };

        var index = Steps.IndexOf(row);
        Steps.Insert(index + 1, new TestStepRow { Step = copy });
        _notificationService.Show("Lépés duplikálva.", NotificationType.Success);
    }

    [RelayCommand(CanExecute = nameof(CanRun))]
    private Task RunStepsAsync() => RunStepsCoreAsync(startIndex: 0);

    /// <summary>
    /// "Futtatás innentől" — a kijelölt lépéstől kezdve fut le a sor vége felé, a
    /// megelőző lépéseket kihagyva. Hasznos hibakereséskor, ha nem szeretnéd az egész
    /// sort újra lefuttatni egyetlen lépés ellenőrzéséhez. A driver session-jét (StartAsync)
    /// ilyenkor is elindítjuk, mert enélkül a köztes lépések előfeltételei hiányoznának.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanRun))]
    private Task RunFromStepAsync(TestStepRow? row)
    {
        var startIndex = row is null ? 0 : Steps.IndexOf(row);
        if (startIndex < 0)
            startIndex = 0;

        return RunStepsCoreAsync(startIndex);
    }

    // "Futtatás a hibás lépéstől" — az első hibás lépéstől fut tovább (a megelőző, sikeres
    // lépéseket kihagyja). Tipikus használat: egy hibás lépés szerkesztése után innen folytatni.
    public bool HasFailedStep => Steps.Any(s => s.Status == TestStatus.Failed);

    [RelayCommand(CanExecute = nameof(CanRun))]
    private Task RunFromFailedStepAsync()
    {
        var failed = Steps.FirstOrDefault(s => s.Status == TestStatus.Failed);
        if (failed is null)
        {
            _notificationService.Show("Nincs hibás lépés.", NotificationType.Info);
            return Task.CompletedTask;
        }

        return RunFromStepAsync(failed);
    }



    // Igaz, ha az ütemező (a felhasználó jóváhagyásával) megszakítást kért a kézi futtatásra —
    // a futtatás a jelenleg végrehajtott lépés után leáll, hogy az ütemezett feladat indulhasson.
    private bool _abortRequested;

    /// <summary>A teszt változói ({{név}} helyőrzők) — a Változók panel ehhez kötődik.</summary>
    public TestVariablesViewModel Variables { get; } = new();

    /// <summary>Az utoljára mentett/betöltött teszt-fájl útvonala — a számláló futás utáni
    /// állását ebbe a fájlba írjuk vissza.</summary>
    private string? _currentFilePath;

    private void RequestAbortFromScheduler()
    {
        _abortRequested = true;
        _notificationService.Show("A kézi futtatás megszakítása az ütemezett feladat miatt — a jelenlegi lépés után leáll.", NotificationType.Warning);
    }

    private async Task RunStepsCoreAsync(int startIndex, int? endIndex = null)
    {
        if (string.IsNullOrWhiteSpace(SelectedCategoryId))
        {
            _notificationService.Show("Válassz kategóriát a teszt futtatása előtt.", NotificationType.Warning);
            return;
        }

        // Proaktív SDK-ellenőrzés a futtatás elindítása ELŐTT — enélkül a felhasználó
        // csak akkor szembesülne a hiányzó Android SDK-val, amikor egy StartEmulator/
        // LaunchApp lépés menet közben elhasal, ami sokkal kevésbé egyértelmű, mint egy
        // azonnali, konkrét figyelmeztetés még azelőtt, hogy bármi elindulna.
        var missingSdkReason = AT.Automation.Mobile.AndroidSdkLocator.TryDescribeMissingSdk(_settingsService.Current.AndroidSdkRoot);
        if (missingSdkReason is not null)
        {
            _notificationService.Show(missingSdkReason, NotificationType.Error);
            return;
        }

        // Frissen olvassuk a Beállításokból, hogy egy utólag módosított PIN is érvényesüljön.
        _driver.UnlockPin = _settingsService.Current.PhoneUnlockPin;

        // Változók: a futtatás ELŐTT ellenőrizzük, hogy minden {{helyőrző}} ismert-e — különben
        // a mezőbe a nyers "{{név}}" szöveg kerülne.
        var variableModels = Variables.ToModels();
        var unknownVariables = TemplateRun.FindUnknownVariables(Steps.Select(r => r.Step), variableModels);
        if (unknownVariables.Count > 0)
        {
            _notificationService.Show(
                "Ismeretlen változó a lépésekben: " + string.Join(", ", unknownVariables.Select(n => "{{" + n + "}}"))
                + ". Add hozzá a Változók panelen, vagy javítsd a nevet.",
                NotificationType.Warning);
            return;
        }

        var template = new TemplateRun(variableModels);
        _runTemplate = template;

        // A teszt megnyitott állapotában kiolvasott értékek: a teljes futás tiszta lappal indul, a részleges futás (Innentől) ezekből.
        if (startIndex > 0)
            Variables.SeedSession(template);
        else
            Variables.ClearSession();

        var usedBeforeCapture = TemplateRun.FindUsedBeforeCapture(Steps.Select(r => r.Step).ToList(), startIndex, template.RuntimeValues.Keys);
        if (usedBeforeCapture.Count > 0)
        {
            _notificationService.Show(
                "Figyelem: a(z) " + string.Join(", ", usedBeforeCapture.Select(n => "{{" + n + "}}"))
                + " változót egy lépés még azelőtt használja, hogy az „Érték mentése változóba” lépés kiolvasta volna. Ellenőrizd a lépések sorrendjét.",
                NotificationType.Warning);
        }

        // Videófelvétel (ha a Beállításokban be van kapcsolva) — a futás végén áll le.
        var videoRecorder = new AT.Infrastructure.VideoRecorder();
        var videoStartError = videoRecorder.TryStart(_settingsService.Current, TestName);
        if (videoStartError is not null)
            _notificationService.Show(videoStartError, NotificationType.Warning);

        IsRunning = true;

        _abortRequested = false;
        _schedulerService.SetModuleBusy(AutomationTarget.Android, true, RequestAbortFromScheduler);
        _progress = AT.App.Services.RunProgressService.Instance.Begin(TestName, AutomationTarget.Android, Steps.Count, scheduled: false);
        _ = SetRunEstimateAsync(_progress);

        RunStepsCommand.NotifyCanExecuteChanged();

        var startedAt = DateTime.Now;
        _currentRunScreenshotFolder = ResolveRunScreenshotFolder(startedAt);

        try
        {
            await _driver.StartAsync();

            var stepList = Steps.Select(r => r.Step).ToList();
            var currentIndex = startIndex;
            var blockState = new AT.Infrastructure.BlockFlow.State();
            var cleanupMode = false;   // hiba után: csak a takarító (AlwaysRun) lépések futnak
            var executionCount = 0;
            var hitExecutionLimit = false;

            while (currentIndex is >= 0 && currentIndex < Steps.Count)
            {
                // Kis futásablak: szünet (vár) és leállítás kérése
                if (_progress is not null)
                {
                    await _progress.WaitIfPausedAsync();
                    if (_progress.StopRequested)
                    {
                        _abortRequested = true;
                        _notificationService.Show("A futtatás leállítva.", NotificationType.Warning);
                    }
                }

                if (_abortRequested)
                    break;

                executionCount++;
                if (executionCount > AT.Infrastructure.StepFlowResolver.MaxStepExecutions)
                {
                    hitExecutionLimit = true;
                    break;
                }

                // "Futtatás eddig": a cél-lépés után leáll
                if (endIndex is int lastIndex && currentIndex > lastIndex)
                    break;

                var row = Steps[currentIndex];

                // Töréspont vagy "Egy lépés": a lépés végrehajtása előtt megáll
                if ((row.HasBreakpoint || _stepOnce) && !row.Step.Skip)
                {
                    await PauseAtBreakpointAsync(row);
                    if (_abortRequested)
                        break;
                }

                row.Message = null;
                row.Duration = null;
                row.ScreenshotPath = null;

                // Blokk-lépések (Ha látszik / Ismételd / Amíg látszik / Blokk vége): a futtató maga kezeli.
                if (AT.Infrastructure.BlockFlow.IsBlockAction(row.Step.Action))
                {
                    var blockWatch = Stopwatch.StartNew();
                    var blockDecision = await AT.Infrastructure.BlockFlow.EvaluateAsync(
                        stepList, currentIndex, template.ResolveStep(row.Step), blockState, s => _driver.IsElementVisibleAsync(s));
                    blockWatch.Stop();

                    row.Duration = blockWatch.Elapsed;
                    row.Message = blockDecision.Message;
                    row.Status = blockDecision.Failed ? TestStatus.Failed : TestStatus.Passed;

                    if (blockDecision.Failed)
                    {
                        _notificationService.Show($"{row.Step.Name} — {blockDecision.Message}", NotificationType.Error);
                        var blockFailNext = AT.Infrastructure.StepFlowResolver.ResolveNextIndex(
                            stepList, currentIndex, false, row.Step.ContinueOnError, out var blockFailStop);
                        if (blockFailStop)
                        {
                            var blockCleanup = AT.Infrastructure.CleanupFlow.NextCleanupIndex(stepList, currentIndex);
                            if (blockCleanup is null)
                                break;
                            cleanupMode = true;
                            currentIndex = blockCleanup.Value;
                            continue;
                        }
                        currentIndex = blockFailNext ?? Steps.Count;
                        continue;
                    }

                    currentIndex = blockDecision.NextIndex;
                    continue;
                }

                if (row.Step.Skip)
                {
                    row.Status = TestStatus.Skipped;
                    _progress?.StepSkipped();
                    currentIndex++;
                    continue;
                }

                row.Status = TestStatus.Running;
                _progress?.StepStarted(row.Step.Name);
                videoRecorder.MarkStep(currentIndex, row.Step.Name);
                var stopwatch = Stopwatch.StartNew();
                bool wasSuccess;

                // A RetryCount 0 esetén pontosan 1 kísérletet jelent (a régi viselkedéssel
                // megegyezően) — maxAttempts = RetryCount + 1. A ciklus csak akkor dob
                // tovább/jelöl Failed-nek, ha az UTOLSÓ kísérlet is elhasal; a köztes
                // sikertelen kísérletek csendben, egy figyelmeztető toast-tal jeleznek,
                // és azonnal újrapróbálkoznak (a stopwatch a teljes, összes kísérletet
                // átfogó időt méri, hogy a riportban lásd, mennyi ideig "küzdött" a lépés).
                var maxAttempts = row.Step.ExpectFailure ? 1 : Math.Max(1, row.Step.RetryCount + 1);
                var attempt = 0;
                string? lastErrorMessage = null;

                while (true)
                {
                    attempt++;
                    try
                    {
                        var result = await AT.App.Services.MacroRunner.ExecuteWithResultAsync(row.Step, AutomationTarget.Android, template, s => _driver.ExecuteStepAsync(s));
                        stopwatch.Stop();
                        row.Duration = stopwatch.Elapsed;
                        if (row.Step.ExpectFailure)
                        {
                            // "Várt hiba": a lépésnek hibára kellett volna futnia, de sikerült — ez hiba.
                            row.Status = TestStatus.Failed;
                            row.Message = "Váratlanul sikerült — a lépés hibát várt (Várt hiba jelölés).";
                            _notificationService.Show($"{row.Step.Name} — váratlanul sikerült, hibát vártunk.", NotificationType.Error);
                            await CaptureScreenshotIfNeededAsync(row, isFailure: true);
                            _progress?.StepFinished(false);
                            wasSuccess = false;
                            break;
                        }
                        row.Status = TestStatus.Passed;
                        row.Message = template.DescribeCapture(row.Step) ?? row.Message;   // "dokszam = BT-00123"
                        await CaptureScreenshotIfNeededAsync(row, isFailure: false);
                        _progress?.StepFinished(true);
                        wasSuccess = true;

                        if (!string.IsNullOrEmpty(result))
                            _notificationService.Show($"{row.Step.Name} → {result}", NotificationType.Info);

                        if (attempt > 1)
                            _notificationService.Show($"{row.Step.Name} — sikerült a(z) {attempt}. próbálkozásra.", NotificationType.Info);

                        // "Self-healing" jelzés — az elsődleges lokátor nem volt megtalálható,
                        // de a tartalék igen. Ez akkor is fut, ha attempt == 1 (első próbálkozásra
                        // is a fallback találta meg), mert ez a driver oldali, nem a retry oldali
                        // jelzés — érdemes frissíteni az elsődleges lokátort a lépésben.
                        if (_driver.LastStepUsedFallbackLocator)
                            _notificationService.Show($"{row.Step.Name} — az elsődleges lokátor nem volt megtalálható, a tartalék lokátorral sikerült. Érdemes frissíteni az elsődleges lokátort.", NotificationType.Warning);

                        break;
                    }
                    catch (Exception ex)
                    {
                        lastErrorMessage = template.Mask(ex.Message);

                        if (attempt < maxAttempts)
                        {
                            _notificationService.Show(
                                $"{row.Step.Name} — {attempt}. próbálkozás sikertelen ({template.Mask(ex.Message)}), újrapróbálás ({maxAttempts - attempt} van hátra)…",
                                NotificationType.Warning);
                            await Task.Delay(300);
                            continue;
                        }

                        stopwatch.Stop();
                        row.Duration = stopwatch.Elapsed;
                        if (row.Step.ExpectFailure)
                        {
                            // "Várt hiba": a hiba a lépés elvárt eredménye — sikeresnek számít.
                            row.Status = TestStatus.Passed;
                            row.Message = $"Várt hiba: {lastErrorMessage}";
                            await CaptureScreenshotIfNeededAsync(row, isFailure: false);
                            _progress?.StepFinished(true);
                            wasSuccess = true;
                            break;
                        }
                        row.Status = TestStatus.Failed;
                        row.Message = attempt > 1 ? $"{lastErrorMessage} ({attempt} próbálkozás után)" : lastErrorMessage;

                        // A hiba pontos szövegét (pl. "Nem található Android SDK...") a toast
                        // is megkapja, nem csak a lépés-sor alatti, könnyen elnézhető apró
                        // szöveg — enélkül a felhasználó csak annyit látna, hogy "Lépés
                        // sikertelen", a tényleges, cselekvésre ösztönző okot meg kellene
                        // keresnie a lépéslistában.
                        _notificationService.Show(
                            $"Lépés sikertelen: {row.Step.Name} — {template.Mask(ex.Message)}" + (attempt > 1 ? $" ({attempt} próbálkozás után)" : ""),
                            NotificationType.Error);

                        await CaptureScreenshotIfNeededAsync(row, isFailure: true);
                        _progress?.StepFinished(false);
                        wasSuccess = false;
                        break;
                    }
                }

                // "Várakozás a lépés után" — csak sikeres lépés után.
                if (wasSuccess && row.Step.DelayAfterSeconds > 0)
                    await Task.Delay(TimeSpan.FromSeconds(row.Step.DelayAfterSeconds));

                // Hiba utáni szakasz: hiba után már csak a "Mindig lefut" lépések futnak, egymás után.
                if (cleanupMode)
                {
                    var nextCleanup = AT.Infrastructure.CleanupFlow.NextCleanupIndex(stepList, currentIndex);
                    if (nextCleanup is null)
                        break;
                    currentIndex = nextCleanup.Value;
                    continue;
                }

                var nextIndex = AT.Infrastructure.StepFlowResolver.ResolveNextIndex(
                    stepList, currentIndex, wasSuccess, row.Step.ContinueOnError, out var shouldStop);

                if (shouldStop)
                {
                    // Hibával leállt a teszt: a hátralévő „mindig lefut” lépések még lefutnak.
                    var cleanupStart = AT.Infrastructure.CleanupFlow.NextCleanupIndex(stepList, currentIndex);
                    if (cleanupStart is null)
                        break;
                    cleanupMode = true;
                    currentIndex = cleanupStart.Value;
                    continue;
                }

                currentIndex = nextIndex ?? Steps.Count;
            }

            if (hitExecutionLimit)
            {
                _notificationService.Show(
                    $"A futtatás leállt: több mint {AT.Infrastructure.StepFlowResolver.MaxStepExecutions} lépés futott le — valószínűleg végtelen ciklusba került az ugrások miatt.",
                    NotificationType.Error);
            }

            var hasFailed = Steps.Any(s => s.Status == TestStatus.Failed);
            _notificationService.Show(
                hasFailed ? "A futtatás hibával leállt (vagy folytatódott a beállítás szerint)." : "Minden lépés sikeresen lefutott.",
                hasFailed ? NotificationType.Error : NotificationType.Success);
        }
        catch (Exception ex)
        {
            _notificationService.Show($"Hiba a futtatás közben: {ex.Message}", NotificationType.Error);
        }
        finally
        {
            IsRunning = false;
            
            RunStepsCommand.NotifyCanExecuteChanged();

            _progress?.Finish(Steps.Any(s => s.Status == TestStatus.Failed));
            RefreshStepFilterAfterRun();
            _progress = null;

            _schedulerService.SetModuleBusy(AutomationTarget.Android, false);

            var runFailed = Steps.Any(s => s.Status == TestStatus.Failed);
            var keepVideo = _settingsService.Current.VideoMode == AT.Infrastructure.VideoRecordMode.Always || runFailed;
            videoRecorder.MarkFailedSteps(Steps.Select((s, i) => (s, i)).Where(x => x.s.Status == TestStatus.Failed).Select(x => x.i));
            var videoFile = await videoRecorder.StopAsync(keepVideo);
            _lastVideoPath = videoFile;
            if (videoFile is not null)
                _notificationService.Show($"Videófelvétel mentve: {videoFile}{videoRecorder.ChapterSummary}", NotificationType.Info);
            videoRecorder.Dispose();

            Variables.StoreSession(template);
            await Variables.CommitAsync(template, _currentFilePath, _fileService);

            await SaveRunToHistoryAsync(startedAt, DateTime.Now);
            _ = RefreshEstimateAsync();
        }
    }

    /// <summary>
    /// Létrehozza (ha a Beállítások szerint egyáltalán készül kép) a futtatáshoz tartozó,
    /// a teszt nevét és időbélyeget tartalmazó almappát. Null-t ad vissza, ha a screenshot
    /// mód "Soha" — ilyenkor sem mappa, sem kép nem jön létre.
    /// </summary>
    private string? ResolveRunScreenshotFolder(DateTime startedAt)
    {
        if (_settingsService.Current.ScreenshotCaptureMode == AT.Infrastructure.ScreenshotCaptureMode.Never)
            return null;

        var baseFolder = string.IsNullOrWhiteSpace(_settingsService.Current.ScreenshotFolderPath)
            ? Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory)
            : _settingsService.Current.ScreenshotFolderPath!;

        return ScreenshotFolderResolver.CreateRunFolder(baseFolder, TestName, startedAt);
    }

    /// <summary>Összeállítja és elmenti a futtatás összegzését a közös history-tárolóba, majd riport-exportálhatóvá teszi.</summary>
    private async Task SaveRunToHistoryAsync(DateTime startedAt, DateTime finishedAt)
    {
        var record = new TestRunRecord
        {
            TestName = TestName,
            CategoryId = SelectedCategoryId,
            Target = AutomationTarget.Android,
            StartedAt = startedAt,
            FinishedAt = finishedAt,
            TotalSteps = Steps.Count,
            PassedCount = Steps.Count(s => s.Status == TestStatus.Passed),
            FailedCount = Steps.Count(s => s.Status == TestStatus.Failed),
            SkippedCount = Steps.Count(s => s.Status == TestStatus.Skipped),
            ScreenshotFolderPath = _currentRunScreenshotFolder,
            VideoPath = _lastVideoPath,
            StepResults = Steps.Select(s => new TestStepResult
            {
                StepName = s.Step.Name,
                Status = s.Status,
                Duration = s.Duration,
                Message = s.Message,
                ScreenshotPath = s.ScreenshotPath
            }).ToList()
        };

        _lastRunRecord = record;
        OnPropertyChanged(nameof(HasLastRun));

        try
        {
            await _historyService.SaveRunAsync(record);
        }
        catch (Exception ex)
        {
            _notificationService.Show($"Előzmény mentése sikertelen: {ex.Message}", NotificationType.Warning);
        }
    }

    /// <summary>A legutóbbi futtatás HTML riportjának exportálása fájlba, majd megnyitása böngészőben.</summary>
    [RelayCommand]
    private async Task ExportReportAsync()
    {
        if (_lastRunRecord is null)
        {
            _notificationService.Show("Még nincs futtatási eredmény, amiből riportot lehetne készíteni.", NotificationType.Warning);
            return;
        }

        var result = await ReportExporter.ExportAsync(_lastRunRecord, _reportService, TestName);
        if (result is not null)
            _notificationService.Show(result.Message, result.Success ? NotificationType.Success : NotificationType.Error);
    }

    private bool CanRun() => !IsRunning && Steps.Count > 0 && !string.IsNullOrWhiteSpace(SelectedCategoryId) && !IsAndroidSdkMissing;

    /// <summary>A Beállításokban választott mód szerint (soha / csak hiba / minden lépés) ment képernyőképet,
    /// a futtatáshoz tartozó, ResolveRunScreenshotFolder által létrehozott almappába.</summary>
    private async Task CaptureScreenshotIfNeededAsync(TestStepRow row, bool isFailure)
    {
        var mode = _settingsService.Current.ScreenshotCaptureMode;
        var shouldCapture = mode == AT.Infrastructure.ScreenshotCaptureMode.Always
            || (isFailure && mode == AT.Infrastructure.ScreenshotCaptureMode.OnErrorOnly);

        if (!shouldCapture || _currentRunScreenshotFolder is null)
            return;

        try
        {
            var bytes = await _driver.GetScreenshotAsync();

            var fileName = $"{SanitizeFileName(row.Step.Name)}_{DateTime.Now:HHmmss_fff}.png";
            var fullPath = Path.Combine(_currentRunScreenshotFolder, fileName);

            await File.WriteAllBytesAsync(fullPath, bytes);
            row.ScreenshotPath = fullPath;

            if (isFailure)
                _notificationService.Show($"Képernyőkép mentve: {fullPath}", NotificationType.Info);
        }
        catch (Exception ex)
        {
            _notificationService.Show($"Képernyőkép mentése sikertelen: {ex.Message}", NotificationType.Warning);
        }
    }

    private static string SanitizeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var sanitized = new string(name.Select(c => invalid.Contains(c) ? '_' : c).ToArray());
        return sanitized.Length > 40 ? sanitized[..40] : sanitized;
    }

    [RelayCommand]
    private async Task SaveStepsAsync()
    {
        if (Steps.Count == 0)
        {
            _notificationService.Show("Nincs menthető lépés.", NotificationType.Warning);
            return;
        }

        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = "Lépéssor mentése",
            Filter = "XML fájl (*.xml)|*.xml",
            DefaultExt = ".xml",
            InitialDirectory = _savedTestsService.EnsureFolder(),
            FileName = string.IsNullOrWhiteSpace(TestName) ? "mobil-lepesek.xml" : $"{TestName}.xml"
        };

        if (dialog.ShowDialog() != true)
            return;

        try
        {
            await _fileService.SaveAsync(dialog.FileName, AutomationTarget.Android, Steps.Select(r => r.Step), TestName, SelectedCategoryId, TestDescription, Variables.ToModels(), recordVersion: true);
            _currentFilePath = dialog.FileName;
            _notificationService.Show("Lépéssor elmentve.", NotificationType.Success);
            DraftService.Instance.MarkClean(AutomationTarget.Android);
        }
        catch (Exception ex)
        {
            _notificationService.Show($"Mentés sikertelen: {ex.Message}", NotificationType.Error);
        }
    }

    [RelayCommand]
    private async Task LoadStepsAsync()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Lépéssor betöltése",
            Filter = "XML fájl (*.xml)|*.xml",
            InitialDirectory = _savedTestsService.EnsureFolder()
        };

        if (dialog.ShowDialog() != true)
            return;

        try
        {
            var file = await _fileService.LoadAsync(dialog.FileName, AutomationTarget.Android);

            Steps.Clear();
            foreach (var dto in file.Steps)
                Steps.Add(new TestStepRow { Step = AT.Infrastructure.TestSuiteMapper.ToTestStep(dto, AutomationTarget.Android) });

            TestName = file.Name ?? "";
            TestDescription = file.Description ?? "";
            Variables.Load(file.Variables.Select(AT.Infrastructure.TestSuiteMapper.ToVariable));
            _currentFilePath = dialog.FileName;

            LoadAvailableCategories();
            if (!string.IsNullOrWhiteSpace(file.CategoryId) && AvailableCategories.Any(c => c.Id == file.CategoryId))
                SelectedCategoryId = file.CategoryId;

            CancelEdit();
            DraftService.Instance.MarkClean(AutomationTarget.Android);
            _notificationService.Show($"{file.Steps.Count} lépés betöltve.", NotificationType.Success);
        }
        catch (Exception ex)
        {
            _notificationService.Show($"Betöltés sikertelen: {ex.Message}", NotificationType.Error);
        }
    }

    [RelayCommand]
    private async Task TogglePicking()
    {
        if (!_driver.IsRunning)
            await RefreshDeviceStatusAsync();

        if (!_driver.IsRunning && !IsDeviceConnected)
        {
            _notificationService.Show("Nincs csatlakoztatott eszköz és nincs aktív session sem.", NotificationType.Warning);
            return;
        }

        IsPicking = !IsPicking;
        if (IsPicking)
            IsRecording = false; // a két mód kölcsönösen kizárja egymást
        InspectorCandidates.Clear();
        OnPropertyChanged(nameof(HasInspectorResult));

        if (IsPicking && !IsMirroring)
            await ToggleMirroring();
    }

    /// <summary>Az élő kijelző képére kattintva hívja a code-behind (relatív, 0..1 koordinátával).
    /// Aktív Appium-session esetén az Appium PageSource-t, egyébként (session nélkül, csak
    /// csatlakoztatott eszközzel) a közvetlen adb-alapú uiautomator dump-ot használja.
    /// Felvevő módban (IsRecording) a talált elemet NEM jelölt-listaként mutatja meg
    /// kiválasztásra, hanem AZONNAL, automatikusan hozzáad egy lépést — ez az asszisztált
    /// felvétel lényege: a mobil oldalon nincs natív "hallgasd az érintéseket"
    /// mechanizmus, ezért minden rögzítendő kattintást a felhasználónak magán az élő
    /// kijelzőn kell megtennie (nem a telefonon közvetlenül). Az isLongPress paramétert a
    /// code-behind (MobileScreenMirrorWindow/MobileTestView) állítja be — onnan méri az
    /// egér lenyomva tartásának idejét, hogy koppintás vagy hosszan nyomás történt-e.</summary>
    public async Task CaptureElementAtAsync(double relativeX, double relativeY, bool isLongPress = false)
    {
        if ((!IsPicking && !IsRecording) || relativeX is < 0 or > 1 || relativeY is < 0 or > 1)
            return;

        // Ha épp egy szövegmezőt figyelünk (a felhasználó gépel), ezt még a tényleges
        // elem-feloldás ELŐTT megjegyezzük — ha a lentebbi keresés nem talál semmit
        // (mert ez valójában a képernyő-billentyűzet egy gombja volt, ami nem része az
        // app UI-fájának), NEM mutatunk figyelmeztetést, csendben kihagyjuk.
        var hadPendingTypingTarget = IsRecording && _pendingTypingTarget is not null;

        // A KÖVETKEZŐ gesztus feldolgozása ELŐTT lezárjuk az esetleges előző, figyelt
        // szövegmezőt — lásd FlushPendingTypingTargetAsync doksi.
        if (IsRecording)
            await FlushPendingTypingTargetAsync();

        var info = _driver.IsRunning
            ? await _driver.GetElementAtRelativePointAsync(relativeX, relativeY)
            : await _driver.GetElementAtRelativePointViaAdbAsync(relativeX, relativeY);

        if (info is null)
        {
            if (IsRecording)
            {
                // Nincs azonosítható elem a ponton (pl. játék, WebView, egyedi rajzolt nézet): koordinátás lépésként
                // rögzítjük, hogy a gesztus ne vesszen el. Billentyűzet-gombnál (figyelt szövegmező) továbbra is csendben kihagyjuk.
                if (!hadPendingTypingTarget)
                    await RecordTapPointAsync(relativeX, relativeY, isLongPress);
                return;
            }

            if (!hadPendingTypingTarget)
                _notificationService.Show("Nem található elem ezen a ponton.", NotificationType.Warning);

            if (IsPicking)
            {
                InspectorCandidates.Clear();
                OnPropertyChanged(nameof(HasInspectorResult));
            }
            return;
        }

        if (IsRecording)
        {
            AddRecordedClickStep(info, isLongPress ? MobileStepAction.LongPress : MobileStepAction.Click, relativeX, relativeY);
            await ForwardGestureAsync(isLongPress ? MobileStepAction.LongPressPoint : MobileStepAction.TapPoint, FormatPoint(relativeX, relativeY));
            return;
        }

        InspectorCandidates.Clear();

        AddInspectorCandidate(LocatorType.Id, "resource-id", info.ResourceId, info.ResourceIdMatchIndex, info.ResourceIdMatchCount);
        AddInspectorCandidate(LocatorType.AccessibilityId, "content-desc", info.ContentDesc, info.ContentDescMatchIndex, info.ContentDescMatchCount);
        AddInspectorCandidate(LocatorType.Name, "name (megjelenített szöveg)", info.Text, info.TextMatchIndex, info.TextMatchCount);
        AddInspectorCandidate(LocatorType.ClassName, "class", info.ClassName, info.ClassNameMatchIndex, info.ClassNameMatchCount);
        AddInspectorCandidate(LocatorType.XPath, "XPath (attribútum-alapú)", info.XPath);
        AddInspectorCandidate(LocatorType.XPath, "XPath (abszolút útvonal)", info.AbsoluteXPath);

        OnPropertyChanged(nameof(HasInspectorResult));

        if (!HasInspectorResult)
            _notificationService.Show("Az elemnek nincs használható azonosítója.", NotificationType.Warning);
    }

    /// <summary>Felvevő módban a kattintott elemből közvetlenül épít egy "Click" VAGY
    /// "LongPress" TestStep-et (az action paraméter alapján), és hozzáadja a listához —
    /// ugyanazt a prioritási sorrendet követi, mint amit a felhasználó kézzel is
    /// választana a jelöltek közül (content-desc > resource-id > class), csak
    /// automatikusan, a legjobb elérhető lokátort választva. KIVÉTEL: ha az elem egy
    /// szövegbeviteli mező (EditText) ÉS ez sima koppintás (nem hosszan nyomás), NEM
    /// rögzítünk Click-et — ehelyett elkezdjük FIGYELNI ezt a mezőt (lásd
    /// _pendingTypingTarget), hogy a rákövetkező, akár a TELEFON SAJÁT billentyűzetén
    /// történő gépelést automatikusan SendKeys/Clear lépésként rögzítsük, amint a
    /// felhasználó elhagyja a mezőt (a következő gesztus előtt, lásd
    /// FlushPendingTypingTargetAsync).</summary>
    private void AddRecordedClickStep(MobileElementInfo info, MobileStepAction action = MobileStepAction.Click, double relativeX = -1, double relativeY = -1)
    {
        string locator;
        LocatorType locatorType;
        int? elementIndex = null;

        if (!string.IsNullOrWhiteSpace(info.ContentDesc))
        {
            locator = info.ContentDesc;
            locatorType = LocatorType.AccessibilityId;
            if (info.ContentDescMatchCount > 1) elementIndex = info.ContentDescMatchIndex;
        }
        else if (!string.IsNullOrWhiteSpace(info.ResourceId))
        {
            locator = info.ResourceId;
            locatorType = LocatorType.Id;
            if (info.ResourceIdMatchCount > 1) elementIndex = info.ResourceIdMatchIndex;
        }
        else if (!string.IsNullOrWhiteSpace(info.ClassName))
        {
            locator = info.ClassName;
            locatorType = LocatorType.ClassName;
            if (info.ClassNameMatchCount > 1) elementIndex = info.ClassNameMatchIndex;
        }
        else
        {
            if (relativeX >= 0 && relativeY >= 0)
            {
                // Az elemnek nincs használható azonosítója — koordinátás lépésként rögzítjük.
                AddPointStepRow(action == MobileStepAction.LongPress ? MobileStepAction.LongPressPoint : MobileStepAction.TapPoint,
                    FormatPoint(relativeX, relativeY));
                return;
            }

            _notificationService.Show("Az elemnek nincs használható azonosítója — kihagyva.", NotificationType.Warning);
            return;
        }

        _lastRecordedLocator = locator;
        _lastRecordedLocatorType = locatorType;
        _lastRecordedElementIndex = elementIndex;

        var isTextInput = (info.ClassName ?? "").Contains("EditText", StringComparison.OrdinalIgnoreCase);

        if (isTextInput && action == MobileStepAction.Click)
        {
            _pendingTypingTarget = (locator, locatorType, elementIndex);
            _pendingTypingInitialText = info.Text ?? "";

            // A szövegfelismerés session-nel ÉS session nélkül (tisztán ADB-vel) is
            // működik (lásd FlushPendingTypingTargetAsync), ezért itt nincs szükség
            // külön figyelmeztetésre — mindkét esetben ugyanaz az útmutató érvényes.
            _notificationService.Show(
                $"Szövegmező kijelölve → {locator} — gépelj a telefonon (vagy a felvétel-panel mezőjébe), a szöveg automatikusan rögzül, amint máshova koppintasz.",
                NotificationType.Info);
            return;
        }

        var actionLabel = action == MobileStepAction.LongPress ? "Hosszan nyomás" : "Kattintás";

        var step = new TestStep
        {
            Id = Guid.NewGuid().ToString("N"),
            Name = $"{actionLabel} → {locator}",
            Target = AutomationTarget.Android,
            Action = action.ToString(),
            Locator = locator,
            LocatorType = locatorType,
            ElementIndex = elementIndex,
            WaitStrategy = WaitStrategy.Clickable,
            TimeoutSeconds = _defaultTimeoutSeconds,
            Label = AT.Infrastructure.StepFlowResolver.GenerateNextLabel(Steps.Select(r => r.Step).ToList())
        };

        AddRecordedStepRow(new TestStepRow { Step = step });
        _notificationService.Show($"Rögzítve: {actionLabel} → {locator}", NotificationType.Success);
    }

    /// <summary>Az a szövegmező (lokátor), amit legutóbb megérintettünk, és aminek a
    /// tartalmát FIGYELJÜK — a következő gesztus (újabb koppintás, húzás, Vissza gomb)
    /// előtt ellenőrizzük, változott-e a tartalma, és ha igen, automatikusan SendKeys
    /// (nem üres végeredmény) vagy Clear (üres végeredmény) lépést rögzítünk. Null, ha
    /// épp nincs figyelt mező.</summary>
    private (string Locator, LocatorType Type, int? ElementIndex)? _pendingTypingTarget;
    private string _pendingTypingInitialText = "";

    /// <summary>Ha van figyelt szövegmező (lásd _pendingTypingTarget), újra lekérdezi az
    /// AKTUÁLIS szövegét — aktív Appium-session esetén a driveren keresztül, session
    /// NÉLKÜL (tisztán tükrözés/csatlakoztatott eszköz esetén) pedig KÖZVETLENÜL ADB-vel
    /// (TryReadElementTextViaAdbAsync), így a szövegfelismerés LaunchApp nélkül is
    /// működik. Ha a szöveg eltér attól, amit a mező tartalmazott, amikor rákoppintottunk,
    /// automatikusan SendKeys vagy Clear lépést rögzít. Ezt a KÖVETKEZŐ gesztus
    /// feldolgozása ELŐTT kell meghívni (koppintás, húzás, Vissza).</summary>
    private async Task FlushPendingTypingTargetAsync()
    {
        if (_pendingTypingTarget is null)
            return;

        var (locator, locatorType, elementIndex) = _pendingTypingTarget.Value;
        var initialText = _pendingTypingInitialText;
        _pendingTypingTarget = null;
        _pendingTypingInitialText = "";

        string? currentText;
        try
        {
            var zeroBasedIndex = Math.Max(0, (elementIndex ?? 1) - 1);
            currentText = _driver.IsRunning
                ? await _driver.TryReadElementTextAsync(locator, locatorType, zeroBasedIndex)
                : await _driver.TryReadElementTextViaAdbAsync(locator, locatorType, zeroBasedIndex);
        }
        catch
        {
            currentText = null;
        }

        // Null = nem sikerült lekérdezni (pl. az eszköz időközben lecsatlakozott) —
        // ilyenkor csendben nem rögzítünk semmit, mert nem tudjuk megbízhatóan
        // megállapítani a változást. Ha a szöveg NEM változott, szintén nincs mit rögzíteni.
        if (currentText is null || currentText == initialText)
            return;

        TestStep step;
        if (string.IsNullOrEmpty(currentText))
        {
            step = new TestStep
            {
                Id = Guid.NewGuid().ToString("N"),
                Name = $"Mező kiürítése → {locator}",
                Target = AutomationTarget.Android,
                Action = MobileStepAction.Clear.ToString(),
                Locator = locator,
                LocatorType = locatorType,
                ElementIndex = elementIndex,
                WaitStrategy = WaitStrategy.Clickable,
                TimeoutSeconds = _defaultTimeoutSeconds,
                Label = AT.Infrastructure.StepFlowResolver.GenerateNextLabel(Steps.Select(r => r.Step).ToList())
            };
        }
        else
        {
            step = new TestStep
            {
                Id = Guid.NewGuid().ToString("N"),
                Name = $"Szöveg beírása → {locator} → {currentText}",
                Target = AutomationTarget.Android,
                Action = MobileStepAction.SendKeys.ToString(),
                Locator = locator,
                LocatorType = locatorType,
                ElementIndex = elementIndex,
                WaitStrategy = WaitStrategy.Clickable,
                Value = currentText,
                TimeoutSeconds = _defaultTimeoutSeconds,
                Label = AT.Infrastructure.StepFlowResolver.GenerateNextLabel(Steps.Select(r => r.Step).ToList())
            };
        }

        AddRecordedStepRow(new TestStepRow { Step = step });
        _notificationService.Show($"Rögzítve: {step.Name}", NotificationType.Success);
    }

    /// <summary>Felvevő módban az utolsó rögzített kattintás lokátorát tároljuk el, hogy
    /// a "Szöveg rögzítése" gomb (lásd RecordingTextInput/AddRecordedTextCommand) tudja,
    /// melyik elemre vonatkozzon a SendKeys lépés.</summary>
    private string? _lastRecordedLocator;
    private LocatorType _lastRecordedLocatorType;
    private int? _lastRecordedElementIndex;

    /// <summary>Felvevő módban a szövegbeviteli mezőkbe írandó szöveg gyors rögzítéséhez —
    /// mivel a mobil oldalon nincs natív "hallgasd a begépelt karaktereket" mechanizmus,
    /// a felhasználó ide írja be a szöveget, ami a "Szöveg rögzítése" gombra kattintva
    /// SendKeys lépésként kerül be, az UTOLJÁRA rögzített kattintás lokátorát célozva
    /// (a tipikus munkafolyamat: kattints a mezőre az élő kijelzőn → írd be ide a
    /// szöveget → "Szöveg rögzítése").</summary>
    [ObservableProperty]
    private string recordingTextInput = "";

    [RelayCommand]
    private void AddRecordedText()
    {
        if (string.IsNullOrWhiteSpace(RecordingTextInput))
            return;

        if (_lastRecordedLocator is null)
        {
            _notificationService.Show("Előbb kattints egy mezőre az élő kijelzőn, hogy legyen mihez rendelni a szöveget.", NotificationType.Warning);
            return;
        }

        var step = new TestStep
        {
            Id = Guid.NewGuid().ToString("N"),
            Name = $"Szöveg beírása → {_lastRecordedLocator} → {RecordingTextInput}",
            Target = AutomationTarget.Android,
            Action = MobileStepAction.SendKeys.ToString(),
            Locator = _lastRecordedLocator,
            LocatorType = _lastRecordedLocatorType,
            ElementIndex = _lastRecordedElementIndex,
            Value = RecordingTextInput,
            TimeoutSeconds = _defaultTimeoutSeconds,
            Label = AT.Infrastructure.StepFlowResolver.GenerateNextLabel(Steps.Select(r => r.Step).ToList())
        };

        AddRecordedStepRow(new TestStepRow { Step = step });
        RecordingTextInput = "";

        // Ha épp ugyanezt a mezőt figyeltük automatikus felismerésre, azt itt
        // leállítjuk — a kézi rögzítés érvényesüljön, ne duplázódjon egy automatikus
        // SendKeys/Clear lépéssel a következő gesztusnál.
        if (_pendingTypingTarget?.Locator == _lastRecordedLocator)
            _pendingTypingTarget = null;
    }

    // ---------------- Koordinátás gesztusok felvétele a tükrön ----------------

    /// <summary>Felvételkor a tükrön végzett gesztus az eszközre is el legyen küldve (különben csak lépésként rögzül,
    /// az eszköz nem mozdul). Alapból kikapcsolt: ha a telefont közvetlenül is használod, ne kapjon dupla érintést.</summary>
    [ObservableProperty]
    private bool forwardGesturesToDevice;

    private static string FormatPoint(double x, double y)
        => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{x:0.000};{y:0.000}");

    private TestStep BuildPointStep(MobileStepAction action, string value) => new()
    {
        Id = Guid.NewGuid().ToString("N"),
        Name = BuildStepName(action, string.Empty, value),
        Target = AutomationTarget.Android,
        Action = action.ToString(),
        Value = value,
        TimeoutSeconds = _defaultTimeoutSeconds,
        Label = AT.Infrastructure.StepFlowResolver.GenerateNextLabel(Steps.Select(r => r.Step).ToList())
    };

    private void AddPointStepRow(MobileStepAction action, string value)
    {
        var step = BuildPointStep(action, value);
        AddRecordedStepRow(new TestStepRow { Step = step });
        _notificationService.Show($"Rögzítve: {step.Name}", NotificationType.Success);
    }

    /// <summary>A tükrön végzett gesztust elküldi az eszköznek is, ha a "Továbbítás az eszközre" be van kapcsolva.</summary>
    private async Task ForwardGestureAsync(MobileStepAction action, string value)
    {
        if (!ForwardGesturesToDevice)
            return;

        try
        {
            var forwarded = await _driver.TryForwardGestureAsync(BuildPointStep(action, value));
            if (!forwarded)
                _notificationService.Show("Ezt a gesztust munkamenet (Appium) nélkül nem lehet az eszközre továbbítani.", NotificationType.Warning);
        }
        catch (Exception ex)
        {
            _notificationService.Show($"A gesztus továbbítása az eszközre nem sikerült: {ex.Message}", NotificationType.Warning);
        }
    }

    /// <summary>Koppintás / hosszan nyomás rögzítése egy KOORDINÁTÁRA (elem-feloldás nélkül) — a tükrön Shift+kattintással,
    /// vagy automatikusan, ha a ponton nincs azonosítható elem.</summary>
    public async Task RecordTapPointAsync(double relativeX, double relativeY, bool isLongPress = false)
    {
        if (!IsRecording || relativeX is < 0 or > 1 || relativeY is < 0 or > 1)
            return;

        await FlushPendingTypingTargetAsync();

        var action = isLongPress ? MobileStepAction.LongPressPoint : MobileStepAction.TapPoint;
        var value = FormatPoint(relativeX, relativeY);
        AddPointStepRow(action, value);
        await ForwardGestureAsync(action, value);
    }

    /// <summary>A tükrön végzett húzást a pontos kezdő- és végponttal, időtartammal rögzíti (görgetés adott területen, csúszka).</summary>
    public async Task RecordSwipePointsAsync(double startX, double startY, double endX, double endY, int durationMilliseconds)
    {
        if (!IsRecording)
            return;

        await FlushPendingTypingTargetAsync();

        var inv = System.Globalization.CultureInfo.InvariantCulture;
        var value = string.Create(inv, $"{startX:0.000};{startY:0.000};{endX:0.000};{endY:0.000};{Math.Clamp(durationMilliseconds, 80, 3000)}");
        AddPointStepRow(MobileStepAction.SwipePoints, value);
        await ForwardGestureAsync(MobileStepAction.SwipePoints, value);
    }

    /// <summary>Kétujjas nagyítás (open = true) vagy kicsinyítés rögzítése a megadott pont körül.</summary>
    public async Task RecordPinchAsync(bool open, double relativeX, double relativeY)
    {
        if (!IsRecording)
            return;

        await FlushPendingTypingTargetAsync();

        var action = open ? MobileStepAction.PinchOpen : MobileStepAction.PinchClose;
        var value = FormatPoint(relativeX, relativeY) + ";40";
        AddPointStepRow(action, value);
        await ForwardGestureAsync(action, value);
    }

    /// <summary>Felvevő módban egy húzó-gesztust (az élő kijelzőn kattintva-húzva-
    /// elengedve végzett mozdulatot, VAGY a telefonon ténylegesen végzett húzást — lásd
    /// MobileAutomationDriver.SwipeGestureDetected) Swipe lépésként rögzít. A direction a
    /// MobileStepAction.Swipe futtatáskori Value-jának megfelelő magyar irány-szó
    /// ("Fel"/"Le"/"Balra"/"Jobbra").</summary>
    public async Task AddRecordedSwipeStep(string direction)
    {
        if (!IsRecording)
            return;

        await FlushPendingTypingTargetAsync();

        var step = new TestStep
        {
            Id = Guid.NewGuid().ToString("N"),
            Name = $"Húzás → {direction}",
            Target = AutomationTarget.Android,
            Action = MobileStepAction.Swipe.ToString(),
            Value = direction,
            TimeoutSeconds = _defaultTimeoutSeconds,
            Label = AT.Infrastructure.StepFlowResolver.GenerateNextLabel(Steps.Select(r => r.Step).ToList())
        };

        AddRecordedStepRow(new TestStepRow { Step = step });
        _notificationService.Show($"Rögzítve: Húzás → {direction}", NotificationType.Success);
    }

    /// <summary>Felvevő módban a telefon Vissza gombjának megnyomását (lásd
    /// MobileAutomationDriver.BackButtonDetected) "Vissza gomb" (PressBack) lépésként
    /// rögzíti. FONTOS: ehhez a MobileStepAction enumban léteznie kell egy "PressBack"
    /// értéknek, és a MobileAutomationDriver.ExecuteStepCore-ban egy hozzá tartozó
    /// case-nek (driver.PressKeyCode(4)) — ha ez az enum-érték még nem létezik nálad,
    /// fel kell venned.</summary>
    public async Task AddRecordedBackStepAsync()
    {
        if (!IsRecording)
            return;

        await FlushPendingTypingTargetAsync();

        var step = new TestStep
        {
            Id = Guid.NewGuid().ToString("N"),
            Name = "Vissza gomb",
            Target = AutomationTarget.Android,
            Action = MobileStepAction.PressBack.ToString(),
            TimeoutSeconds = _defaultTimeoutSeconds,
            Label = AT.Infrastructure.StepFlowResolver.GenerateNextLabel(Steps.Select(r => r.Step).ToList())
        };

        AddRecordedStepRow(new TestStepRow { Step = step });
        _notificationService.Show("Rögzítve: Vissza gomb.", NotificationType.Success);
    }

    /// <summary>Felvevő módban egy "Mező kiürítése" (Clear) lépést rögzít az UTOLJÁRA
    /// rögzített kattintás/hosszan-nyomás lokátorára — ugyanaz a munkafolyamat, mint a
    /// "Szöveg rögzítése" gombnál: kattints a mezőre az élő kijelzőn, majd nyomd meg ezt
    /// a gombot, ha a mezőt üresre szeretnéd állítani (nem szöveget beírni).</summary>
    [RelayCommand]
    private void AddRecordedClear()
    {
        if (_lastRecordedLocator is null)
        {
            _notificationService.Show("Előbb kattints egy mezőre az élő kijelzőn, hogy legyen mit kiüríteni.", NotificationType.Warning);
            return;
        }

        var step = new TestStep
        {
            Id = Guid.NewGuid().ToString("N"),
            Name = $"Mező kiürítése → {_lastRecordedLocator}",
            Target = AutomationTarget.Android,
            Action = MobileStepAction.Clear.ToString(),
            Locator = _lastRecordedLocator,
            LocatorType = _lastRecordedLocatorType,
            ElementIndex = _lastRecordedElementIndex,
            TimeoutSeconds = _defaultTimeoutSeconds,
            Label = AT.Infrastructure.StepFlowResolver.GenerateNextLabel(Steps.Select(r => r.Step).ToList())
        };

        AddRecordedStepRow(new TestStepRow { Step = step });
        _notificationService.Show("Rögzítve: Mező kiürítése.", NotificationType.Success);

        if (_pendingTypingTarget?.Locator == _lastRecordedLocator)
            _pendingTypingTarget = null;
    }

    /// <summary>
    /// Felvevő mód be-/kikapcsolása. Bekapcsoláskor, ha még nincs aktív session, NEM kér
    /// LaunchApp-ot — ehelyett automatikusan CSATLAKOZIK ahhoz az alkalmazáshoz, ami épp
    /// előtérben fut a telefonon (MobileAutomationDriver.AttachToRunningAppAsync) — a
    /// felhasználó KÉZZEL, közvetlenül a telefonon nyitja meg, amit tesztelni szeretne,
    /// mi csak "belecsatlakozunk". Automatikusan elindítja az élő kijelző tükrözését is
    /// (ha még nem aktív), ÉS a telefon-natív bemenet figyelését
    /// (StartDeviceInputRecordingAsync) — ez utóbbi a TÉNYLEGES, telefonon végzett
    /// érintéseket/gombnyomásokat rögzíti, NEM az élő kijelző képére kattintást a PC
    /// egerével (bár az utóbbi is tovább működik, ha valaki mégis úgy szeretné használni).
    /// </summary>
    [RelayCommand]
    private async Task ToggleRecording()
    {
        if (IsRecording)
        {
            IsRecording = false;
            _typingFlushDebounceTimer.Stop();
            _driver.TapGestureDetected -= OnDeviceTapGestureDetected;
            _driver.SwipeGestureDetected -= OnDeviceSwipeGestureDetected;
            _driver.BackButtonDetected -= OnDeviceBackButtonDetected;
            _driver.StopDeviceInputRecording();
            _lastRecordedLocator = null;
            _pendingTypingTarget = null;
            RecordingTextInput = "";
            _notificationService.Show("Felvétel leállítva.", NotificationType.Info);
            return;
        }

        if (!IsDeviceConnected)
            await RefreshDeviceStatusAsync();

        if (!_driver.IsRunning && !IsDeviceConnected)
        {
            _notificationService.Show("Nincs csatlakoztatott eszköz — csatlakoztass egy telefont USB-n.", NotificationType.Warning);
            return;
        }

        // Ha még nincs aktív Appium-session, CSATLAKOZUNK ahhoz, ami épp előtérben fut a
        // telefonon — NEM indítunk/telepítünk semmit (LaunchApp-ot NEM kérünk). Ha ez a
        // csatlakozás bármiért nem sikerülne (pl. a képernyő zárolva van, vagy egy
        // rendszer-dialógus van elöl), a felvétel MÉG ÍGY IS elindul, csak a tisztán
        // adb-alapú (kattintás/húzás/Vissza igen, automatikus szövegfelismerés nem) módon.
        if (!_driver.IsRunning)
        {
            try
            {
                await _driver.StartAsync();
                await _driver.AttachToRunningAppAsync();
            }
            catch (Exception ex)
            {
                _notificationService.Show(
                    $"Nem sikerült csatlakozni a telefonon jelenleg futó alkalmazáshoz ({ex.Message}) — a felvétel " +
                    "korlátozott (adb-alapú) módban indul: kattintás/húzás/Vissza gomb működik, de az automatikus " +
                    "szövegfelismerés nem.",
                    NotificationType.Warning);
            }
        }

        IsRecording = true;
        IsPicking = false;
        InspectorCandidates.Clear();
        OnPropertyChanged(nameof(HasInspectorResult));

        if (!IsMirroring)
            await ToggleMirroring();

        try
        {
            _driver.TapGestureDetected += OnDeviceTapGestureDetected;
            _driver.SwipeGestureDetected += OnDeviceSwipeGestureDetected;
            _driver.BackButtonDetected += OnDeviceBackButtonDetected;
            await _driver.StartDeviceInputRecordingAsync();
        }
        catch (Exception ex)
        {
            _driver.TapGestureDetected -= OnDeviceTapGestureDetected;
            _driver.SwipeGestureDetected -= OnDeviceSwipeGestureDetected;
            _driver.BackButtonDetected -= OnDeviceBackButtonDetected;
            _notificationService.Show(
                $"A telefon-natív bemenet figyelése nem indult el ({ex.Message}) — az élő kijelző képére kattintva PC-egérrel továbbra is tudsz rögzíteni.",
                NotificationType.Warning);
        }

        _notificationService.Show(
            "Felvétel elindult — használd a TELEFONT normálisan: koppints, gépelj, nyomd meg a Vissza gombot. " +
            "Minden koppintás/hosszan nyomás/húzás/Vissza automatikusan lépést ad hozzá, a begépelt szöveg is " +
            "automatikusan rögzül, amint elhagyod a mezőt. (Az élő kijelző képére PC-egérrel kattintás is " +
            "továbbra is működik, ha inkább azt használnád.)",
            NotificationType.Success);
    }

    /// <summary>A driver TapGestureDetected eseménye — a HÁTTÉRSZÁLRÓL érkezik (a
    /// getevent-olvasó szálról), ezért NEM szabad közvetlenül UI-elemet módosítani
    /// belőle szinkron módon — de mivel a Steps ObservableCollection módosítása a
    /// CommunityToolkit generálta property-kön/parancsokon keresztül történik, és a
    /// WPF Dispatcher ezt a legtöbb esetben tolerálja async Task-okból, itt egyszerű
    /// fire-and-forget hívással oldjuk meg; ha ütközést tapasztalnál (pl. "the calling
    /// thread cannot access this object"), szólj, és Dispatcher.Invoke-ra váltjuk.
    ///
    /// FONTOS: amíg egy szövegmezőt figyelünk (_pendingTypingTarget — a felhasználó épp
    /// GÉPEL a telefon saját billentyűzetén), a képernyő ALSÓ ~45%-ában történő
    /// koppintásokat SZÁNDÉKOSAN KIHAGYJUK — a virtuális billentyűzet mindig a képernyő
    /// alján jelenik meg, tehát ezek szinte biztosan billentyű-lenyomások, NEM valódi
    /// alkalmazás-elemre koppintások. A billentyűzet gombjai nem részei az app saját
    /// UI-fájának, ezért minden egyes leütött billentyű "nem található elem" hibát
    /// okozott volna enélkül a szűrés nélkül. Ez egy heurisztika (a billentyűzet
    /// tényleges magassága eszközönként/alkalmazásonként eltérhet) — ha nálad rosszul
    /// szűrne (pl. egy alsó pozíciójú mezőt is kihagyna), szólj, finomítjuk.</summary>
    private void OnDeviceTapGestureDetected(double relativeX, double relativeY, bool isLongPress)
    {
        var hasPending = _pendingTypingTarget is not null;
        var filtered = hasPending && !isLongPress && relativeY > 0.55;

        if (filtered)
        {
            // Ez a koppintás (is) egy billentyűzet-gomb volt (akár egy betű, akár a
            // "Kész/Tovább/Küldés" gomb — ezt nem tudjuk megkülönböztetni) — újraindítjuk
            // az "elcsendesedés" időzítőt. A Dispatcher.InvokeAsync azért kell, mert ez
            // az esemény a getevent-olvasó HÁTTÉRSZÁLRÓL érkezik, egy DispatcherTimer
            // Start()-ját viszont csak a UI-szálról szabad hívni.
            _ = System.Windows.Application.Current?.Dispatcher.InvokeAsync(() =>
            {
                _typingFlushDebounceTimer.Stop();
                _typingFlushDebounceTimer.Start();
            });
            return;
        }

        if (hasPending)
        {
            // Egy VALÓDI (nem billentyűzet-zónás) koppintás történt — a debounce-
            // időzítőre már nincs szükség, a lentebbi CaptureElementAtAsync úgyis
            // azonnal lezárja a figyelt mezőt (FlushPendingTypingTargetAsync).
            _ = System.Windows.Application.Current?.Dispatcher.InvokeAsync(() => _typingFlushDebounceTimer.Stop());
        }

        _ = System.Windows.Application.Current?.Dispatcher.InvokeAsync(
            () => CaptureElementAtAsync(relativeX, relativeY, isLongPress));
    }

    private void OnDeviceSwipeGestureDetected(string direction)
        => _ = System.Windows.Application.Current?.Dispatcher.InvokeAsync(
            () => AddRecordedSwipeStep(direction));

    private void OnDeviceBackButtonDetected()
        => _ = System.Windows.Application.Current?.Dispatcher.InvokeAsync(
            () => AddRecordedBackStepAsync());

    /// <summary>matchCount &gt; 1 esetén a Label-hez hozzáfűzi a "lokátor N. eleme (összesen M)"
    /// jelzést,
    /// és a jelöltbe belekerül a MatchIndex/MatchCount is — ez adja meg a felhasználónak
    /// (és a lépésbe automatikusan beillesztve az ElementIndex-et), hányadik egyező
    /// elemre kattintott, amikor a lokátor nem egyedi.</summary>
    private void AddInspectorCandidate(LocatorType type, string label, string? value, int matchIndex = 0, int matchCount = 0)
    {
        if (string.IsNullOrWhiteSpace(value))
            return;

        var suffix = matchCount > 1 ? $" — lokátor {matchIndex}. eleme (összesen {matchCount})" : "";
        InspectorCandidates.Add(new LocatorCandidate
        {
            Type = type,
            Label = label + suffix,
            Value = value,
            MatchIndex = matchCount > 1 ? matchIndex : null,
            MatchCount = matchCount > 1 ? matchCount : null
        });
    }

    /// <summary>A kiválasztott lokátor értékét a vágólapra másolja (a lépésbe beillesztés nélkül).</summary>
    [RelayCommand]
    private void CopyInspectorCandidate(LocatorCandidate? candidate)
    {
        if (candidate is null || string.IsNullOrEmpty(candidate.Value))
            return;

        try
        {
            Clipboard.SetText(candidate.Value);
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            // a vágólapot épp egy másik program használja — a felhasználó újra megnyomhatja a gombot
        }
    }

    [RelayCommand]
    private void UseInspectorCandidate(LocatorCandidate? candidate)
    {
        if (candidate is null)
            return;

        NewLocatorType = candidate.Type;
        NewLocator = candidate.Value;
        NewElementIndex = candidate.MatchIndex?.ToString() ?? "";
        var fb = LocatorCandidate.PickFallback(InspectorCandidates.ToList(), candidate);
        NewFallbackLocator = fb?.Value ?? "";
        if (fb is not null) NewFallbackLocatorType = fb.Type;
        InspectorCandidates.Clear();
        OnPropertyChanged(nameof(HasInspectorResult));
        IsPicking = false;

        var indexNote = candidate.MatchIndex.HasValue ? $" (elem sorszáma: {candidate.MatchIndex})" : "";
        _notificationService.Show($"Lokátor beillesztve az elem-keresőből{indexNote}.", NotificationType.Success);
    }

    [RelayCommand]
    private async Task StopAllAsync()
    {
        _mirrorTimer.Stop();
        IsMirroring = false;
        ScreenImage = null;
        await _driver.StopAsync();
        _notificationService.Show("Session és Appium szerver leállítva.", NotificationType.Info);
    }

    // ===================== BILLENTYŰPARANCSOK =====================
    // A MobileTestView.xaml.cs PreviewKeyDown-ja hívja meg ezeket, a SelectedStep-et
    // használva "a kijelölt lépés" gyanánt. A metódusok szándékosan tolerálják a
    // hiányzó kijelölést (null SelectedStep esetén egyszerűen nem csinálnak semmit),
    // hogy a billentyűparancs lenyomása sose dobjon hibát, ha épp nincs kijelölt sor.

    /// <summary>Ctrl+S — a kijelölt lépéstől függetlenül mindig a teljes lépéssort menti.</summary>
    public void HandleSaveShortcut() => SaveStepsCommand.Execute(null);

    /// <summary>Ctrl+O — lépéssor betöltése.</summary>
    public void HandleLoadShortcut() => LoadStepsCommand.Execute(null);

    /// <summary>F5 — teljes futtatás az elejétől.</summary>
    public void HandleRunShortcut()
    {
        if (RunStepsCommand.CanExecute(null))
            RunStepsCommand.Execute(null);
    }

    /// <summary>Shift+F5 — leállítás.</summary>
    public void HandleStopShortcut() => StopAllCommand.Execute(null);

    /// <summary>Delete — a kijelölt lépés törlése.</summary>
    public void HandleDeleteShortcut()
    {
        if (SelectedStep is { } row)
            RemoveStepCommand.Execute(row);
    }

    /// <summary>Ctrl+D — a kijelölt lépés duplikálása.</summary>
    public void HandleDuplicateShortcut()
    {
        if (SelectedStep is { } row)
            DuplicateStepCommand.Execute(row);
    }

    /// <summary>Ctrl+↑ — a kijelölt lépés feljebb mozgatása.</summary>
    public void HandleMoveUpShortcut()
    {
        if (SelectedStep is { } row)
            MoveStepUpCommand.Execute(row);
    }

    /// <summary>Ctrl+↓ — a kijelölt lépés lejjebb mozgatása.</summary>
    public void HandleMoveDownShortcut()
    {
        if (SelectedStep is { } row)
            MoveStepDownCommand.Execute(row);
    }

    /// <summary>Esc — folyamatban lévő szerkesztés megszakítása.</summary>
    public void HandleEscapeShortcut()
    {
        if (IsEditing)
            CancelEditCommand.Execute(null);
    }

    private static string BuildStepName(MobileStepAction action, string locator, string value) => action switch
    {
        // StartEmulator/StopEmulator case-ek kikommentelve — az enum-értékek
        // megmaradnak (lásd MobileStepAction.cs), csak a UI-oldali lépésnév-építést
        // vettük ki, mivel ezekre a lépéstípusokra jelenleg nincs szükség.
        //MobileStepAction.StartEmulator => $"Emulátor indítása → {value}",
        MobileStepAction.LaunchApp => $"Alkalmazás telepítése/indítása → {value}",
        MobileStepAction.Click => $"Kattintás → {locator}",
        MobileStepAction.LongPress => $"Hosszan nyomás → {locator}",
        MobileStepAction.SendKeys => $"Szöveg beírása → {locator} → {value}",
        MobileStepAction.Clear => $"Mező ürítése → {locator}",
        MobileStepAction.Swipe => $"Húzás → {value}",
        MobileStepAction.TapPoint => $"Koppintás a ponton → {value}",
        MobileStepAction.LongPressPoint => $"Hosszan nyomás a ponton → {value}",
        MobileStepAction.SwipePoints => $"Húzás (pontos) → {value}",
        MobileStepAction.PinchOpen => $"Nagyítás → {value}",
        MobileStepAction.PinchClose => $"Kicsinyítés → {value}",
        MobileStepAction.ScrollToElement => $"Görgetés az elemig → {locator}",
        MobileStepAction.ReadAttribute => $"Attribútum kiolvasása → {locator} → {value}",
        MobileStepAction.Wait => "Várakozás",
        MobileStepAction.WaitVisible => $"Várakozás láthatóra → {locator}",
        MobileStepAction.WaitPresent => $"Várakozás megjelenésre → {locator}",
        MobileStepAction.WaitAbsent => $"Várakozás eltűnésre → {locator}",
        MobileStepAction.WaitHasText => $"Várakozás szövegre → {locator} → {value}",
        MobileStepAction.WaitHasAttribute => $"Várakozás attribútumra → {locator} → {value}",
        MobileStepAction.AssertText => $"Ellenőrzés: szöveg = „{value}” → {locator}",
        MobileStepAction.AssertTextContains => $"Ellenőrzés: szöveg tartalmazza „{value}” → {locator}",
        MobileStepAction.AssertVisible => $"Ellenőrzés: látható → {locator}",
        MobileStepAction.AssertNotVisible => $"Ellenőrzés: nem látható → {locator}",
        MobileStepAction.AssertNumber => $"Ellenőrzés: szám {value} → {locator}",
        MobileStepAction.AssertScreenshot => $"Ellenőrzés: képernyőkép egyezik → {value}",
        MobileStepAction.StoreText => $"Érték mentése: {{{{{AT.Core.Assertions.CaptureEngine.ParseName(value)}}}}} ← {locator}",
        MobileStepAction.RunMacro => $"Makró futtatása → {value}",
        MobileStepAction.Close => "Alkalmazás bezárása",
        //MobileStepAction.StopEmulator => "Emulátor leállítása",
        MobileStepAction.IfVisible => $"Ha látszik → {locator}",
        MobileStepAction.IfNotVisible => $"Ha nem látszik → {locator}",
        MobileStepAction.RepeatTimes => $"Ismételd {value}×",
        MobileStepAction.WhileVisible => $"Amíg látszik → {locator}",
        MobileStepAction.EndBlock => "Blokk vége",
        _ => action.ToString()
    };
}
