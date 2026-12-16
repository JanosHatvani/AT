using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using AT.App.Models;
using AT.App.Services;
using AT.Automation.Web;
using AT.Core.Models;
using AT.Infrastructure;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AT.App.ViewModels;

public sealed record PackTargetOption(AutomationTarget Target, string Label);

/// <summary>Egy teszt a csomagban (kártyán és a szerkesztőben is).</summary>
public sealed partial class PackTestEntry : ObservableObject
{
    public required string FileName { get; init; }
    public required string Name { get; init; }
    public bool IsMissing { get; init; }
    public string? Problem { get; init; }

    [ObservableProperty]
    private int number;

    public string DisplayName => IsMissing ? $"{FileName} — {Problem ?? "hiányzó fájl"}" : Name;
}

/// <summary>Egy csomag kártyája.</summary>
public sealed class TestPackItem
{
    public required TestPack Pack { get; init; }
    public required string Name { get; init; }
    public string? Description { get; init; }
    public required string TargetLabel { get; init; }
    public required string OptionsText { get; init; }
    public required IReadOnlyList<PackTestEntry> Tests { get; init; }
    public string TestCountText => $"{Tests.Count} teszt";
}

/// <summary>Egy sor a legutóbbi futtatás eredményében.</summary>
public sealed class PackRunLine
{
    public required string Icon { get; init; }
    public required string Text { get; init; }
    public required string Detail { get; init; }
    public required bool IsFailure { get; init; }
}

/// <summary>
/// A "Tesztcsomagok" oldal: ugyanazon modul több mentett tesztje egy sorozatban. Itt lehet a
/// csomagokat létrehozni, szerkeszteni, törölni és kézzel futtatni; a csomagok a mentett-tesztek
/// mappa "Csomagok" almappájában, XML-ben tárolódnak.
/// </summary>
public sealed partial class TestPacksViewModel : ObservableObject
{
    private readonly ITestPackService _packService;
    private readonly ISavedTestsService _savedTestsService;
    private readonly IPackRunService _packRunService;
    private readonly ISchedulerService _schedulerService;
    private readonly IScheduledTaskService _scheduledTaskService;
    private readonly INotificationService _notificationService;

    private IReadOnlyList<SavedTestInfo> _savedTests = Array.Empty<SavedTestInfo>();
    private string? _editingFilePath;
    private bool _abortRequested;

    public string Title => "Tesztcsomagok";
    public string Description => "Több mentett teszt egy sorozatban, egymás után futtatva. A csomag egy modul (Web / Desktop / Mobil) tesztjeiből áll.";

    public IReadOnlyList<PackTargetOption> TargetOptions { get; } = new[]
    {
        new PackTargetOption(AutomationTarget.Web, "Web"),
        new PackTargetOption(AutomationTarget.Desktop, "Windows desktop"),
        new PackTargetOption(AutomationTarget.Android, "Mobil (Android)")
    };

    public IReadOnlyList<BrowserType> AvailableBrowsers { get; } = Enum.GetValues<BrowserType>();

    public ObservableCollection<TestPackItem> Items { get; } = new();
    public ObservableCollection<PackTestEntry> EditTests { get; } = new();
    public ObservableCollection<SavedTestInfo> AvailableTests { get; } = new();
    public ObservableCollection<PackRunLine> RunLines { get; } = new();

