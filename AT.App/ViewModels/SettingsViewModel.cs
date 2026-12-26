using AT.App.Models;
using AT.App.Services;
using AT.Core.Models;
using AT.Infrastructure;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using System.Collections.ObjectModel;

namespace AT.App.ViewModels;


// A modulok alapértelmezéseit kezeli — ez váltja ki a régi kódban hardcode-olt
// útvonalakat (pl. az APK elérési útját), és helyben, a gépeden tárolja őket.

public sealed partial class SettingsViewModel : ObservableObject
{
    private readonly ISettingsService _settingsService;
    private readonly INotificationService _notificationService;
    private readonly IThemeService _themeService;
    private readonly IEmailNotificationService _emailNotificationService;
    private readonly ITestCategoryService _categoryService;

    public string Title => "Beállítások";
    public string Description => "Alapértelmezett értékek a Web / Desktop / Mobil modulokhoz — a gépeden tárolva, nem kerülnek fel semmilyen szerverre.";

    public IReadOnlyList<string> AvailableBrowsers { get; } = new[] { "Chrome", "Firefox", "Edge" };


    // A sötét téma azonnal alkalmazódik (nem várja meg a Mentés gombot) és rögtön
    // el is mentődik — egy vizuális beállításnál ez jobb élmény, mint a "Mentés"-re
    // várakozás, hiszen a hatása amúgy is azonnal látszik.

    [ObservableProperty]
    private bool isDarkTheme;

    // Betöltés közben igaz: a UI szinkronizálása nem alkalmazza újra / menti el a témát.
    private bool _isLoadingSettings;

    partial void OnIsDarkThemeChanged(bool value)
    {
        if (_isLoadingSettings)
            return;

        _themeService.ApplyTheme(value);
        _settingsService.Current.IsDarkTheme = value;
        _ = _settingsService.SaveAsync();
    }

    [ObservableProperty]
    private string? androidSdkRoot;

    [ObservableProperty]
    private string defaultBrowser = "Chrome";

    [ObservableProperty]
    private int defaultTimeoutSeconds = 10;

    [ObservableProperty]
    private string? defaultAvdName;

    // A teszttelefon képernyőzárának PIN-kódja/jelszava — az ütemezett (felügyelet nélküli)
    // futásnál ezzel oldja fel a zárolt telefont. Üresen hagyva csak a zár nélküli/húzós
    // zárat tudja feloldani.
    [ObservableProperty]
    private string? phoneUnlockPin;

    [ObservableProperty]
    private string? defaultApkPath;

    [ObservableProperty]
    private string? defaultDesktopAppPath;

    // Videófelvétel futás közben (ffmpeg)
    [ObservableProperty]
    private VideoRecordMode videoMode = VideoRecordMode.Never;

    [ObservableProperty]
    private int videoRetentionDays = 30;

    [ObservableProperty]
    private VideoQuality videoQuality = VideoQuality.Balanced;

    public bool IsVideoQualitySmall
    {
        get => VideoQuality == VideoQuality.Small;
        set { if (value) VideoQuality = VideoQuality.Small; }
    }

    public bool IsVideoQualityBalanced
    {
        get => VideoQuality == VideoQuality.Balanced;
        set { if (value) VideoQuality = VideoQuality.Balanced; }
    }

    public bool IsVideoQualityHigh
    {
        get => VideoQuality == VideoQuality.High;
        set { if (value) VideoQuality = VideoQuality.High; }
    }

    partial void OnVideoQualityChanged(VideoQuality value)
    {
        OnPropertyChanged(nameof(IsVideoQualitySmall));
        OnPropertyChanged(nameof(IsVideoQualityBalanced));
        OnPropertyChanged(nameof(IsVideoQualityHigh));
    }

    public bool IsVideoNever
    {
        get => VideoMode == VideoRecordMode.Never;
        set { if (value) VideoMode = VideoRecordMode.Never; }
    }

    public bool IsVideoOnErrorOnly
    {
        get => VideoMode == VideoRecordMode.OnErrorOnly;
        set { if (value) VideoMode = VideoRecordMode.OnErrorOnly; }
    }

    public bool IsVideoAlways
    {
        get => VideoMode == VideoRecordMode.Always;
        set { if (value) VideoMode = VideoRecordMode.Always; }
    }

    /// <summary>A videó-részletek (mappa, ffmpeg) csak akkor szerkeszthetők, ha készül videó.</summary>
    public bool IsVideoEnabled => VideoMode != VideoRecordMode.Never;

    [ObservableProperty]
    private string? videoFolderPath;

    [ObservableProperty]
    private string? ffmpegPath;

    /// <summary>A ténylegesen használt videómappa (üres mező esetén az alapértelmezett).</summary>
    public string EffectiveVideoFolder => string.IsNullOrWhiteSpace(VideoFolderPath)
        ? System.IO.Path.Combine(HistoryFolders.DefaultRoot, "Videók")
        : VideoFolderPath.Trim();

    partial void OnVideoFolderPathChanged(string? value) => OnPropertyChanged(nameof(EffectiveVideoFolder));

    public string FfmpegStatus
        => VideoRecorder.FindFfmpeg(FfmpegPath) is { } p ? "ffmpeg megtalálva: " + p : "Az ffmpeg.exe nem található — add meg az útvonalát, vagy tedd az alkalmazás mellé.";

    partial void OnFfmpegPathChanged(string? value)
    {
        OnPropertyChanged(nameof(FfmpegStatus));
        OnPropertyChanged(nameof(IsFfmpegMissing));
    }

    public bool IsFfmpegMissing => VideoRecorder.FindFfmpeg(FfmpegPath) is null;

    /// <summary>
    /// A videófelvétel bekapcsolásakor ellenőrzi, hogy van-e ffmpeg. Ha nincs, felajánlja a letöltést és telepítést;
    /// ha a felhasználó nemet mond vagy a telepítés nem sikerül, a jelölés visszaáll.
    /// </summary>
    partial void OnVideoModeChanged(VideoRecordMode value)
    {
        OnPropertyChanged(nameof(IsVideoNever));
        OnPropertyChanged(nameof(IsVideoOnErrorOnly));
        OnPropertyChanged(nameof(IsVideoAlways));
        OnPropertyChanged(nameof(IsVideoEnabled));

        if (_isLoadingSettings || value == VideoRecordMode.Never || !IsFfmpegMissing)
            return;

        // Megerősítő ablak (az Android SDK telepítőjével azonos megjelenés); nem / sikertelen telepítés esetén a mód visszaáll.
        if (!RunFfmpegInstall(askFirst: true))
            VideoMode = VideoRecordMode.Never;
    }

    [RelayCommand]
    private void DeleteOldVideosNow()
    {
        var settings = new AppSettings
        {
            VideoFolderPath = NullIfEmpty(VideoFolderPath),
            VideoRetentionDays = VideoRetentionDays
        };

        if (VideoRetentionDays <= 0)
        {
            _notificationService.Show("A „napnál régebbi videók törlése” mező 0, ezért nem törlök semmit. Adj meg egy napszámot.", NotificationType.Warning);
            return;
        }

        var count = VideoRecorder.CleanupOld(settings);
        _notificationService.Show(
            count > 0 ? $"{count} régi videó törölve." : "Nincs törlendő, régi videó.",
            count > 0 ? NotificationType.Success : NotificationType.Info);
    }

