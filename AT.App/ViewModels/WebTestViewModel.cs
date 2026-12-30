using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using AT.App.Models;
using AT.App.Services;
using AT.Automation.Web;
using AT.Core.Contracts;
using AT.Core.Models;
using AT.Infrastructure;
using AT.App.Views;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AT.App.ViewModels;

public sealed partial class WebTestViewModel : ObservableObject
{
    private readonly WebAutomationDriver _driver;
    private readonly INotificationService _notificationService;
    private readonly AT.Infrastructure.ITestSuiteFileService _fileService;
    private readonly AT.Infrastructure.ISavedTestsService _savedTestsService;
    private readonly AT.Infrastructure.ISettingsService _settingsService;
    private readonly ITestRunHistoryService _historyService;
    private readonly ITestReportService _reportService;
    private readonly IScheduledTaskService _scheduledTaskService;
    private readonly ISchedulerService _schedulerService;
    private readonly ITestCategoryService _categoryService;
    private readonly DispatcherTimer _recordingTimer;

    // A folyamatban lévő (vagy legutóbb befejezett) futtatás képernyőkép-mappája — null, ha ehhez a futtatáshoz nem készül kép.
    private string? _currentRunScreenshotFolder;
    private string? _lastVideoPath;
    private AT.App.Services.RunProgressHandle? _progress;

    // A legutóbbi futtatás összegzése — a "Riport exportálása" gomb ezt írja ki HTML-be.

    private TestRunRecord? _lastRunRecord;

    public bool HasLastRun => _lastRunRecord is not null;

    private static readonly WebStepAction[] NoLocatorActions =
    {
        WebStepAction.RepeatTimes, WebStepAction.EndBlock,
        WebStepAction.Navigate, WebStepAction.Wait, WebStepAction.AssertUrl, WebStepAction.AssertScreenshot,
        WebStepAction.RunMacro
    };
    private static readonly WebStepAction[] NoValueActions =
    {
        WebStepAction.IfVisible, WebStepAction.IfNotVisible, WebStepAction.WhileVisible, WebStepAction.EndBlock,
        WebStepAction.Click, WebStepAction.DoubleClick, WebStepAction.RightClick, WebStepAction.Hover,
        WebStepAction.Clear, WebStepAction.WaitVisible, WebStepAction.WaitClickable,
        WebStepAction.WaitPresent, WebStepAction.WaitAbsent, WebStepAction.DragAndDrop,
        WebStepAction.AssertVisible, WebStepAction.AssertNotVisible
    };

    public string Title => "Web tesztelés";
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

    // Csak a Web platformra engedélyezett kategóriák — lásd Beállítások, Teszt-kategóriák.
    public ObservableCollection<TestCategory> AvailableCategories { get; } = new();

    private void LoadAvailableCategories()
    {
        AvailableCategories.Clear();
        foreach (var category in _categoryService.GetCategoriesForTarget(AutomationTarget.Web))
            AvailableCategories.Add(category);

        // Ha a jelenleg kiválasztott kategória már nem szerepel a listában (pl. törölték,
        // vagy még nincs kiválasztva), az első elérhetőre esünk vissza — enélkül a
        // felhasználó egy érvénytelen/üres SelectedCategoryId-vel maradna.

        if (AvailableCategories.All(c => c.Id != SelectedCategoryId))
            SelectedCategoryId = AvailableCategories.FirstOrDefault()?.Id ?? "";
    }

    partial void OnSelectedCategoryIdChanged(string value) => RunStepsCommand.NotifyCanExecuteChanged();

    public IReadOnlyList<BrowserType> AvailableBrowsers { get; } = Enum.GetValues<BrowserType>();
    public IReadOnlyList<WebStepAction> AvailableActions { get; } = Enum.GetValues<WebStepAction>();
    public IReadOnlyList<LocatorType> AvailableLocatorTypes { get; } =
        Enum.GetValues<LocatorType>().Where(t => t != LocatorType.AccessibilityId).ToList();

    [ObservableProperty]
    private BrowserType selectedBrowser = BrowserType.Chrome;

    [ObservableProperty]
    private WebStepAction newAction = WebStepAction.Navigate;

    [ObservableProperty]
    private LocatorType newLocatorType = LocatorType.Id;

    [ObservableProperty]
    private string newLocator = string.Empty;

    [ObservableProperty]
    private LocatorType newTargetLocatorType = LocatorType.Id;

    [ObservableProperty]
    private string newTargetLocator = string.Empty;

    [ObservableProperty]
    private string newValue = string.Empty;

    [ObservableProperty]
    private int newTimeoutSeconds = 10;

    // Ha a lokátor több elemre is illik (pl. egy táblázat/lista minden sorában ugyanaz
    // az Id/Name/ClassName ismétlődik), ez adja meg, hányadik találattal dolgozzon a
    // lépés — 1-alapú, EMBERI számozás (1 = első elem) — üresen az első találat.
    [ObservableProperty]
    private string newElementIndex = "";

    // Hiba esetén ennyiszer próbálja újra a lépést — lásd TestStep.RetryCount.
    [ObservableProperty]
    private int newRetryCount;

