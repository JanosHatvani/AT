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

    private void RaiseFolderPreviews()
    {
        OnPropertyChanged(nameof(RunsEffectivePath));
        OnPropertyChanged(nameof(ReportsEffectivePath));
        OnPropertyChanged(nameof(CategoriesEffectivePath));
        OnPropertyChanged(nameof(SchedulesEffectivePath));
        OnPropertyChanged(nameof(SavedTestsEffectivePath));
        OnPropertyChanged(nameof(MacrosEffectivePath));
    }

    partial void OnRunsFolderPathChanged(string? value) => RaiseFolderPreviews();
    partial void OnReportsFolderPathChanged(string? value) => RaiseFolderPreviews();
    partial void OnCategoriesFolderPathChanged(string? value) => RaiseFolderPreviews();
    partial void OnSchedulesFolderPathChanged(string? value) => RaiseFolderPreviews();
    partial void OnSavedTestsFolderPathChanged(string? value) => RaiseFolderPreviews();
    partial void OnMacrosFolderPathChanged(string? value) => RaiseFolderPreviews();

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

    public SettingsViewModel(
        ISettingsService settingsService,
        INotificationService notificationService,
        IThemeService themeService,
        IEmailNotificationService emailNotificationService,
        ITestCategoryService categoryService)
    {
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
        Categories.Clear();
        foreach (var category in _categoryService.Categories.OrderBy(c => c.Name))
            Categories.Add(new CategoryRow(category, this));

        OnPropertyChanged(nameof(HasCategories));
    }

    [RelayCommand]
    private async Task AddCategoryAsync()
    {
        if (string.IsNullOrWhiteSpace(NewCategoryName))
        {
            _notificationService.Show("Add meg a kategória nevét.", NotificationType.Warning);
            return;
        }

        if (_categoryService.Categories.Any(c => string.Equals(c.Name, NewCategoryName.Trim(), StringComparison.OrdinalIgnoreCase)))
        {
            _notificationService.Show("Már létezik ilyen nevű kategória.", NotificationType.Warning);
            return;
        }

        var targets = new List<AutomationTarget>();
        if (NewCategoryIsWeb) targets.Add(AutomationTarget.Web);
        if (NewCategoryIsDesktop) targets.Add(AutomationTarget.Desktop);
        if (NewCategoryIsMobile) targets.Add(AutomationTarget.Android);

        if (targets.Count == 0)
        {
            _notificationService.Show("Válassz ki legalább egy platformot a kategóriához.", NotificationType.Warning);
            return;
        }

        var category = new TestCategory { Name = NewCategoryName.Trim(), AllowedTargets = targets };
        await _categoryService.AddAsync(category);
        LoadCategories();

        NewCategoryName = "";
        NewCategoryIsWeb = false;
        NewCategoryIsDesktop = false;
        NewCategoryIsMobile = false;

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
        Categories.Remove(row);
        OnPropertyChanged(nameof(HasCategories));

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
        FfmpegPath = s.FfmpegPath;
        SavedTestsFolderPath = s.SavedTestsFolderPath;
        MacrosFolderPath = s.MacrosFolderPath;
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
        s.VideoFolderPath = NullIfEmpty(VideoFolderPath);
        s.FfmpegPath = NullIfEmpty(FfmpegPath);
        s.SavedTestsFolderPath = NullIfEmpty(SavedTestsFolderPath);
        s.MacrosFolderPath = NullIfEmpty(MacrosFolderPath);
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
        VideoFolderPath = null;
        FfmpegPath = null;
        SavedTestsFolderPath = null;
        MacrosFolderPath = null;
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
    private bool isWeb;

    [ObservableProperty]
    private bool isDesktop;

    [ObservableProperty]
    private bool isMobile;

    public CategoryRow(TestCategory category, SettingsViewModel owner)
    {
        _category = category;
        _owner = owner;

        name = category.Name;
        isWeb = category.AllowedTargets.Contains(AutomationTarget.Web);
        isDesktop = category.AllowedTargets.Contains(AutomationTarget.Desktop);
        isMobile = category.AllowedTargets.Contains(AutomationTarget.Android);
    }

    partial void OnNameChanged(string value) => _ = PersistAsync();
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