    private bool RunFfmpegInstall(bool askFirst)
    {
        var window = new AT.App.Views.FfmpegInstallWindow(askFirst) { Owner = System.Windows.Application.Current?.MainWindow };
        var ok = window.ShowDialog() == true;

        if (ok && !string.IsNullOrEmpty(window.InstalledPath))
            FfmpegPath = window.InstalledPath;   // a telepített ffmpeg útvonala automatikusan bekerül a mezőbe

        OnPropertyChanged(nameof(FfmpegStatus));
        OnPropertyChanged(nameof(IsFfmpegMissing));
        return ok;
    }

    [RelayCommand]
    private void InstallFfmpeg() => RunFfmpegInstall(askFirst: false);

    // ---------- Böngészők és meghajtók ----------

    public ObservableCollection<BrowserSetupItem> BrowserSetups { get; } = new();

    private async Task RefreshBrowsersAsync()
    {
        var statuses = await Task.Run(() => new[]
        {
            AT.Automation.Web.BrowserType.Chrome,
            AT.Automation.Web.BrowserType.Edge,
            AT.Automation.Web.BrowserType.Firefox
        }.Select(AT.Automation.Web.BrowserDrivers.GetStatus).ToList());

        BrowserSetups.Clear();
        foreach (var status in statuses)
            BrowserSetups.Add(new BrowserSetupItem(status));
    }

    [RelayCommand]
    private async Task RefreshBrowserSetups() => await RefreshBrowsersAsync();

    [RelayCommand]
    private async Task InstallDriver(AT.Automation.Web.BrowserType browser)
    {
        var name = AT.Automation.Web.BrowserDrivers.DisplayName(browser);
        var window = new AT.App.Views.ToolInstallWindow(
            title: $"{name} meghajtó telepítése",
            heading: $"A(z) {name} meghajtójának letöltése és telepítése",
            description: $"A Web teszteléshez a(z) {name} böngészőhöz illő meghajtó kell. Letöltjük és telepítjük a saját mappádba, admin jog nélkül.",
            install: (progress, status, ct) => AT.Automation.Web.BrowserDrivers.InstallAsync(browser, progress, status, ct),
            askFirst: false)
        {
            Owner = System.Windows.Application.Current?.MainWindow
        };

        window.ShowDialog();
        await RefreshBrowsersAsync();
    }