    // Várakozás a lépés sikeres lefutása után (mp) — lásd TestStep.DelayAfterSeconds.
    [ObservableProperty]
    private int newDelayAfterSeconds;

    // Várakozási stratégia az elem-interakció előtt — lásd TestStep.WaitStrategy. Új lépéseknél
    // alapból "Kattintható" (stabilabb tesztek); a régi, betöltött lépéseknél az eredeti érték marad.
    [ObservableProperty]
    private WaitStrategy newWaitStrategy = WaitStrategy.Clickable;

    // "Self-healing" tartalék lokátor — lásd TestStep.FallbackLocator.
    [ObservableProperty]
    private string newFallbackLocator = "";

    [ObservableProperty]
    private LocatorType newFallbackLocatorType = LocatorType.Id;

    // Ha be van jelölve, a lépés hibája NEM szakítja meg a futtatást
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

    // Ha be van jelölve, a lépést a futtatás átugorja — meg sem kísérli végrehajtani.
    [ObservableProperty]
    private bool newSkip;

    // A lépés saját azonosító címkéje — automatikusan generált, felülírható.
    [ObservableProperty]
    private string newLabel = "";

    // Siker esetén ugrás célja (másik lépés Label-je) — üresen a normál, következő lépés jön.
    [ObservableProperty]
    private string? newOnSuccessGoToLabel;

    // Hiba esetén ugrás célja (másik lépés Label-je) — üresen a ContinueOnError dönt.
    [ObservableProperty]
    private string? newOnFailureGoToLabel;

    // A lépéslistában szereplő Label-ek + egy "— következő —" opció, ugrás-célpont választáshoz a ComboBox-okban.
    public IEnumerable<string> AvailableGoToLabels =>
        new[] { "" }.Concat(Steps.Select(s => s.Step.Label).Where(l => !string.IsNullOrWhiteSpace(l)));

    [ObservableProperty]
    private bool isRunning;

    /// <summary>Igaz, ha a driver böngészőt tart nyitva (a "Böngésző bezárása" gomb láthatósága).</summary>
    [ObservableProperty]
    private bool isBrowserOpen;

    /// <summary>Igaz, amíg a Felvevő mód aktív — a felület ez alapján mutatja/rejti a
    /// "Felvétel leállítása" gombot, és pirosít egy jelző-pöttyöt.</summary>
    [ObservableProperty]
    private bool isRecording;


    // A lépéslistában kijelölt sor — sorra kattintva állítódik be (lásd WebTestView.xaml,
    // SelectStepCommand). A billentyűparancsok (Delete, Ctrl+D, Ctrl+↑/↓) ezen keresztül
    // tudják, melyik lépésre vonatkozzanak.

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

    /// <summary>Ha be van kapcsolva, a lépés kijelölésekor a böngészőben felvillan a hozzá tartozó elem.</summary>
    [ObservableProperty]
    private bool highlightOnSelect = true;

    partial void OnSelectedStepChanged(TestStepRow? value)
    {
        if (value is null || !HighlightOnSelect || IsRunning || IsRecording || !_driver.IsRunning)
            return;

        var step = value.Step;
        if (string.IsNullOrWhiteSpace(step.Locator) && string.IsNullOrWhiteSpace(step.FallbackLocator))
            return;

        _ = HighlightAsync(step);
    }