    [ObservableProperty] private string folderPath = "";
    [ObservableProperty] private string? problemsText;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsListMode))]
    private bool isEditing;

    public bool IsListMode => !IsEditing;

    // ---- szerkesztő mezők ----
    [ObservableProperty] private string editName = "";
    [ObservableProperty] private string editDescription = "";
    [ObservableProperty] private bool editContinueOnFailure = true;
    [ObservableProperty] private BrowserType editBrowser = BrowserType.Chrome;
    [ObservableProperty] private SavedTestInfo? selectedAvailableTest;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEditTargetWeb))]
    private AutomationTarget editTarget = AutomationTarget.Web;

    public bool IsEditTargetWeb => EditTarget == AutomationTarget.Web;
    public string EditorTitle => _editingFilePath is null ? "Új tesztcsomag" : "Tesztcsomag szerkesztése";

    // ---- futtatás állapota ----
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanEditOrRun))]
    [NotifyCanExecuteChangedFor(nameof(RunPackCommand))]
    private bool isRunning;

    public bool CanEditOrRun => !IsRunning;

    [ObservableProperty] private string progressText = "";
    [ObservableProperty] private string? runSummary;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEmpty))]
    private bool hasAnyPack;

    public bool IsEmpty => !HasAnyPack;
    public bool HasRunLines => RunLines.Count > 0;

    public TestPacksViewModel(
        ITestPackService packService,
        ISavedTestsService savedTestsService,
        IPackRunService packRunService,
        ISchedulerService schedulerService,
        IScheduledTaskService scheduledTaskService,
        INotificationService notificationService)
    {
        _packService = packService;
        _savedTestsService = savedTestsService;
        _packRunService = packRunService;
        _schedulerService = schedulerService;
        _scheduledTaskService = scheduledTaskService;
        _notificationService = notificationService;

        FolderPath = _packService.ResolveFolder();

        RunLines.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasRunLines));
    }

    partial void OnEditTargetChanged(AutomationTarget value)
    {
        // Modulváltáskor a más modulhoz tartozó tesztek kikerülnek a csomagból.
        var mismatching = EditTests.Where(t => !t.IsMissing && TargetOf(t.FileName) is { } target && target != value).ToList();
        foreach (var entry in mismatching)
            EditTests.Remove(entry);

        Renumber();
        RefreshAvailableTests();
    }

    // ---------------------------------------------------------------- betöltés

    [RelayCommand]
    private async Task LoadAsync()
    {
        try
        {
            FolderPath = _packService.ResolveFolder();

            var savedResult = await _savedTestsService.LoadAllAsync();
            _savedTests = savedResult.Tests;

            var packResult = await _packService.LoadAllAsync();
            ProblemsText = packResult.Problems.Count == 0
                ? null
                : "Nem olvasható csomag-fájlok:\n" + string.Join("\n", packResult.Problems);

            Items.Clear();
            foreach (var pack in packResult.Packs)
                Items.Add(ToItem(pack));

            HasAnyPack = Items.Count > 0;
            RefreshAvailableTests();
        }
        catch (Exception ex)
        {
            _notificationService.Show($"A csomagok betöltése sikertelen: {ex.Message}", NotificationType.Error);
        }
    }

    private TestPackItem ToItem(TestPack pack) => new()
    {
        Pack = pack,
        Name = pack.Name,
        Description = pack.Description,
        TargetLabel = TargetLabel(pack.Target),
        OptionsText = (pack.ContinueOnFailure ? "hiba esetén folytatódik" : "az első hibánál leáll")
                      + (pack.Target == AutomationTarget.Web && !string.IsNullOrWhiteSpace(pack.Browser) ? $" · {pack.Browser}" : ""),
        Tests = BuildEntries(pack.TestFiles)
    };

    private List<PackTestEntry> BuildEntries(IEnumerable<string> files)
    {
        var list = new List<PackTestEntry>();
        var number = 1;
        foreach (var file in files)
        {
            var info = FindSaved(file);
            list.Add(new PackTestEntry
            {
                FileName = file,
                Name = info?.Name ?? file,
                IsMissing = info is null,
                Problem = info is null ? "hiányzó vagy nem olvasható fájl" : null,
                Number = number++
            });
        }

        return list;
    }

    private SavedTestInfo? FindSaved(string fileName) =>
        _savedTests.FirstOrDefault(t => string.Equals(t.FileName, fileName, StringComparison.OrdinalIgnoreCase));

    private AutomationTarget? TargetOf(string fileName) => FindSaved(fileName)?.Target;

    private static string TargetLabel(AutomationTarget target) => target switch
    {
        AutomationTarget.Web => "Web",
        AutomationTarget.Desktop => "Windows desktop",
        AutomationTarget.Android => "Mobil (Android)",
        AutomationTarget.Ios => "Mobil (iOS)",
        _ => target.ToString()
    };

    // ---------------------------------------------------------------- szerkesztés

    [RelayCommand]
    private void NewPack()
    {
        _editingFilePath = null;
        EditName = "";
        EditDescription = "";
        EditContinueOnFailure = true;
        EditBrowser = BrowserType.Chrome;
        EditTarget = AutomationTarget.Web;
        EditTests.Clear();
        OnPropertyChanged(nameof(EditorTitle));
        RefreshAvailableTests();
        IsEditing = true;
    }

    [RelayCommand]
    private void EditPack(TestPackItem? item)
    {
        if (item is null)
            return;

        var pack = item.Pack;
        _editingFilePath = pack.FilePath;

        // A célmodult a tesztek törlése nélkül állítjuk be: előbb üres lista, aztán feltöltés.
        EditTests.Clear();
        EditName = pack.Name;
        EditDescription = pack.Description ?? "";
        EditContinueOnFailure = pack.ContinueOnFailure;
        EditTarget = pack.Target;
        if (Enum.TryParse<BrowserType>(pack.Browser, ignoreCase: true, out var browser))
            EditBrowser = browser;

        foreach (var entry in BuildEntries(pack.TestFiles))
            EditTests.Add(entry);

        OnPropertyChanged(nameof(EditorTitle));
        RefreshAvailableTests();
        IsEditing = true;
    }

    [RelayCommand]
    private void CancelEdit() => IsEditing = false;

    [RelayCommand]
    private void AddTest()
    {
        if (SelectedAvailableTest is null)
            return;

        EditTests.Add(new PackTestEntry
        {
            FileName = SelectedAvailableTest.FileName,
            Name = SelectedAvailableTest.Name,
            Number = EditTests.Count + 1
        });

        SelectedAvailableTest = null;
        RefreshAvailableTests();
    }

    [RelayCommand]
    private void RemoveTest(PackTestEntry? entry)
    {
        if (entry is null)
            return;

        EditTests.Remove(entry);
        Renumber();
        RefreshAvailableTests();
    }

    [RelayCommand]
    private void MoveUp(PackTestEntry? entry) => Move(entry, -1);

    [RelayCommand]
    private void MoveDown(PackTestEntry? entry) => Move(entry, +1);

    private void Move(PackTestEntry? entry, int delta)
    {
        if (entry is null)
            return;

        var index = EditTests.IndexOf(entry);
        var newIndex = index + delta;
        if (index < 0 || newIndex < 0 || newIndex >= EditTests.Count)
            return;

        EditTests.Move(index, newIndex);
        Renumber();
    }

    private void Renumber()
    {
        for (var i = 0; i < EditTests.Count; i++)
            EditTests[i].Number = i + 1;
    }

    // Hozzáadható: a csomag modulján lévő, még nem szereplő tesztek (egy teszt csak egyszer szerepelhet).
    private void RefreshAvailableTests()
    {
        var used = EditTests.Select(t => t.FileName).ToHashSet(StringComparer.OrdinalIgnoreCase);

        AvailableTests.Clear();
        foreach (var test in _savedTests.Where(t => t.Target == EditTarget && !used.Contains(t.FileName)).OrderBy(t => t.Name, StringComparer.CurrentCultureIgnoreCase))
            AvailableTests.Add(test);
    }

    [RelayCommand]
    private async Task SavePackAsync()
    {
        if (string.IsNullOrWhiteSpace(EditName))
        {
            _notificationService.Show("Adj nevet a csomagnak.", NotificationType.Warning);
            return;
        }

        if (EditTests.Count == 0)
        {
            _notificationService.Show("Adj hozzá legalább egy tesztet a csomaghoz.", NotificationType.Warning);
            return;
        }

        try
        {
            var oldFileName = _editingFilePath is null ? null : Path.GetFileName(_editingFilePath);

            var saved = await _packService.SaveAsync(
                _editingFilePath,
                EditName,
                EditDescription,
                EditTarget,
                EditTarget == AutomationTarget.Web ? EditBrowser.ToString() : null,
                EditContinueOnFailure,
                EditTests.Select(t => t.FileName));

            // Átnevezésnél a csomagra mutató ütemezések is kövessék az új fájlnevet és nevet.
            await UpdateSchedulesAfterSaveAsync(oldFileName, saved);

            IsEditing = false;
            await LoadAsync();
            _notificationService.Show("Tesztcsomag elmentve.", NotificationType.Success);
        }
        catch (Exception ex)
        {
            _notificationService.Show($"A csomag mentése sikertelen: {ex.Message}", NotificationType.Error);
        }
    }

    private List<ScheduledTask> SchedulesOf(string packFileName) =>
        _scheduledTaskService.Tasks
            .Where(t => string.Equals(t.PackFileName, packFileName, StringComparison.OrdinalIgnoreCase))
            .ToList();

    private async Task UpdateSchedulesAfterSaveAsync(string? oldFileName, TestPack saved)
    {
        if (string.IsNullOrWhiteSpace(oldFileName))
            return;

        var newFileName = Path.GetFileName(saved.FilePath);
        foreach (var task in SchedulesOf(oldFileName))
        {
            // Új példány ugyanazzal az Id-val (az UpdateAsync Id alapján cserél): így nem függünk
            // attól, hogy a ScheduledTask melyik tulajdonsága set vagy init.
            var updated = new ScheduledTask
            {
                Id = task.Id,
                Name = saved.Name,
                CategoryId = task.CategoryId,
                Target = saved.Target,
                Steps = task.Steps,
                Browser = saved.Browser,
                PackFileName = newFileName,
                Cadence = task.Cadence,
                Hour = task.Hour,
                Minute = task.Minute,
                DaysOfWeek = task.DaysOfWeek,
                DayOfMonth = task.DayOfMonth,
                IsEnabled = task.IsEnabled,
                LastRunAt = task.LastRunAt,
                NextRunAt = task.NextRunAt
            };

            await _scheduledTaskService.UpdateAsync(updated);
        }
    }

    [RelayCommand(CanExecute = nameof(CanEditOrRun))]
    private async Task SchedulePackAsync(TestPackItem? item)
    {
        if (item is null)
            return;

        var pack = item.Pack;
        if (pack.TestFiles.Count == 0)
        {
            _notificationService.Show("A csomag üres — adj hozzá teszteket az ütemezés előtt.", NotificationType.Warning);
            return;
        }

        var task = AT.App.Views.ScheduleTaskDialog.ShowForPack(
            Application.Current.MainWindow,
            Path.GetFileName(pack.FilePath),
            pack.Name,
            pack.Target,
            pack.Browser);

        if (task is null)
            return;

        await _scheduledTaskService.AddAsync(task);
        _schedulerService.RecalculateNextRun(task);
        await _scheduledTaskService.UpdateAsync(task);

        _notificationService.Show(
            $"Ütemezés létrehozva a(z) {pack.Name} csomaghoz. Az „Ütemezett feladatok” oldalon látod.",
            NotificationType.Success);
    }

    [RelayCommand]
    private async Task DeletePackAsync(TestPackItem? item)
    {
        if (item is null)
            return;

        var schedules = SchedulesOf(Path.GetFileName(item.Pack.FilePath));
        var scheduleNote = schedules.Count == 0
            ? ""
            : $"\n\nA csomaghoz {schedules.Count} ütemezés tartozik, ezek is törlődnek.";

        var confirmed = AT.App.Views.ConfirmDialog.Show(
            Application.Current.MainWindow,
            "Tesztcsomag törlése",
            $"Biztosan törlöd a(z) \"{item.Name}\" csomagot? A benne lévő tesztek (XML-ek) megmaradnak." + scheduleNote,
            confirmButtonText: "Törlés",
            isDestructive: true);

        if (!confirmed)
            return;

        try
        {
            foreach (var task in schedules)
                await _scheduledTaskService.DeleteAsync(task.Id);

            await _packService.DeleteAsync(item.Pack.FilePath);
            await LoadAsync();
        }
        catch (Exception ex)
        {
            _notificationService.Show($"A csomag törlése sikertelen: {ex.Message}", NotificationType.Error);
        }
    }

    // ---------------------------------------------------------------- futtatás

    private void RequestAbortFromScheduler()
    {
        _abortRequested = true;
        _notificationService.Show("A csomag futtatása megszakad az ütemezett feladat miatt — a jelenlegi teszt után leáll.", NotificationType.Warning);
    }

    [RelayCommand]
    private void StopRun()
    {
        _abortRequested = true;
        ProgressText = "Leállítás a jelenlegi teszt után…";
    }

    [RelayCommand(CanExecute = nameof(CanEditOrRun))]
    private async Task RunPackAsync(TestPackItem? item)
    {
        if (item is null || IsRunning)
            return;

        var pack = item.Pack;
        IsRunning = true;
        _abortRequested = false;
        RunLines.Clear();
        RunSummary = null;
        ProgressText = $"{pack.Name}: indítás…";

        // A modul "foglalt" jelzése: az ütemező ezt figyelembe veszi (megszakítás-kérdés / sorba állítás).
        _schedulerService.SetModuleBusy(pack.Target, true, RequestAbortFromScheduler);

        try
        {
            var progress = new Progress<PackRunProgress>(p =>
                ProgressText = $"{pack.Name}: {p.Index}/{p.Total} — {p.TestName}");

            var result = await _packRunService.RunAsync(pack, progress, () => _abortRequested, isScheduled: false);

            foreach (var r in result.Results)
            {
                RunLines.Add(new PackRunLine
                {
                    Icon = r.Outcome switch
                    {
                        PackTestOutcome.Passed => "✔",
                        PackTestOutcome.Failed => "✖",
                        _ => "–"
                    },
                    Text = r.TestName,
                    Detail = BuildDetail(r),
                    IsFailure = r.Outcome == PackTestOutcome.Failed
                });
            }

            RunSummary = $"{pack.Name}: {result.PassedCount} sikeres, {result.FailedCount} hibás, {result.SkippedCount} kihagyott"
                         + (result.WasAborted ? " (megszakítva)" : "");

            _notificationService.Show(
                result.HasFailures ? $"A(z) {pack.Name} csomag hibával futott le." : $"A(z) {pack.Name} csomag lefutott.",
                result.HasFailures ? NotificationType.Error : NotificationType.Success);
        }
        catch (Exception ex)
        {
            _notificationService.Show($"A csomag futtatása sikertelen: {ex.Message}", NotificationType.Error);
        }
        finally
        {
            _schedulerService.SetModuleBusy(pack.Target, false);
            ProgressText = "";
            IsRunning = false;
        }
    }

    private static string BuildDetail(PackTestResult r)
    {
        var parts = new List<string>();
        if (r.Duration > TimeSpan.Zero)
            parts.Add($"{r.Duration.TotalSeconds:0} mp");
        if (!string.IsNullOrWhiteSpace(r.Message))
            parts.Add(r.Message!);
        return string.Join(" · ", parts);
    }
}