    [RelayCommand]
    private void BrowseVideoFolder()
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog { Title = "Videómappa kiválasztása" };
        if (dialog.ShowDialog() == true)
            VideoFolderPath = dialog.FolderName;
    }

    [RelayCommand]
    private void BrowseFfmpeg()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog { Title = "ffmpeg.exe kiválasztása", Filter = "ffmpeg|ffmpeg.exe|Minden fájl|*.*" };
        if (dialog.ShowDialog() == true)
            FfmpegPath = dialog.FileName;
    }

    [RelayCommand]
    private void OpenVideoFolder()
    {
        try
        {
            var folder = EffectiveVideoFolder;
            System.IO.Directory.CreateDirectory(folder);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(folder) { UseShellExecute = true });
        }
        catch
        {
            // a mappa nem hozható létre / nem nyitható meg — a mezőben látszik az útvonal
        }
    }

    // Soha / csak hiba esetén / minden lépés után készítsen-e képernyőképet
    [ObservableProperty]
    private ScreenshotCaptureMode screenshotCaptureMode = ScreenshotCaptureMode.OnErrorOnly;

    public bool IsCaptureNever
    {
        get => ScreenshotCaptureMode == ScreenshotCaptureMode.Never;
        set { if (value) ScreenshotCaptureMode = ScreenshotCaptureMode.Never; }
    }

    public bool IsCaptureOnErrorOnly
    {
        get => ScreenshotCaptureMode == ScreenshotCaptureMode.OnErrorOnly;
        set { if (value) ScreenshotCaptureMode = ScreenshotCaptureMode.OnErrorOnly; }
    }

    public bool IsCaptureAlways
    {
        get => ScreenshotCaptureMode == ScreenshotCaptureMode.Always;
        set { if (value) ScreenshotCaptureMode = ScreenshotCaptureMode.Always; }
    }

    // A mappa-mező csak akkor szerkeszthető, ha egyáltalán készül képernyőkép.
    public bool IsFolderPathEditable => ScreenshotCaptureMode != ScreenshotCaptureMode.Never;

    partial void OnScreenshotCaptureModeChanged(ScreenshotCaptureMode value)
    {
        OnPropertyChanged(nameof(IsCaptureNever));
        OnPropertyChanged(nameof(IsCaptureOnErrorOnly));
        OnPropertyChanged(nameof(IsCaptureAlways));
        OnPropertyChanged(nameof(IsFolderPathEditable));
    }

    // Ha üres, a képernyőképek az Asztalra kerülnek.
    [ObservableProperty]
    private string? screenshotFolderPath;

    // Ha üres, a mentett tesztek (XML) az Asztalon lévő "Test" mappába kerülnek
    [ObservableProperty]
    private string? savedTestsFolderPath;

    // Ha üres, a makrók a mentett tesztek mappájának "Makrók" almappájába kerülnek
    [ObservableProperty]
    private string? macrosFolderPath;

    // Ha üres, az Elemtár a mentett tesztek mappájának "Elemtár" almappájába kerül
    [ObservableProperty]
    private string? elementCatalogFolderPath;

    // Ha üresek, az alapértelmezett (Dokumentumok\AT Studio) "runs" / "reports" / "categories" / "schedules" almappáját használja
    [ObservableProperty]
    private string? runsFolderPath;

    [ObservableProperty]
    private string? reportsFolderPath;

    [ObservableProperty]
    private string? categoriesFolderPath;

    [ObservableProperty]
    private string? schedulesFolderPath;

    // ===== A ténylegesen használt mappák (a mező üres értékénél látszik, hová kerül az adat) =====

    private static string DesktopPath => Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
    private static string Pick(string? configured, string fallback) => string.IsNullOrWhiteSpace(configured) ? fallback : configured;

    private static string HistoryRootEffective => HistoryFolders.DefaultRoot;
    private string SavedTestsEffective => Pick(SavedTestsFolderPath, System.IO.Path.Combine(DesktopPath, "Test"));

    public string RunsEffectivePath => Pick(RunsFolderPath, System.IO.Path.Combine(HistoryRootEffective, "runs"));
    public string ReportsEffectivePath => Pick(ReportsFolderPath, System.IO.Path.Combine(HistoryRootEffective, "reports"));
    public string CategoriesEffectivePath => Pick(CategoriesFolderPath, System.IO.Path.Combine(HistoryRootEffective, "categories"));
    public string SchedulesEffectivePath => Pick(SchedulesFolderPath, System.IO.Path.Combine(HistoryRootEffective, "schedules"));
    public string SavedTestsEffectivePath => SavedTestsEffective;
    public string MacrosEffectivePath => Pick(MacrosFolderPath, System.IO.Path.Combine(SavedTestsEffective, "Makrók"));
    public string ElementCatalogEffectivePath => Pick(ElementCatalogFolderPath, System.IO.Path.Combine(SavedTestsEffective, "Elemtár"));

    private void RaiseFolderPreviews()
    {
        OnPropertyChanged(nameof(RunsEffectivePath));
        OnPropertyChanged(nameof(ReportsEffectivePath));
        OnPropertyChanged(nameof(CategoriesEffectivePath));
        OnPropertyChanged(nameof(SchedulesEffectivePath));
        OnPropertyChanged(nameof(SavedTestsEffectivePath));
        OnPropertyChanged(nameof(MacrosEffectivePath));
        OnPropertyChanged(nameof(ElementCatalogEffectivePath));
    }

    partial void OnRunsFolderPathChanged(string? value) => RaiseFolderPreviews();
    partial void OnReportsFolderPathChanged(string? value) => RaiseFolderPreviews();
    partial void OnCategoriesFolderPathChanged(string? value) => RaiseFolderPreviews();
    partial void OnSchedulesFolderPathChanged(string? value) => RaiseFolderPreviews();
    partial void OnSavedTestsFolderPathChanged(string? value) => RaiseFolderPreviews();
    partial void OnMacrosFolderPathChanged(string? value) => RaiseFolderPreviews();
    partial void OnElementCatalogFolderPathChanged(string? value) => RaiseFolderPreviews();

    // Futás közben a főablak a tálcára kerül, és a jobb alsó sarokban kis futásablak jelenik meg
    [ObservableProperty]
    private bool showRunOverlay = true;

    // ===================== RIPORT-EMAIL (ütemezett futtatás után) =====================

    // Ha be van kapcsolva, egy ütemezett (automatikus) futtatás után riport-emailt küld
    // (hogy mikor, azt az EmailSendMode dönti el). Kézi futtatás után nem küld.
    [ObservableProperty]
    private bool emailNotificationsEnabled;

    // Csak akkor szerkeszthetők az SMTP-mezők, ha az email-küldés be van kapcsolva —
    // enélkül a kikapcsolt állapotban is aktívnak tűnnének a mezők, ami félrevezető lenne.
    public bool AreEmailFieldsEditable => EmailNotificationsEnabled;

    partial void OnEmailNotificationsEnabledChanged(bool value) => OnPropertyChanged(nameof(AreEmailFieldsEditable));

    // Mikor küldjön emailt: csak hibánál / mindig / csak sikeres futásnál.
    [ObservableProperty]
    private EmailSendMode emailSendMode = EmailSendMode.OnFailureOnly;

    public bool IsEmailOnFailureOnly
    {
        get => EmailSendMode == EmailSendMode.OnFailureOnly;
        set { if (value) EmailSendMode = EmailSendMode.OnFailureOnly; }
    }

    public bool IsEmailAlways
    {
        get => EmailSendMode == EmailSendMode.Always;
        set { if (value) EmailSendMode = EmailSendMode.Always; }
    }

    public bool IsEmailOnSuccessOnly
    {
        get => EmailSendMode == EmailSendMode.OnSuccessOnly;
        set { if (value) EmailSendMode = EmailSendMode.OnSuccessOnly; }
    }

    partial void OnEmailSendModeChanged(EmailSendMode value)
    {
        OnPropertyChanged(nameof(IsEmailOnFailureOnly));
        OnPropertyChanged(nameof(IsEmailAlways));
        OnPropertyChanged(nameof(IsEmailOnSuccessOnly));
    }

    [ObservableProperty]
    private string? smtpHost;

    [ObservableProperty]
    private int smtpPort = 587;

    [ObservableProperty]
    private string? smtpUsername;

    [ObservableProperty]
    private string? smtpPassword;

    [ObservableProperty]
    private bool smtpUseSsl = true;

    [ObservableProperty]
    private string? emailFrom;

    // Vesszővel/pontosvesszővel/soronként elválasztott címzett-lista, pl. "a@x.hu, b@y.hu".
    [ObservableProperty]
    private string? emailRecipients;

    // ===================== TESZT-KATEGÓRIÁK =====================

    // A meglévő kategóriák listája — mindegyik sor saját platform-checkboxokkal
    // (Web/Desktop/Mobil), amiket közvetlenül szerkesztve azonnal menti a változást.
    public ObservableCollection<CategoryRow> Categories { get; } = new();

    public bool HasCategories => Categories.Count > 0;

    [ObservableProperty]
    private string newCategoryName = "";

    [ObservableProperty]
    private bool newCategoryIsWeb;

    [ObservableProperty]
    private bool newCategoryIsDesktop;

    [ObservableProperty]
    private bool newCategoryIsMobile;

    // ---------------- Export / import (.atexport) ----------------

    private readonly ITransferService _transferService;

    [ObservableProperty]
    private bool exportTests = true;

    [ObservableProperty]
    private bool exportPacks = true;

    [ObservableProperty]
    private bool exportMacros = true;

    [RelayCommand]
    private async Task ExportDataAsync()
    {
        if (!ExportTests && !ExportPacks && !ExportMacros)
        {
            _notificationService.Show("Jelölj ki legalább egy elemtípust az exportáláshoz.", NotificationType.Warning);
            return;
        }

        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = "Exportálás",
            Filter = "AT Studio export (*.atexport)|*.atexport",
            DefaultExt = ".atexport",
            FileName = $"AT-Studio-export-{DateTime.Now:yyyyMMdd}.atexport"
        };
        if (dialog.ShowDialog() != true)
            return;

        try
        {
            var result = await _transferService.ExportAsync(dialog.FileName, new TransferOptions(ExportTests, ExportPacks, ExportMacros));
            var message = $"Exportálva: {result.Tests} teszt, {result.Packs} csomag, {result.Macros} makró, {result.Categories} kategória.";
            if (result.SecretsCleared > 0)
                message += $" {result.SecretsCleared} titkos változó értéke nem került az exportba — az importált tesztben újra meg kell adni.";
            _notificationService.Show(message, NotificationType.Success);
        }
        catch (Exception ex)
        {
            _notificationService.Show($"Az exportálás nem sikerült: {ex.Message}", NotificationType.Error);
        }
    }

    [RelayCommand]
    private async Task ImportDataAsync()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Importálás",
            Filter = "AT Studio export (*.atexport)|*.atexport|Minden fájl|*.*"
        };
        if (dialog.ShowDialog() != true)
            return;

        try
        {
            var result = await _transferService.ImportAsync(dialog.FileName);
            ReloadCategories();

            var message = $"Importálva: {result.Tests} teszt, {result.Packs} csomag, {result.Macros} makró; kategória: {result.CategoriesAdded} új, {result.CategoriesReused} már létezett.";
            if (result.Renamed > 0)
                message += $" {result.Renamed} elem nevéhez (2), (3) … jelölés került, mert már volt ilyen nevű.";
            if (result.Problems.Count > 0)
                message += $" Kihagyva: {string.Join("; ", result.Problems.Take(3))}{(result.Problems.Count > 3 ? " …" : "")}";

            _notificationService.Show(message, result.Problems.Count > 0 ? NotificationType.Warning : NotificationType.Success);
        }
        catch (Exception ex)
        {
            _notificationService.Show($"Az importálás nem sikerült: {ex.Message}", NotificationType.Error);
        }
    }

    // ---------------- Oszlopos nézet: Főkategória › Alkategória › Csoport ----------------

    public ObservableCollection<CategoryRow> MainCategories { get; } = new();
    public ObservableCollection<CategoryRow> SubCategories { get; } = new();
    public ObservableCollection<CategoryRow> GroupCategories { get; } = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelectedMain), nameof(SubColumnTitle))]
    private CategoryRow? selectedMain;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelectedSub), nameof(GroupColumnTitle))]
    private CategoryRow? selectedSub;

    [ObservableProperty]
    private CategoryRow? selectedGroup;

    [ObservableProperty]
    private string newMainName = "";

    [ObservableProperty]
    private string newSubName = "";

    [ObservableProperty]
    private string newGroupName = "";

    // Az új elem platformjai — alapból mindhárom be van jelölve, függetlenül a kijelölt kategóriától.
    [ObservableProperty] private bool newMainWeb = true;
    [ObservableProperty] private bool newMainDesktop = true;
    [ObservableProperty] private bool newMainMobile = true;
    [ObservableProperty] private bool newSubWeb = true;
    [ObservableProperty] private bool newSubDesktop = true;
    [ObservableProperty] private bool newSubMobile = true;
    [ObservableProperty] private bool newGroupWeb = true;
    [ObservableProperty] private bool newGroupDesktop = true;
    [ObservableProperty] private bool newGroupMobile = true;

    private void ApplySubDefaults()
    {
        NewSubWeb = true;
        NewSubDesktop = true;
        NewSubMobile = true;
    }

    private void ApplyGroupDefaults()
    {
        NewGroupWeb = true;
        NewGroupDesktop = true;
        NewGroupMobile = true;
    }

    private static List<AutomationTarget> ToTargets(bool web, bool desktop, bool mobile)
    {
        var list = new List<AutomationTarget>();
        if (web) list.Add(AutomationTarget.Web);
        if (desktop) list.Add(AutomationTarget.Desktop);
        if (mobile) list.Add(AutomationTarget.Android);
        return list;
    }

    public bool HasSelectedMain => SelectedMain is not null;
    public bool HasSelectedSub => SelectedSub is not null;

    public string SubColumnTitle => SelectedMain is null ? "Alkategória" : $"Alkategória · {SelectedMain.Name}";
    public string GroupColumnTitle => SelectedSub is null ? "Csoport" : $"Csoport · {SelectedSub.Name}";

    private bool _syncingColumns;

    partial void OnSelectedMainChanged(CategoryRow? value)
    {
        if (_syncingColumns) return;
        _syncingColumns = true;
        try
        {
            FillChildren(SubCategories, value);
            SelectedSub = null;
            FillChildren(GroupCategories, null);
            SelectedGroup = null;
        }
        finally { _syncingColumns = false; }
        SelectedCategory = value;
        ApplySubDefaults();
    }

    partial void OnSelectedSubChanged(CategoryRow? value)
    {
        if (_syncingColumns) return;
        _syncingColumns = true;
        try
        {
            FillChildren(GroupCategories, value);
            SelectedGroup = null;
        }
        finally { _syncingColumns = false; }
        SelectedCategory = value ?? SelectedMain;
        ApplyGroupDefaults();
    }

    partial void OnSelectedGroupChanged(CategoryRow? value)
    {
        if (_syncingColumns) return;
        SelectedCategory = value ?? SelectedSub ?? SelectedMain;
    }

    private void FillChildren(ObservableCollection<CategoryRow> target, CategoryRow? parent)
    {
        target.Clear();
        if (parent is null) return;
        foreach (var row in Categories.Where(r => r.ParentIdOrNull == parent.Id))
            target.Add(row);
    }

    /// <summary>Újraépíti a három oszlopot, és a megadott kategóriára (és annak szüleire) állítja a kijelölést.</summary>
    private void RefreshColumns(string? selectId)
    {
        var chain = new List<CategoryRow>();
        var row = selectId is null ? null : Categories.FirstOrDefault(r => r.Id == selectId);
        while (row is not null && chain.Count < 3)
        {
            chain.Insert(0, row);
            var parentId = row.ParentIdOrNull;
            row = parentId is null ? null : Categories.FirstOrDefault(r => r.Id == parentId);
        }

        _syncingColumns = true;
        try
        {
            MainCategories.Clear();
            foreach (var r in Categories.Where(r => r.Depth == 0))
                MainCategories.Add(r);

            var main = chain.ElementAtOrDefault(0);
            var sub = chain.ElementAtOrDefault(1);
            var group = chain.ElementAtOrDefault(2);

            FillChildren(SubCategories, main);
            FillChildren(GroupCategories, sub);

            SelectedMain = main;
            SelectedSub = sub;
            SelectedGroup = group;
            SelectedCategory = group ?? sub ?? main;
        }
        finally { _syncingColumns = false; }

        ApplySubDefaults();
        ApplyGroupDefaults();
    }

    [RelayCommand]
    private async Task AddMainItemAsync()
    {
        if (await AddColumnItemAsync(NewMainName, null, ToTargets(NewMainWeb, NewMainDesktop, NewMainMobile)))
        {
            NewMainName = "";
            NewMainWeb = NewMainDesktop = NewMainMobile = true;
        }
    }

    [RelayCommand]
    private async Task AddSubItemAsync()
    {
        if (SelectedMain is not null && await AddColumnItemAsync(NewSubName, SelectedMain, ToTargets(NewSubWeb, NewSubDesktop, NewSubMobile)))
        {
            NewSubName = "";
            ApplySubDefaults();
        }
    }

    [RelayCommand]
    private async Task AddGroupItemAsync()
    {
        if (SelectedSub is not null && await AddColumnItemAsync(NewGroupName, SelectedSub, ToTargets(NewGroupWeb, NewGroupDesktop, NewGroupMobile)))
        {
            NewGroupName = "";
            ApplyGroupDefaults();
        }
    }

    private async Task<bool> AddColumnItemAsync(string rawName, CategoryRow? parentRow, List<AutomationTarget> targets)
    {
        var name = rawName?.Trim() ?? "";
        if (name.Length == 0)
        {
            _notificationService.Show("Add meg a kategória nevét.", NotificationType.Warning);
            return false;
        }

        if (targets.Count == 0)
        {
            _notificationService.Show("Jelölj ki legalább egy platformot az új kategóriához.", NotificationType.Warning);
            return false;
        }

        TestCategory? parent = null;
        if (parentRow is not null)
        {
            parent = _categoryService.Categories.FirstOrDefault(c => c.Id == parentRow.Id);
            if (parent is null || parent.Depth >= TestCategory.MaxDepth)
            {
                _notificationService.Show("Ennél mélyebb szint nem hozható létre (főkategória › alkategória › csoport).", NotificationType.Warning);
                return false;
            }
        }

        if (_categoryService.Categories.Any(c => c.ParentId == parent?.Id
                && string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase)))
        {
            _notificationService.Show("Ezen a szinten már létezik ilyen nevű kategória.", NotificationType.Warning);
            return false;
        }

        var category = new TestCategory
        {
            Name = name,
            ParentId = parent?.Id,
            AllowedTargets = targets
        };
        await _categoryService.AddAsync(category);

        _selectCategoryIdAfterLoad = category.Id;
        LoadCategories();
        return true;
    }

    /// <summary>A bal oldali listában kijelölt kategória — ennek szerkesztője látszik jobb oldalon.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelectedCategory))]
    private CategoryRow? selectedCategory;

    public bool HasSelectedCategory => SelectedCategory is not null;

    // A lista újratöltése után ezt a kategóriát jelöljük ki újra (új elem létrehozása / szerkesztés után).
    private string? _selectCategoryIdAfterLoad;

    /// <summary>Az új kategória szülője ("" = főkategória).</summary>
    [ObservableProperty]
    private string newCategoryParentId = "";

    public ObservableCollection<CategoryParentOption> NewCategoryParentOptions { get; } = new();

    // Alkategória választásakor a szülő platformjait előre bejelöljük (ha még nincs semmi kijelölve).
    partial void OnNewCategoryParentIdChanged(string value)
    {
        if (string.IsNullOrEmpty(value) || NewCategoryIsWeb || NewCategoryIsDesktop || NewCategoryIsMobile)
            return;

        var parent = _categoryService.Categories.FirstOrDefault(c => c.Id == value);
        if (parent is null)
            return;

        NewCategoryIsWeb = parent.AllowedTargets.Contains(AutomationTarget.Web);
        NewCategoryIsDesktop = parent.AllowedTargets.Contains(AutomationTarget.Desktop);
        NewCategoryIsMobile = parent.AllowedTargets.Contains(AutomationTarget.Android);
    }

    /// <summary>Szülő-választó lista: "(Főkategória)" + az összes kategória teljes neve; a megadott kategória
    /// és az alkategóriái nem választhatók (ne lehessen kört csinálni).</summary>
    internal IReadOnlyList<CategoryParentOption> BuildParentOptions(string? excludeId)
    {
        var options = new List<CategoryParentOption> { new("", "(Főkategória)") };

        // Az áthelyezett kategória saját alfájának magassága: úgy kell elhelyezni, hogy a legmélyebb eleme se lépje túl a 3 szintet.
        var height = 0;
        if (excludeId is not null)
        {
            var self = _categoryService.Categories.FirstOrDefault(c => c.Id == excludeId);
            if (self is not null)
            {
                foreach (var c in _categoryService.Categories)
                    if (_categoryService.IsSameOrDescendant(c.Id, excludeId))
                        height = Math.Max(height, c.Depth - self.Depth);
            }
        }

        foreach (var category in _categoryService.Categories)
        {
            if (excludeId is not null && _categoryService.IsSameOrDescendant(category.Id, excludeId))
                continue;

            if (category.Depth + 1 + height > TestCategory.MaxDepth)
                continue;

            options.Add(new CategoryParentOption(category.Id, category.DisplayName));
        }

        return options;
    }

    internal void ReloadCategories() => LoadCategories();

    // Az összecsukott főkategóriák azonosítói — a lista újratöltésekor is megmaradnak.
    private readonly HashSet<string> _collapsedCategoryIds = new();

    internal bool IsCategoryCollapsed(string id) => _collapsedCategoryIds.Contains(id);

    internal void SetCategoryExpanded(string id, bool expanded)
    {
        if (expanded) _collapsedCategoryIds.Remove(id);
        else _collapsedCategoryIds.Add(id);

        RefreshTreeVisibility();
    }

    /// <summary>Egy sor csak akkor látszik, ha egyik felmenője sincs összecsukva.</summary>
    internal void RefreshTreeVisibility()
    {
        var byId = Categories.ToDictionary(r => r.Id);
        foreach (var row in Categories)
        {
            var visible = true;
            var parentId = row.ParentIdOrNull;
            var guard = 0;
            while (parentId is not null && guard++ < 64 && byId.TryGetValue(parentId, out var parent))
            {
                if (!parent.IsExpanded)
                {
                    visible = false;
                    break;
                }

                parentId = parent.ParentIdOrNull;
            }

            row.IsRowVisible = visible;
        }
    }

    /// <summary>Alkategória létrehozása a megadott sor alá; a szülő platformjait örökli.</summary>
    internal async Task AddSubcategoryAsync(CategoryRow parentRow)
    {
        var name = parentRow.NewChildName?.Trim() ?? "";
        if (name.Length == 0)
        {
            _notificationService.Show("Add meg az alkategória nevét.", NotificationType.Warning);
            return;
        }

        var parent = _categoryService.Categories.FirstOrDefault(c => c.Id == parentRow.Id);
        if (parent is null)
            return;

        if (_categoryService.Categories.Any(c => c.ParentId == parent.Id
                && string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase)))
        {
            _notificationService.Show("Ezen a szinten már létezik ilyen nevű kategória.", NotificationType.Warning);
            return;
        }

        var child = new TestCategory
        {
            Name = name,
            ParentId = parent.Id,
            AllowedTargets = new List<AutomationTarget>(parent.AllowedTargets)
        };
        await _categoryService.AddAsync(child);

        _collapsedCategoryIds.Remove(parent.Id);
        _selectCategoryIdAfterLoad = child.Id;
        LoadCategories();
        _notificationService.Show("Alkategória létrehozva.", NotificationType.Success);
    }

    public SettingsViewModel(
        ISettingsService settingsService,
        INotificationService notificationService,
        IThemeService themeService,
        IEmailNotificationService emailNotificationService,
        ITestCategoryService categoryService,
        ITransferService transferService)
    {
        _transferService = transferService;
        _settingsService = settingsService;
        _notificationService = notificationService;
        _themeService = themeService;
        _emailNotificationService = emailNotificationService;
        _categoryService = categoryService;

        // A régi "Előzmények gyökérmappája" beállítás átállítása (egyszeri), mielőtt a mezőket betöltjük.
        HistoryFolders.EnsureMigrated(_settingsService);

        LoadFromSettings();
        _ = RefreshBrowsersAsync();
        LoadCategories();
    }

    private void LoadCategories()
    {
        var keepSelectedId = _selectCategoryIdAfterLoad ?? SelectedCategory?.Id;
        _selectCategoryIdAfterLoad = null;

        Categories.Clear();
        foreach (var category in _categoryService.Categories)
            Categories.Add(new CategoryRow(category, this));


        NewCategoryParentOptions.Clear();
        foreach (var option in BuildParentOptions(null))
            NewCategoryParentOptions.Add(option);

        foreach (var row in Categories)
            row.ChildCount = _categoryService.Categories.Count(c => c.ParentId == row.Id);

        RefreshTreeVisibility();

        OnPropertyChanged(nameof(HasCategories));
        RefreshColumns(keepSelectedId);
    }

    [RelayCommand]
    private async Task AddCategoryAsync()
    {
        if (string.IsNullOrWhiteSpace(NewCategoryName))
        {
            _notificationService.Show("Add meg a kategória nevét.", NotificationType.Warning);
            return;
        }

        var newParentId = string.IsNullOrEmpty(NewCategoryParentId) ? null : NewCategoryParentId;
        if (_categoryService.Categories.Any(c => c.ParentId == newParentId
                && string.Equals(c.Name, NewCategoryName.Trim(), StringComparison.OrdinalIgnoreCase)))
        {
            _notificationService.Show("Ezen a szinten már létezik ilyen nevű kategória.", NotificationType.Warning);
            return;
        }

        var targets = new List<AutomationTarget>();
        if (NewCategoryIsWeb) targets.Add(AutomationTarget.Web);
        if (NewCategoryIsDesktop) targets.Add(AutomationTarget.Desktop);
        if (NewCategoryIsMobile) targets.Add(AutomationTarget.Android);

        if (targets.Count == 0)
        {
            // Alapértelmezés: minden platform; a kijelölés után a jobb oldali szerkesztőben módosítható.
            targets.AddRange(new[] { AutomationTarget.Web, AutomationTarget.Desktop, AutomationTarget.Android });
        }

        var category = new TestCategory { Name = NewCategoryName.Trim(), ParentId = newParentId, AllowedTargets = targets };
        await _categoryService.AddAsync(category);
        _selectCategoryIdAfterLoad = category.Id;
        LoadCategories();

        NewCategoryName = "";
        NewCategoryIsWeb = false;
        NewCategoryIsDesktop = false;
        NewCategoryIsMobile = false;
        NewCategoryParentId = "";

        _notificationService.Show("Kategória létrehozva.", NotificationType.Success);
    }

    // A CategoryRow hívja, amikor egy platform-checkbox vagy a név megváltozik —
    // azonnal menti a változást, nincs külön "Mentés" gomb soronként.
    internal async Task UpdateCategoryAsync(TestCategory category)
    {
        await _categoryService.UpdateAsync(category);
    }

    [RelayCommand]
    private async Task DeleteCategoryAsync(CategoryRow? row)
    {
        if (row is null)
            return;

        var confirmed = AT.App.Views.ConfirmDialog.Show(
            System.Windows.Application.Current.MainWindow,
            "Kategória törlése",
            $"Biztosan törlöd a(z) \"{row.Name}\" kategóriát? A meglévő tesztek/ütemezések, amik ezt a kategóriát használták, megtartják a hivatkozást, de az a szűrőkben \"Kategória nélkül\"-ként fog megjelenni.",
            confirmButtonText: "Törlés",
            isDestructive: true);

        if (!confirmed)
            return;

        await _categoryService.DeleteAsync(row.Id);
        LoadCategories();

        _notificationService.Show("Kategória törölve.", NotificationType.Info);
    }

    private void LoadFromSettings()
    {
        var s = _settingsService.Current;
        AndroidSdkRoot = s.AndroidSdkRoot;
        DefaultBrowser = s.DefaultBrowser;
        DefaultTimeoutSeconds = s.DefaultTimeoutSeconds;
        DefaultAvdName = s.DefaultAvdName;
        PhoneUnlockPin = s.PhoneUnlockPin;
        DefaultApkPath = s.DefaultApkPath;
        DefaultDesktopAppPath = s.DefaultDesktopAppPath;
        ScreenshotCaptureMode = s.ScreenshotCaptureMode;
        ScreenshotFolderPath = s.ScreenshotFolderPath;
        // Betöltéskor ne ugorjon fel az ffmpeg-telepítő ablak: csak a felhasználó általi bepipáláskor kell.
        var wasLoading = _isLoadingSettings;
        _isLoadingSettings = true;
        try { VideoMode = s.VideoMode; }
        finally { _isLoadingSettings = wasLoading; }
        VideoFolderPath = s.VideoFolderPath;
        VideoRetentionDays = s.VideoRetentionDays;
        VideoQuality = s.VideoQuality;
        FfmpegPath = s.FfmpegPath;
        SavedTestsFolderPath = s.SavedTestsFolderPath;
        MacrosFolderPath = s.MacrosFolderPath;
        ElementCatalogFolderPath = s.ElementCatalogFolderPath;
        RunsFolderPath = s.RunsFolderPath;
        ReportsFolderPath = s.ReportsFolderPath;
        CategoriesFolderPath = s.CategoriesFolderPath;
        SchedulesFolderPath = s.SchedulesFolderPath;
        ShowRunOverlay = s.ShowRunOverlay;

        EmailNotificationsEnabled = s.EmailNotificationsEnabled;
        EmailSendMode = s.EmailSendMode;
        SmtpHost = s.SmtpHost;
        SmtpPort = s.SmtpPort;
        SmtpUsername = s.SmtpUsername;
        SmtpPassword = s.SmtpPassword;
        SmtpUseSsl = s.SmtpUseSsl;
        EmailFrom = s.EmailFrom;
        EmailRecipients = s.EmailRecipients;

        // Az IsDarkTheme betöltésekor az OnIsDarkThemeChanged nem alkalmazza újra a témát és nem
        // menti el a beállítást (_isLoadingSettings) — ez induláskor már megtörtént
        // (lásd App.xaml.cs OnStartup), itt csak a UI-t szinkronizáljuk.

        _isLoadingSettings = true;
        try { IsDarkTheme = s.IsDarkTheme; }
        finally { _isLoadingSettings = false; }
    }

    [RelayCommand]
    private void BrowseAndroidSdkRoot()
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog { Title = "Android SDK gyökérmappa kiválasztása" };
        if (dialog.ShowDialog() == true)
            AndroidSdkRoot = dialog.FolderName;
    }

    [RelayCommand]
    private void BrowseApkPath()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Alapértelmezett APK kiválasztása",
            Filter = "Android csomag (*.apk)|*.apk|Minden fájl (*.*)|*.*"
        };
        if (dialog.ShowDialog() == true)
            DefaultApkPath = dialog.FileName;
    }

    [RelayCommand]
    private void BrowseDesktopAppPath()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Alapértelmezett alkalmazás kiválasztása",
            Filter = "Futtatható fájl (*.exe)|*.exe|Minden fájl (*.*)|*.*"
        };
        if (dialog.ShowDialog() == true)
            DefaultDesktopAppPath = dialog.FileName;
    }

    [RelayCommand]
    private void OpenBaselineManager()
        => new AT.App.Views.BaselineManagerWindow { Owner = System.Windows.Application.Current.MainWindow }.ShowDialog();

    /// <summary>Közös mappa-tallózó a "Mappák" szakaszhoz; a kulcs azt adja meg, melyik mezőt tölti ki.</summary>
    [RelayCommand]
    private void BrowseFolder(string? key)
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog { Title = "Mappa kiválasztása" };
        if (dialog.ShowDialog() != true)
            return;

        switch (key)
        {
            case "runs": RunsFolderPath = dialog.FolderName; break;
            case "reports": ReportsFolderPath = dialog.FolderName; break;
            case "categories": CategoriesFolderPath = dialog.FolderName; break;
            case "schedules": SchedulesFolderPath = dialog.FolderName; break;
            case "saved": SavedTestsFolderPath = dialog.FolderName; break;
            case "macros": MacrosFolderPath = dialog.FolderName; break;
            case "elements": ElementCatalogFolderPath = dialog.FolderName; break;
        }
    }

    /// <summary>Megnyitja a ténylegesen használt mappát a Fájlkezelőben (ha még nincs, létrehozza).</summary>
    [RelayCommand]
    private void OpenFolder(string? key)
    {
        var path = key switch
        {
            "runs" => RunsEffectivePath,
            "reports" => ReportsEffectivePath,
            "categories" => CategoriesEffectivePath,
            "schedules" => SchedulesEffectivePath,
            "saved" => SavedTestsEffectivePath,
            "macros" => MacrosEffectivePath,
            "elements" => ElementCatalogEffectivePath,
            _ => null
        };

        if (string.IsNullOrWhiteSpace(path))
            return;

        try
        {
            System.IO.Directory.CreateDirectory(path);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true });
        }
        catch
        {
            // a mappa nem hozható létre / nem nyitható meg — a felhasználó a mezőben látja az útvonalat
        }
    }

    [RelayCommand]
    private void BrowseScreenshotFolder()
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog { Title = "Képernyőkép-mentési mappa kiválasztása" };
        if (dialog.ShowDialog() == true)
            ScreenshotFolderPath = dialog.FolderName;
    }

    [RelayCommand]
    private void BrowseSavedTestsFolder()
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog { Title = "Mentett tesztek mappájának kiválasztása" };
        if (dialog.ShowDialog() == true)
            SavedTestsFolderPath = dialog.FolderName;
    }

    [RelayCommand]
    private void BrowseMacrosFolder()
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog { Title = "Makrók mappájának kiválasztása" };
        if (dialog.ShowDialog() == true)
            MacrosFolderPath = dialog.FolderName;
    }

    [RelayCommand]
    private async Task SaveAsync()
    {
        var s = _settingsService.Current;
        s.AndroidSdkRoot = NullIfEmpty(AndroidSdkRoot);
        s.DefaultBrowser = DefaultBrowser;
        s.DefaultTimeoutSeconds = Math.Max(1, DefaultTimeoutSeconds);
        s.DefaultAvdName = NullIfEmpty(DefaultAvdName);
        s.PhoneUnlockPin = NullIfEmpty(PhoneUnlockPin);
        s.DefaultApkPath = NullIfEmpty(DefaultApkPath);
        s.DefaultDesktopAppPath = NullIfEmpty(DefaultDesktopAppPath);
        s.ScreenshotCaptureMode = ScreenshotCaptureMode;
        s.ScreenshotFolderPath = NullIfEmpty(ScreenshotFolderPath);
        s.VideoMode = VideoMode;
        s.VideoRetentionDays = Math.Max(0, VideoRetentionDays);
        s.VideoQuality = VideoQuality;
        s.VideoFolderPath = NullIfEmpty(VideoFolderPath);
        s.FfmpegPath = NullIfEmpty(FfmpegPath);
        s.SavedTestsFolderPath = NullIfEmpty(SavedTestsFolderPath);
        s.MacrosFolderPath = NullIfEmpty(MacrosFolderPath);
        s.ElementCatalogFolderPath = NullIfEmpty(ElementCatalogFolderPath);
        s.RunsFolderPath = NullIfEmpty(RunsFolderPath);
        s.ReportsFolderPath = NullIfEmpty(ReportsFolderPath);
        s.CategoriesFolderPath = NullIfEmpty(CategoriesFolderPath);
        s.SchedulesFolderPath = NullIfEmpty(SchedulesFolderPath);
        s.ShowRunOverlay = ShowRunOverlay;

        s.EmailNotificationsEnabled = EmailNotificationsEnabled;
        s.EmailSendMode = EmailSendMode;
        s.SmtpHost = NullIfEmpty(SmtpHost);
        s.SmtpPort = SmtpPort <= 0 ? 587 : SmtpPort;
        s.SmtpUsername = NullIfEmpty(SmtpUsername);
        s.SmtpPassword = NullIfEmpty(SmtpPassword);
        s.SmtpUseSsl = SmtpUseSsl;
        s.EmailFrom = NullIfEmpty(EmailFrom);
        s.EmailRecipients = NullIfEmpty(EmailRecipients);

        await _settingsService.SaveAsync();
        _notificationService.Show("Beállítások mentve.", NotificationType.Success);
    }


    // A jelenleg beírt (de esetleg még nem mentett) SMTP-adatokkal próbál küldeni egy teszt
    // emailt — előbb ideiglenesen elmenti a mezőket a Settings-be, hogy az
    // EmailNotificationService (ami a Settings.Current-ből olvas) a friss értékeket lássa,
    // majd visszaküldi az eredményt toast-ként. Ha a küldés sikeres volt, a beállítások
    // (amiket úgyis menteni kellett a küldéshez) a lemezen is maradnak.

    [RelayCommand]
    private async Task SendTestEmailAsync()
    {
        if (string.IsNullOrWhiteSpace(SmtpHost) || string.IsNullOrWhiteSpace(EmailFrom) || string.IsNullOrWhiteSpace(EmailRecipients))
        {
            _notificationService.Show("Add meg az SMTP host, feladó és címzett mezőket a teszt email küldéséhez.", NotificationType.Warning);
            return;
        }

        // Elmentjük a jelenlegi mezőket, hogy az EmailNotificationService a beírt (nem  feltétlenül még "Mentés"-sel megerősített) adatokkal próbálkozzon.

        await SaveAsync();

        var success = await _emailNotificationService.SendTestEmailAsync();
        if (success)
            _notificationService.Show("Teszt email elküldve — ellenőrizd a postaládát.", NotificationType.Success);

        // Sikertelen esetben az EmailNotificationService már megjelenítette a részletes hiba-toastot.
    }

    [RelayCommand]
    private void ResetDefaults()
    {
        AndroidSdkRoot = null;
        DefaultBrowser = "Chrome";
        DefaultTimeoutSeconds = 10;
        DefaultAvdName = null;
        PhoneUnlockPin = null;
        DefaultApkPath = null;
        DefaultDesktopAppPath = null;
        ScreenshotCaptureMode = ScreenshotCaptureMode.Never;
        ScreenshotFolderPath = null;
        VideoMode = VideoRecordMode.Never;
        VideoRetentionDays = 30;
        VideoQuality = VideoQuality.Balanced;
        VideoFolderPath = null;
        FfmpegPath = null;
        SavedTestsFolderPath = null;
        MacrosFolderPath = null;
        ElementCatalogFolderPath = null;
        RunsFolderPath = null;
        ReportsFolderPath = null;
        CategoriesFolderPath = null;
        SchedulesFolderPath = null;
        ShowRunOverlay = true;
        IsDarkTheme = false;

        EmailNotificationsEnabled = false;
        EmailSendMode = EmailSendMode.OnFailureOnly;
        SmtpHost = null;
        SmtpPort = 587;
        SmtpUsername = null;
        SmtpPassword = null;
        SmtpUseSsl = true;
        EmailFrom = null;
        EmailRecipients = null;

        _notificationService.Show("Alapértelmezett értékek visszaállítva — a Mentés gombbal rögzítheted.", NotificationType.Info);
    }

    private static string? NullIfEmpty(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;
}