    private async Task HighlightAsync(TestStep step)
    {
        try { await _driver.HighlightStepElementAsync(step); }
        catch { /* a kiemelés csak kényelmi funkció — hiba esetén csendben kimarad */ }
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
                : await AT.Infrastructure.RunEstimator.EstimateAsync(_historyService, name, AutomationTarget.Web);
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
            progress.SetEstimate(await AT.Infrastructure.RunEstimator.EstimateAsync(_historyService, TestName + _runNameSuffix, AutomationTarget.Web));
        }
        catch
        {
            // a becslés nem kritikus
        }
    }

    /// <summary>A lefutott Navigate (oldalbetöltés) lépéseknél jelzi, ha a betöltés a korábbiaknál lényegesen lassabb.</summary>
    private async Task AnnotateSlowPageLoadsAsync()
    {
        try
        {
            var recent = AT.Infrastructure.RunEstimator.RecentRuns(await _historyService.GetAllRunsAsync(), TestName + _runNameSuffix, AutomationTarget.Web);
            foreach (var row in Steps)
            {
                if (row.Step.Action != nameof(WebStepAction.Navigate) || row.Status != TestStatus.Passed || row.Duration is not { } duration)
                    continue;

                var warning = AT.Infrastructure.SlowdownDetector.Check(recent, row.Step.Name, duration);
                if (warning is null)
                    continue;

                row.Message = string.IsNullOrEmpty(row.Message) ? warning : row.Message + " — " + warning;
                _notificationService.Show($"{row.Step.Name} — {warning}", NotificationType.Warning);
            }
        }
        catch
        {
            // a lassulás-jelzés nem kritikus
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
        var window = new AT.App.Views.ElementPickerWindow(ElementCatalog.Entries.Where(e => e.Target == AutomationTarget.Web))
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
            ? AT.App.Converters.ElementReferenceInfoConverter.Describe(NewLocator, AutomationTarget.Web, singleLine: false)
            : null;

    private void RefreshCatalogElements()
    {
        CatalogElements.Clear();
        foreach (var element in ElementCatalog.Entries.Where(e => e.Target == AutomationTarget.Web).OrderBy(e => e.FullName, StringComparer.CurrentCultureIgnoreCase))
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
    public bool IsTargetNeeded => NewAction == WebStepAction.DragAndDrop;

    private readonly int _defaultTimeoutSeconds;

    public WebTestViewModel(
        WebAutomationDriver driver,
        INotificationService notificationService,
        AT.Infrastructure.ISettingsService settingsService,
        AT.Infrastructure.ITestSuiteFileService fileService,
        AT.Infrastructure.ISavedTestsService savedTestsService,
        ITestRunHistoryService historyService,
        ITestReportService reportService,
        IScheduledTaskService scheduledTaskService,
        ISchedulerService schedulerService,
        ITestCategoryService categoryService)
    {
        _driver = driver;
        _notificationService = notificationService;
        DraftService.Instance.Register(
            AutomationTarget.Web, "Web teszt",
            () => new DraftSnapshot(TestName ?? "", TestDescription ?? "", SelectedCategoryId,
                Steps.Select(r => r.Step).ToList(), Variables.ToModels().ToList(), _currentFilePath),
            RestoreDraft);
        TestStepRow.CheckedChanged += (_, _) => RefreshStepSelectionInfo();
        Steps.CollectionChanged += (_, _) => { RefreshStepSelectionInfo(); RefreshBlockIndents(); };
        ElementCatalog.Changed += (_, _) => { RefreshCatalogElements(); RefreshCatalogReferenceInfo(); };
        RefreshCatalogElements();

        // Az "Böngésző bezárása" gomb csak nyitott böngészőnél látszik — a driver állapotát időnként ellenőrizzük.
        var browserStateTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        browserStateTimer.Tick += (_, _) => IsBrowserOpen = _driver.IsRunning;
        browserStateTimer.Start();
        _fileService = fileService;
        _savedTestsService = savedTestsService;
        _settingsService = settingsService;
        _historyService = historyService;
        _reportService = reportService;
        _scheduledTaskService = scheduledTaskService;
        _schedulerService = schedulerService;
        _categoryService = categoryService;
        _recordingTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
        _recordingTimer.Tick += async (_, _) => await PollRecordingAsync();

        Steps.CollectionChanged += (_, _) =>
        {
            RunStepsCommand.NotifyCanExecuteChanged();
            OnPropertyChanged(nameof(AvailableGoToLabels));
        };

        var defaults = settingsService.Current;
        _defaultTimeoutSeconds = defaults.DefaultTimeoutSeconds;
        NewTimeoutSeconds = _defaultTimeoutSeconds;
        if (Enum.TryParse<BrowserType>(defaults.DefaultBrowser, ignoreCase: true, out var browser))
            SelectedBrowser = browser;

        LoadAvailableCategories();
    }

    // ===================== MAKRÓ VÁLASZTÓ (csak az ehhez a modulhoz készült makrók) =====================

    public ObservableCollection<string> AvailableMacros { get; } = new();

    public bool IsMacroAction => NewAction == WebStepAction.RunMacro;
    // „Érték mentése változóba” lépés: az Érték mezőt a Capture szerkesztő tölti ki (változó, szöveg/attribútum, sor/cella, minta).
    public bool IsStoreTextAction => NewAction == WebStepAction.StoreText;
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
        var editor = new CaptureSpecEditor(new[] { "value", "href", "title", "placeholder", "class", "id", "data-id", "innerText" });
        editor.Changed += () =>
        {
            if (IsStoreTextAction)
                NewValue = editor.Spec;
        };
        return editor;
    }

    public bool IsPlainValue => !IsMacroAction;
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

        var copies = await service.CreateStepCopiesAsync(macroName, AutomationTarget.Web, existing);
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
            foreach (var macro in macros.Where(x => x.Target == AutomationTarget.Web))
                AvailableMacros.Add(macro.Name);

            SelectedMacro = AvailableMacros.FirstOrDefault(n => string.Equals(n, NewValue, StringComparison.CurrentCultureIgnoreCase));
        }
        catch (Exception)
        {
            AvailableMacros.Clear();
        }

        OnPropertyChanged(nameof(HasNoMacros));
    }

    partial void OnNewActionChanged(WebStepAction value)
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
        OnPropertyChanged(nameof(IsTargetNeeded));
    }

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

        if (IsTargetNeeded && string.IsNullOrWhiteSpace(NewTargetLocator))
        {
            _notificationService.Show("Drag&Drop-hoz a cél-lokátor is kötelező.", NotificationType.Warning);
            return;
        }

        if (NewAction == WebStepAction.Navigate && string.IsNullOrWhiteSpace(NewValue))
        {
            _notificationService.Show("Navigate lépéshez add meg az URL-t az érték mezőben.", NotificationType.Warning);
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
            Name = BuildStepName(NewAction, NewLocator ?? string.Empty, NewValue ?? string.Empty, NewTargetLocator ?? string.Empty),
            Target = AutomationTarget.Web,
            Action = NewAction.ToString(),
            Locator = NewLocator,
            LocatorType = NewLocatorType,
            TargetLocator = NewTargetLocator,
            TargetLocatorType = NewTargetLocatorType,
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

        NewAction = Enum.Parse<WebStepAction>(row.Step.Action);
        NewLocatorType = row.Step.LocatorType;
        NewLocator = row.Step.Locator ?? string.Empty;
        NewTargetLocatorType = row.Step.TargetLocatorType;
        NewTargetLocator = row.Step.TargetLocator ?? string.Empty;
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

        NewAction = WebStepAction.Navigate;
        NewLocator = string.Empty;
        NewTargetLocator = string.Empty;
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

    // "Új teszt" — teljesen letisztázza a nézetet: kiüríti a lépéslistát, a teszt
    // nevét, és megszakít egy esetleg folyamatban lévő szerkesztést. Ha már van
    // felvett lépés, előbb megerősítést kér.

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
        DraftService.Instance.MarkClean(AutomationTarget.Web);
        _notificationService.Show("Új, üres lépéssor létrehozva.", NotificationType.Info);
    }


    // Megnyitja az ütemezés-bekérő dialógust a jelenlegi lépéssorral és teszt-névvel.
    // Ha a felhasználó megerősíti, elmenti az ütemezett feladatot és újraszámítja a
    // scheduler számára a legközelebbi esedékességet.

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
            AutomationTarget.Web,
            Steps.Select(r => r.Step).ToList(),
            SelectedBrowser);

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
            Steps.Add(new TestStepRow { Step = AT.Infrastructure.TestSuiteMapper.ToTestStep(dto, AutomationTarget.Web) });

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

    // Egy lépés áthelyezése tetszőleges pozícióra — a drag&amp;drop átrendezéshez.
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


    // "Futtatás innentől" — a kijelölt lépéstől kezdve fut le a sor vége felé, a
    // megelőző lépéseket kihagyva. Hasznos hibakereséskor, ha nem szeretnéd az egész
    // sort újra lefuttatni egyetlen lépés ellenőrzéséhez.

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

    // ===================== TÖBB BÖNGÉSZŐ EGY TESZTRE =====================

    /// <summary>Böngésző-választó jelölőnégyzetek: ha 1-nél több (vagy akár csak egy) van kijelölve, a teszt egymás
    /// után lefut a kijelölt böngészőkben, böngészőnként külön eredménnyel az Előzményekben. Ha egy sincs kijelölve,
    /// a lépés-szerkesztőben beállított böngészővel fut.</summary>
    public IReadOnlyList<BrowserChoice> BrowserChoices { get; } =
        Enum.GetValues<BrowserType>().Select(b => new BrowserChoice(b)).ToList();

    // Az Előzményekben a teszt neve mögé kerülő böngésző-jelölés (üres egybőrös futásnál).
    private string _runNameSuffix = "";

    private async Task RunStepsCoreAsync(int startIndex, int? endIndex = null)
    {
        var chosen = BrowserChoices.Where(c => c.IsSelected).Select(c => c.Browser).ToList();
        if (chosen.Count == 0)
        {
            _runNameSuffix = "";
            await RunStepsOnceAsync(startIndex, endIndex);
            return;
        }

        var original = SelectedBrowser;
        var outcomes = new List<string>();
        try
        {
            for (var i = 0; i < chosen.Count; i++)
            {
                var browser = chosen[i];

                // Böngészőváltás előtt az előző böngészőt be kell zárni, különben a driver tovább használná.
                if (i > 0)
                {
                    try { await _driver.CloseBrowserForceAsync(); } catch { /* már nincs nyitva */ }
                }

                foreach (var row in Steps)
                {
                    row.Status = TestStatus.NotRun;
                    row.Message = null;
                    row.Duration = null;
                    row.ScreenshotPath = null;
                }

                SelectedBrowser = browser;
                _runNameSuffix = $" [{browser}]";
                _notificationService.Show($"Futtatás: {browser} ({i + 1}/{chosen.Count})", NotificationType.Info);

                await RunStepsOnceAsync(startIndex, endIndex);

                outcomes.Add($"{browser}: " + (Steps.Any(s => s.Status == TestStatus.Failed) ? "hibás" : "sikeres"));

                if (_abortRequested)
                    break;
            }
        }
        finally
        {
            _runNameSuffix = "";
            SelectedBrowser = original;
        }

        if (outcomes.Count > 1)
        {
            var anyFailed = outcomes.Any(o => o.EndsWith("hibás"));
            _notificationService.Show("Több böngészős futás kész — " + string.Join(", ", outcomes),
                anyFailed ? NotificationType.Error : NotificationType.Success);
        }
    }

    private async Task RunStepsOnceAsync(int startIndex, int? endIndex = null)
    {
        if (string.IsNullOrWhiteSpace(SelectedCategoryId))
        {
            _notificationService.Show("Válassz kategóriát a teszt futtatása előtt.", NotificationType.Warning);
            return;
        }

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
        _schedulerService.SetModuleBusy(AutomationTarget.Web, true, RequestAbortFromScheduler);
        _progress = AT.App.Services.RunProgressService.Instance.Begin(TestName, AutomationTarget.Web, Steps.Count, scheduled: false);
        _ = SetRunEstimateAsync(_progress);

        RunStepsCommand.NotifyCanExecuteChanged();

        var startedAt = DateTime.Now;
        _currentRunScreenshotFolder = ResolveRunScreenshotFolder(startedAt);

        try
        {
            _driver.Browser = SelectedBrowser;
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

                var maxAttempts = row.Step.ExpectFailure ? 1 : Math.Max(1, row.Step.RetryCount + 1);
                var attempt = 0;
                string? lastErrorMessage = null;

                while (true)
                {
                    attempt++;
                    try
                    {
                        await AT.App.Services.MacroRunner.ExecuteAsync(row.Step, AutomationTarget.Web, template, s => _driver.ExecuteStepAsync(s));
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

                        if (attempt > 1)
                            _notificationService.Show($"{row.Step.Name} — sikerült a(z) {attempt}. próbálkozásra.", NotificationType.Info);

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
                        _notificationService.Show(
                            $"Lépés sikertelen: {row.Step.Name}" + (attempt > 1 ? $" ({attempt} próbálkozás után)" : ""),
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
            _notificationService.Show($"A böngésző indítása sikertelen: {ex.Message}", NotificationType.Error);
        }
        finally
        {
            IsRunning = false;
            
            RunStepsCommand.NotifyCanExecuteChanged();

            _progress?.Finish(Steps.Any(s => s.Status == TestStatus.Failed));
            RefreshStepFilterAfterRun();
            _progress = null;

            _schedulerService.SetModuleBusy(AutomationTarget.Web, false);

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

            await AnnotateSlowPageLoadsAsync();

            await SaveRunToHistoryAsync(startedAt, DateTime.Now);
            _ = RefreshEstimateAsync();
        }
    }


    // Létrehozza (ha a Beállítások szerint egyáltalán készül kép) a futtatáshoz tartozó,
    // a teszt nevét és időbélyeget tartalmazó almappát. Null-t ad vissza, ha a screenshot
    // mód "Soha" — ilyenkor sem mappa, sem kép nem jön létre.

    private string? ResolveRunScreenshotFolder(DateTime startedAt)
    {
        if (_settingsService.Current.ScreenshotCaptureMode == AT.Infrastructure.ScreenshotCaptureMode.Never)
            return null;

        var baseFolder = string.IsNullOrWhiteSpace(_settingsService.Current.ScreenshotFolderPath)
            ? Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory)
            : _settingsService.Current.ScreenshotFolderPath!;

        return ScreenshotFolderResolver.CreateRunFolder(baseFolder, TestName, startedAt);
    }

    // Összeállítja és elmenti a futtatás összegzését a közös history-tárolóba, majd riport-exportálhatóvá teszi.
    private async Task SaveRunToHistoryAsync(DateTime startedAt, DateTime finishedAt)
    {
        var record = new TestRunRecord
        {
            TestName = TestName + _runNameSuffix,
            CategoryId = SelectedCategoryId,
            Target = AutomationTarget.Web,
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

    // A legutóbbi futtatás HTML riportjának exportálása fájlba, majd megnyitása böngészőben.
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

    private bool CanRun() => !IsRunning && Steps.Count > 0 && !string.IsNullOrWhiteSpace(SelectedCategoryId);

    // A Beállításokban választott mód szerint (soha / csak hiba / minden lépés) ment képernyőképet,
    // a futtatáshoz tartozó, ResolveRunScreenshotFolder által létrehozott almappába.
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
            FileName = string.IsNullOrWhiteSpace(TestName) ? "web-lepesek.xml" : $"{TestName}.xml"
        };

        if (dialog.ShowDialog() != true)
            return;

        try
        {
            await _fileService.SaveAsync(dialog.FileName, AutomationTarget.Web, Steps.Select(r => r.Step), TestName, SelectedCategoryId, TestDescription, Variables.ToModels(), recordVersion: true);
            _currentFilePath = dialog.FileName;
            _notificationService.Show("Lépéssor elmentve.", NotificationType.Success);
            DraftService.Instance.MarkClean(AutomationTarget.Web);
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
            var file = await _fileService.LoadAsync(dialog.FileName, AutomationTarget.Web);

            Steps.Clear();
            foreach (var dto in file.Steps)
                Steps.Add(new TestStepRow { Step = AT.Infrastructure.TestSuiteMapper.ToTestStep(dto, AutomationTarget.Web) });

            TestName = file.Name ?? "";
            TestDescription = file.Description ?? "";
            Variables.Load(file.Variables.Select(AT.Infrastructure.TestSuiteMapper.ToVariable));
            _currentFilePath = dialog.FileName;

            // A fájlban mentett kategória csak akkor állítható be, ha még mindig létezik
            // és a Web platformon engedélyezett (lásd AvailableCategories) — enélkül egy
            // törölt vagy más gépen létrehozott kategória Id-ja "ragadna be" érvénytelenül.
            // LoadAvailableCategories() a jelenlegi, friss listát tölti be, majd ha a fájlból
            // betöltött CategoryId szerepel benne, azt választjuk; egyébként az alapértelmezett
            // (LoadAvailableCategories már beállított) első elérhető kategóriánál maradunk.

            LoadAvailableCategories();
            if (!string.IsNullOrWhiteSpace(file.CategoryId) && AvailableCategories.Any(c => c.Id == file.CategoryId))
                SelectedCategoryId = file.CategoryId;

            CancelEdit();
            DraftService.Instance.MarkClean(AutomationTarget.Web);
            _notificationService.Show($"{file.Steps.Count} lépés betöltve.", NotificationType.Success);
        }
        catch (Exception ex)
        {
            _notificationService.Show($"Betöltés sikertelen: {ex.Message}", NotificationType.Error);
        }
    }

    /// <summary>
    /// Felvevő mód be-/kikapcsolása. Bekapcsoláskor — ugyanúgy, mint az Elem-kereső — ha
    /// nincs aktív session, CSATLAKOZUNK egy már megnyitott (vagy egyszeri alkalommal
    /// most elindított) böngészőhöz, majd beinjektáljuk a felvevő JS-t, és elindul egy
    /// időzítő, ami 600ms-enként lekérdezi az azóta történt kattintásokat/gépeléseket, és
    /// automatikusan lépésként hozzáadja őket a listához. Kikapcsoláskor csak az
    /// időzítőt állítjuk le és a JS-oldali figyelést kapcsoljuk ki — magát a böngésző-
    /// session-t NEM zárjuk be (ugyanúgy használható utána "Futtatás"-hoz is).
    /// </summary>
    [RelayCommand]
    private async Task ToggleRecording()
    {
        if (IsRecording)
        {
            _recordingTimer.Stop();
            IsRecording = false;

            try { await _driver.StopRecordingAsync(); }
            catch { /* a böngészőt úgyis rögtön bezárjuk, egy hiba itt nem kritikus */ }

            // A felvétel leállítása egy explicit, szándékos "végeztem" döntés — ilyenkor
            // a felvételhez megnyitott böngészőnek is be kell záródnia, ne kelljen még
            // külön a "Böngésző bezárása" gombra is kattintani.
            await _driver.CloseBrowserForceAsync();

            _notificationService.Show("Felvétel leállítva, böngésző bezárva.", NotificationType.Info);
            return;
        }

        if (!_driver.IsRunning)
        {
            // IsRecording AZONNAL true-ra áll, MIELŐTT bármilyen await elindulna — enélkül,
            // ha a böngésző megnyitása pár másodpercig tart, és a felhasználó türelmetlenül
            // újra megnyomja a Ctrl+R-t/gombot, a második hívás is IsRecording==false-t
            // látna, és megint az "indítás" ágba futna (versenyhelyzet: második böngésző
            // nyílna, vagy a felvétel dupla indulna). Mivel egy async metódus teste az
            // első await-ig SZINKRON fut le, ez a sor garantáltan lefut, mielőtt bármi
            // más (pl. egy második gombnyomás) a metódusba léphetne.
            IsRecording = true;

            try
            {
                await _driver.AttachToRunningBrowserAsync();
            }
            catch (Exception ex)
            {
                IsRecording = false;
                _notificationService.Show($"Nem sikerült csatlakozni a böngészőhöz: {ex.Message}", NotificationType.Error);
                return;
            }
        }
        else
        {
            IsRecording = true;
        }

        try
        {
            await _driver.StartRecordingAsync();
        }
        catch (Exception ex)
        {
            IsRecording = false;
            _notificationService.Show($"Felvétel indítása sikertelen: {ex.Message}", NotificationType.Error);
            return;
        }

        _recordingTimer.Start();
        _notificationService.Show(
            "Felvétel elindult — böngéssz és kattints/gépelj normálisan a böngészőben, a lépések automatikusan megjelennek a listában.",
            NotificationType.Success);
    }

    /// <summary>A _recordingTimer hívja rendszeresen, amíg a felvétel aktív. Minden
    /// lekérdezett eseményből egy teljes TestStep-et épít, és hozzáadja a Steps-hez.
    /// Ha a felhasználó közben új oldalra navigált (a JS-kontextus emiatt törlődött),
    /// csendben újra beinjektáljuk a figyelőt — enélkül navigáció után a felvétel
    /// némán leállna, amit a felhasználó könnyen észre sem venne.</summary>
    private async Task PollRecordingAsync()
    {
        List<RecordedWebAction> actions;
        try
        {
            actions = await _driver.PollRecordedActionsAsync();
        }
        catch
        {
            return;
        }

        // Ha a queue üres ÉS a session még fut, megpróbáljuk újra beinjektálni a
        // figyelőt is — ez olcsó (a JS elején van egy "már fut" ellenőrzés), és
        // biztosítja, hogy egy navigáció utáni új oldalon is folytatódjon a felvétel.
        if (_driver.IsRunning)
        {
            try { await _driver.StartRecordingAsync(); }
            catch { /* ha épp navigáció közben vagyunk, a következő tick úgyis újrapróbálja */ }
        }

        foreach (var recorded in actions)
        {
            if (!Enum.TryParse<LocatorType>(recorded.LocatorType, out var locatorType))
                locatorType = LocatorType.XPath;

            if (!Enum.TryParse<WebStepAction>(recorded.Action, out var action))
                continue;

            var step = new TestStep
            {
                Id = Guid.NewGuid().ToString("N"),
                Name = BuildStepName(action, recorded.Locator, recorded.Value ?? "", recorded.TargetLocator ?? ""),
                Target = AutomationTarget.Web,
                Action = action.ToString(),
                Locator = recorded.Locator,
                LocatorType = locatorType,
                Value = recorded.Value,
                TimeoutSeconds = _defaultTimeoutSeconds,
                WaitStrategy = WaitStrategy.Clickable,
                Label = AT.Infrastructure.StepFlowResolver.GenerateNextLabel(Steps.Select(r => r.Step).ToList())
            };

            // A DragAndDrop akciónál a JS a cél-lokátort is elküldi (lásd
            // RecorderAttachScript "drop" eseménykezelője) — ezt a TestStep saját
            // TargetLocator/TargetLocatorType mezőire kell átvenni, mert a futtatáskori
            // ExecuteStepCore ebből olvassa ki a húzás célpontját, nem a Locator-ból.
            if (action == WebStepAction.DragAndDrop && !string.IsNullOrWhiteSpace(recorded.TargetLocator))
            {
                if (!Enum.TryParse<LocatorType>(recorded.TargetLocatorType, out var targetLocatorType))
                    targetLocatorType = LocatorType.XPath;

                step.TargetLocator = recorded.TargetLocator;
                step.TargetLocatorType = targetLocatorType;
            }

            AddRecordedStepRow(new TestStepRow { Step = step });
        }
    }

    [RelayCommand]
    private async Task OpenElementFinderAsync()
    {
        // Ha már fut egy session (akár egy korábbi Futtatás-tól, akár egy korábbi
        // Elem-kereső-megnyitástól), egyszerűen azt használjuk — nem indítunk/
        // csatlakozunk semmi újhoz. Ha nincs aktív session, CSATLAKOZUNK egy már
        // megnyitott (vagy egyszeri alkalommal, most elindított) böngészőhöz,
        // ahelyett hogy egy külön, kizárólag automatizálásra szánt új példányt
        // nyitnánk — lásd AttachToRunningBrowserAsync dokumentációját.
        if (!_driver.IsRunning)
        {
            try
            {
                await _driver.AttachToRunningBrowserAsync();
            }
            catch (Exception ex)
            {
                _notificationService.Show($"Nem sikerült csatlakozni a böngészőhöz: {ex.Message}", NotificationType.Error);
                return;
            }
        }

        var window = new AT.App.Views.InspectorWindow(null, _driver, AT.App.ViewModels.InspectorPlatform.Web, (type, value, matchIndex) =>
        {
            NewLocatorType = type;
            NewLocator = value;
            NewElementIndex = matchIndex?.ToString() ?? "";
            var fb = AT.App.ViewModels.InspectorWindowViewModel.LastSuggestedFallback;
            NewFallbackLocator = fb?.Value ?? "";
            if (fb is not null) NewFallbackLocatorType = fb.Type;

            var indexNote = matchIndex.HasValue ? $" (elem sorszáma: {matchIndex})" : "";
            _notificationService.Show($"Lokátor beillesztve az elem-keresőből{indexNote}." + (fb is not null ? $" Tartalék lokátor automatikusan kitöltve ({fb.Label})." : ""), NotificationType.Success);
        });

        window.Show();
    }

    [RelayCommand]
    private async Task CloseBrowserAsync()
    {
        // Ha épp fut a Felvevő, azt is le kell állítani — a böngésző bezárása után a
        // JS-oldali figyelő úgyis eltűnik, az időzítő viszont felesleges hívásokat
        // küldene egy már nem létező session-nek.
        if (IsRecording)
        {
            _recordingTimer.Stop();
            IsRecording = false;
        }

        // Szándékosan a "force" változatot hívjuk, NEM a StopAsync-et — ez a gomb egy
        // explicit, szándékos "zárd be a böngészőt" döntés a felhasználótól, ezért
        // mindig ténylegesen be kell záródnia, akkor is, ha épp egy már korábban futó
        // (nem az AT Studio által indított) böngészőhöz csatlakoztunk.
        await _driver.CloseBrowserForceAsync();
        _notificationService.Show("Böngésző bezárva.", NotificationType.Info);
    }

    // ===================== BILLENTYŰPARANCSOK =====================
    // A WebTestView.xaml.cs PreviewKeyDown-ja hívja meg ezeket, a SelectedStep-et
    // használva "a kijelölt lépés" gyanánt. A metódusok szándékosan tolerálják a
    // hiányzó kijelölést (null SelectedStep esetén egyszerűen nem csinálnak semmit).

    // Ctrl+S — a kijelölt lépéstől függetlenül mindig a teljes lépéssort menti.
    public void HandleSaveShortcut() => SaveStepsCommand.Execute(null);

    // Ctrl+O — lépéssor betöltése.
    public void HandleLoadShortcut() => LoadStepsCommand.Execute(null);

    // F5 — teljes futtatás az elejétől.
    public void HandleRunShortcut()
    {
        if (RunStepsCommand.CanExecute(null))
            RunStepsCommand.Execute(null);
    }

    // Shift+F5 — leállítás (a Web modulban ez a böngésző bezárását jelenti).
    public void HandleStopShortcut() => CloseBrowserCommand.Execute(null);

    // Delete — a kijelölt lépés törlése
    public void HandleDeleteShortcut()
    {
        if (SelectedStep is { } row)
            RemoveStepCommand.Execute(row);
    }

    // Ctrl+D — a kijelölt lépés duplikálása.
    public void HandleDuplicateShortcut()
    {
        if (SelectedStep is { } row)
            DuplicateStepCommand.Execute(row);
    }

    // Ctrl+↑ — a kijelölt lépés feljebb mozgatása.
    public void HandleMoveUpShortcut()
    {
        if (SelectedStep is { } row)
            MoveStepUpCommand.Execute(row);
    }

    // Ctrl+↓ — a kijelölt lépés lejjebb mozgatása.
    public void HandleMoveDownShortcut()
    {
        if (SelectedStep is { } row)
            MoveStepDownCommand.Execute(row);
    }

    // Esc — folyamatban lévő szerkesztés megszakítása.
    public void HandleEscapeShortcut()
    {
        if (IsEditing)
            CancelEditCommand.Execute(null);
    }

    private static string BuildStepName(WebStepAction action, string locator, string value, string targetLocator) => action switch
    {
        WebStepAction.Navigate => $"Navigálás → {value}",
        WebStepAction.Click => $"Kattintás → {locator}",
        WebStepAction.DoubleClick => $"Dupla kattintás → {locator}",
        WebStepAction.RightClick => $"Jobb-klikk → {locator}",
        WebStepAction.SendKeys => $"Szöveg beírás → {locator} → {value}",
        WebStepAction.Clear => $"Mező ürítése → {locator}",
        WebStepAction.Hover => $"Rámutatás → {locator}",
        WebStepAction.SelectByText => $"Kiválasztás szöveg alapján → {locator} → {value}",
        WebStepAction.SelectByValue => $"Kiválasztás érték alapján → {locator} → {value}",
        WebStepAction.DragAndDrop => $"Drag and Drop → {locator} ⇒ {targetLocator}",
        WebStepAction.Wait => "Várakozás",
        WebStepAction.WaitVisible => $"Várakozás láthatóra → {locator}",
        WebStepAction.WaitClickable => $"Várakozás kattinthatóra → {locator}",
        WebStepAction.WaitPresent => $"Várakozás megjelenésre → {locator}",
        WebStepAction.WaitAbsent => $"Várakozás eltűnésre → {locator}",
        WebStepAction.WaitHasText => $"Várakozás szövegre → {locator} → {value}",
        WebStepAction.WaitHasAttribute => $"Várakozás attribútumra → {locator} → {value}",
        WebStepAction.WaitHasClass => $"Várakozás class-ra → {locator} → {value}",
        WebStepAction.WaitHasValue => $"Várakozás value-ra → {locator} → {value}",
        WebStepAction.WaitHasCssValue => $"Várakozás CSS-re → {locator} → {value}",
        WebStepAction.WaitHasStyle => $"Várakozás style-ra → {locator} → {value}",
        WebStepAction.AssertText => $"Ellenőrzés: szöveg = „{value}” → {locator}",
        WebStepAction.AssertTextContains => $"Ellenőrzés: szöveg tartalmazza „{value}” → {locator}",
        WebStepAction.AssertVisible => $"Ellenőrzés: látható → {locator}",
        WebStepAction.AssertNotVisible => $"Ellenőrzés: nem látható → {locator}",
        WebStepAction.AssertNumber => $"Ellenőrzés: szám {value} → {locator}",
        WebStepAction.AssertScreenshot => $"Ellenőrzés: képernyőkép egyezik → {value}",
        WebStepAction.StoreText => $"Érték mentése: {{{{{AT.Core.Assertions.CaptureEngine.ParseName(value)}}}}} ← {locator}",
        WebStepAction.RunMacro => $"Makró futtatása → {value}",
        WebStepAction.AssertUrl => $"Ellenőrzés: URL → {value}",
        WebStepAction.IfVisible => $"Ha látszik → {locator}",
        WebStepAction.IfNotVisible => $"Ha nem látszik → {locator}",
        WebStepAction.RepeatTimes => $"Ismételd {value}×",
        WebStepAction.WhileVisible => $"Amíg látszik → {locator}",
        WebStepAction.EndBlock => "Blokk vége",
        _ => action.ToString()
    };
}

/// <summary>Egy böngésző a többböngészős futás választójában.</summary>
public sealed partial class BrowserChoice : CommunityToolkit.Mvvm.ComponentModel.ObservableObject
{
    public BrowserChoice(BrowserType browser) => Browser = browser;

    public BrowserType Browser { get; }

    public string Label => Browser.ToString();

    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty]
    private bool isSelected;
}