// UI-oldali wrapper egy TestCategory köré — a platform-checkboxok (Web/Desktop/Mobil)
// és a név közvetlen szerkesztését teszi lehetővé a listában, azonnali mentéssel (nincs
// külön "Mentés" gomb soronként, mint a fő Beállítások szekciónál). Legalább egy platform
// kiválasztva kell maradjon — ha az utolsót is levennék, a checkbox visszaáll.

public sealed partial class CategoryRow : ObservableObject
{
    private readonly TestCategory _category;
    private readonly SettingsViewModel _owner;

    public string Id => _category.Id;

    [ObservableProperty]
    private string name;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PlatformSummary))]
    private bool isWeb;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PlatformSummary))]
    private bool isDesktop;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PlatformSummary))]
    private bool isMobile;

    /// <summary>Rövid platform-összefoglaló a listához, pl. "Web · Desktop".</summary>
    public string PlatformSummary
    {
        get
        {
            var parts = new List<string>();
            if (IsWeb) parts.Add("Web");
            if (IsDesktop) parts.Add("Desktop");
            if (IsMobile) parts.Add("Mobil");
            return string.Join(" · ", parts);
        }
    }

    /// <summary>A szülő kategória azonosítója ("" = főkategória).</summary>
    [ObservableProperty]
    private string parentId;

    /// <summary>Választható szülők (önmaga és az alkategóriái nélkül).</summary>
    public IReadOnlyList<CategoryParentOption> ParentOptions { get; }

    /// <summary>Behúzás a fa-szint szerint.</summary>
    public System.Windows.Thickness Indent { get; }

    public int Depth { get; }

    public bool HasParent => Depth > 0;

    public string? ParentIdOrNull => string.IsNullOrEmpty(ParentId) ? null : ParentId;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasChildren), nameof(ChildCountText))]
    private int childCount;

    public bool HasChildren => ChildCount > 0;

    public string ChildCountText => ChildCount == 1 ? "1 alkategória" : $"{ChildCount} alkategória";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ExpanderGlyph))]
    private bool isExpanded = true;

    public string ExpanderGlyph => IsExpanded ? "▾" : "▸";

    partial void OnIsExpandedChanged(bool value) => _owner.SetCategoryExpanded(Id, value);

    [ObservableProperty]
    private bool isRowVisible = true;

    [ObservableProperty]
    private bool isMoving;

    [ObservableProperty]
    private bool isAddingChild;

    [ObservableProperty]
    private string newChildName = "";

    [RelayCommand]
    private void ToggleExpanded() => IsExpanded = !IsExpanded;

    [RelayCommand]
    private void ToggleMove() => IsMoving = !IsMoving;

    [RelayCommand]
    private void StartAddChild()
    {
        NewChildName = "";
        IsAddingChild = true;
        IsExpanded = true;
    }

    [RelayCommand]
    private void CancelAddChild() => IsAddingChild = false;

    [RelayCommand]
    private async Task ConfirmAddChildAsync() => await _owner.AddSubcategoryAsync(this);

    public CategoryRow(TestCategory category, SettingsViewModel owner)
    {
        _category = category;
        _owner = owner;

        name = category.Name;
        parentId = category.ParentId ?? "";
        ParentOptions = owner.BuildParentOptions(category.Id);
        Indent = new System.Windows.Thickness(category.Depth * 28, 0, 0, 0);
        Depth = category.Depth;
        isExpanded = !owner.IsCategoryCollapsed(category.Id);
        isWeb = category.AllowedTargets.Contains(AutomationTarget.Web);
        isDesktop = category.AllowedTargets.Contains(AutomationTarget.Desktop);
        isMobile = category.AllowedTargets.Contains(AutomationTarget.Android);
    }

    partial void OnNameChanged(string value) => _ = PersistAsync();
    partial void OnParentIdChanged(string value) => _ = MoveAsync();
    partial void OnIsWebChanged(bool value) => _ = PersistWithGuardAsync(AutomationTarget.Web, value);
    partial void OnIsDesktopChanged(bool value) => _ = PersistWithGuardAsync(AutomationTarget.Desktop, value);
    partial void OnIsMobileChanged(bool value) => _ = PersistWithGuardAsync(AutomationTarget.Android, value);

    /// <summary>Ha a felhasználó az utolsó bejelölt platformot is levenné, visszaállítja
    /// azt (legalább egy platform mindig kell maradjon), és figyelmeztet.</summary>
    private async Task PersistWithGuardAsync(AutomationTarget target, bool newValue)
    {
        var wouldHaveAnyTarget = IsWeb || IsDesktop || IsMobile;
        if (!newValue && !wouldHaveAnyTarget)
        {
            // Ez az állapot akkor állna elő, ha az utolsó platformot is kikapcsolnák —
            // visszaállítjuk, hogy legalább egy mindig aktív maradjon.
            switch (target)
            {
                case AutomationTarget.Web: IsWeb = true; break;
                case AutomationTarget.Desktop: IsDesktop = true; break;
                case AutomationTarget.Android: IsMobile = true; break;
            }
            return;
        }

        await PersistAsync();
    }

    // Szülő-váltás: mentés után az egész lista újrarendeződik (a sor új helyére kerül a fában).
    private async Task MoveAsync()
    {
        _category.ParentId = string.IsNullOrEmpty(ParentId) ? null : ParentId;
        await _owner.UpdateCategoryAsync(_category);
        _owner.ReloadCategories();
    }

    private async Task PersistAsync()
    {
        _category.Name = Name;

        var targets = new List<AutomationTarget>();
        if (IsWeb) targets.Add(AutomationTarget.Web);
        if (IsDesktop) targets.Add(AutomationTarget.Desktop);
        if (IsMobile) targets.Add(AutomationTarget.Android);
        _category.AllowedTargets = targets;

        await _owner.UpdateCategoryAsync(_category);
    }
}

/// <summary>Egy elem a kategória szülő-választó listában (Id "" = főkategória).</summary>
public sealed record CategoryParentOption(string Id, string Label)
{
    // A ComboBox kiválasztott (nem legördített) állapota a ToString()-et mutatja — csak a címke kell.
    public override string ToString() => Label;
}
