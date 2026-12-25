using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using AT.App.Models;
using AT.App.Services;
using AT.Core.Models;
using AT.Infrastructure;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AT.App.ViewModels;


// Az összes korábbi futtatás listázása (Web/Desktop/Mobil közösen) — a közös
// ITestRunHistoryService-ből olvassa be a mentett TestRunRecord-okat, és
// soronként lehetővé teszi a HTML riport exportálását. Platform + kategória szerint
// szűrhető (két ComboBox a lista felett — ugyanaz a PlatformFilter/CategoryFilterOption
// minta, mint az Ütemezett feladatok nézeten, lásd ScheduledTasksViewModel.cs).

public sealed partial class HistoryViewModel : ObservableObject
{
    private readonly ITestRunHistoryService _historyService;
    private readonly ITestReportService _reportService;
    private readonly INotificationService _notificationService;
    private readonly ITestCategoryService _categoryService;
    private readonly IStepRerunService _rerunService;

    public string Title => "Előzmények";
    public string Description => "A Web / Desktop / Mobil modulokban futtatott tesztek eredményei — soronként riport exportálható belőlük.";

    public ObservableCollection<TestRunSummaryRow> Runs { get; } = new();

    [ObservableProperty]
    private bool isLoading;

    public bool HasRuns => Runs.Count > 0;

    // ===================== PLATFORM + KATEGÓRIA SZŰRŐ =====================
    // Ugyanaz a PlatformFilter/CategoryFilterOption típus, mint a ScheduledTasksViewModel-ben
    // (AT.App.ViewModels namespace) — nem kellett duplikálni, mindkét ViewModel ugyanazt
    // az enumot/wrapper-osztályt használja.

    private List<TestRunRecord> _allRecords = new();

    public IReadOnlyList<PlatformFilter> PlatformFilterOptions { get; } = Enum.GetValues<PlatformFilter>();

    [ObservableProperty]
    private PlatformFilter selectedPlatformFilter = PlatformFilter.All;

    public ObservableCollection<CategoryFilterOption> AvailableCategoryFilters { get; } = new();

    [ObservableProperty]
    private CategoryFilterOption? selectedCategoryFilter;

    partial void OnSelectedPlatformFilterChanged(PlatformFilter value)
    {
        RebuildCategoryFilterOptions();
        ApplyFilter();
    }

    partial void OnSelectedCategoryFilterChanged(CategoryFilterOption? value) => ApplyFilter();

    private void RebuildCategoryFilterOptions()
    {
        var previousSelectionId = SelectedCategoryFilter?.CategoryId;

        AvailableCategoryFilters.Clear();
        AvailableCategoryFilters.Add(CategoryFilterOption.AllOption);

        var relevantCategories = SelectedPlatformFilter switch
        {
            PlatformFilter.Web => _categoryService.GetCategoriesForTarget(AutomationTarget.Web),
            PlatformFilter.Desktop => _categoryService.GetCategoriesForTarget(AutomationTarget.Desktop),
            PlatformFilter.Mobile => _categoryService.GetCategoriesForTarget(AutomationTarget.Android),
            _ => _categoryService.Categories
        };

        foreach (var category in relevantCategories)
            AvailableCategoryFilters.Add(new CategoryFilterOption(category.Id, category.DisplayName));

        SelectedCategoryFilter = AvailableCategoryFilters.FirstOrDefault(c => c.CategoryId == previousSelectionId)
            ?? CategoryFilterOption.AllOption;
    }

    private bool MatchesFilter(TestRunRecord record)
    {
        var platformMatches = SelectedPlatformFilter switch
        {
            PlatformFilter.Web => record.Target == AutomationTarget.Web,
            PlatformFilter.Desktop => record.Target == AutomationTarget.Desktop,
            PlatformFilter.Mobile => record.Target == AutomationTarget.Android,
            _ => true
        };

        if (!platformMatches)
            return false;

        if (SelectedCategoryFilter is null || SelectedCategoryFilter.CategoryId is null)
            return true;

        return _categoryService.IsSameOrDescendant(record.CategoryId, SelectedCategoryFilter.CategoryId);
    }

    private void ApplyFilter()
    {
        Runs.Clear();

        foreach (var record in _allRecords.Where(MatchesFilter))
        {
            var categoryLabel = _categoryService.Categories.FirstOrDefault(c => c.Id == record.CategoryId)?.DisplayName ?? "Kategória nélkül";
            var row = new TestRunSummaryRow(record, categoryLabel);
            row.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(TestRunSummaryRow.IsSelectedForCompare))
                {
                    OnPropertyChanged(nameof(CompareHint));
                    CompareSelectedCommand.NotifyCanExecuteChanged();
                }
            };
            Runs.Add(row);
        }
        OnPropertyChanged(nameof(CompareHint));
        CompareSelectedCommand.NotifyCanExecuteChanged();

        OnPropertyChanged(nameof(HasRuns));
    }

    public HistoryViewModel(
        ITestRunHistoryService historyService,
        ITestReportService reportService,
        INotificationService notificationService,
        ITestCategoryService categoryService,
        IStepRerunService rerunService)
    {
        _rerunService = rerunService;
        _historyService = historyService;
        _reportService = reportService;
        _notificationService = notificationService;
        _categoryService = categoryService;

        RebuildCategoryFilterOptions();
        _ = LoadAsync();
    }

    [RelayCommand]
    private async Task LoadAsync()
    {
        IsLoading = true;

        try
        {
            _allRecords = (await _historyService.GetAllRunsAsync()).ToList();
            ApplyFilter();
        }
        catch (Exception ex)
        {
            _notificationService.Show($"Előzmények betöltése sikertelen: {ex.Message}", NotificationType.Error);
        }
        finally
        {
            IsLoading = false;
        }
    }

    // ===================== FUTÁS-ÖSSZEHASONLÍTÁS =====================

    public string CompareHint
    {
        get
        {
            var n = Runs.Count(r => r.IsSelectedForCompare);
            return n switch
            {
                0 => "Jelölj ki két futást az összehasonlításhoz.",
                1 => "Jelölj ki még egy futást.",
                2 => "Két futás kijelölve.",
                _ => "Legfeljebb két futást lehet összehasonlítani."
            };
        }
    }

    private bool CanCompare() => Runs.Count(r => r.IsSelectedForCompare) == 2;

    [ObservableProperty]
    private bool isComparing;

    [ObservableProperty]
    private string compareHeader = "";

    [ObservableProperty]
    private string compareSummary = "";

    [ObservableProperty]
    private bool showOnlyDifferences;

    private List<CompareRow> _allCompareRows = new();

    public ObservableCollection<CompareRow> CompareRows { get; } = new();

    partial void OnShowOnlyDifferencesChanged(bool value) => RefreshCompareRows();

    private void RefreshCompareRows()
    {
        CompareRows.Clear();
        foreach (var row in _allCompareRows.Where(r => !ShowOnlyDifferences || r.IsDifferent))
            CompareRows.Add(row);
    }

    [RelayCommand(CanExecute = nameof(CanCompare))]
    private void CompareSelected()
    {
        var selected = Runs.Where(r => r.IsSelectedForCompare).OrderBy(r => r.Record.StartedAt).ToList();
        if (selected.Count != 2)
            return;

        var older = selected[0];
        var newer = selected[1];

        if (!string.Equals(older.Record.TestName, newer.Record.TestName, StringComparison.OrdinalIgnoreCase))
            _notificationService.Show("Figyelem: a két futás különböző tesztből származik — a lépéseket név szerint illesztem.", NotificationType.Warning);

        var comparison = RunComparison.Build(older.Record, newer.Record);
        _allCompareRows = comparison.Rows.ToList();
        CompareHeader = $"A: {older.TestName} · {older.StartedAtText}   ↔   B: {newer.TestName} · {newer.StartedAtText}";
        CompareSummary = comparison.Summary;
        RefreshCompareRows();
        IsComparing = true;
        _notificationService.Show("Összehasonlítás kész — az eredmény a lista fölött látható.", NotificationType.Info);
    }

    [RelayCommand]
    private void CloseCompare()
    {
        IsComparing = false;
        foreach (var r in Runs)
            r.IsSelectedForCompare = false;
    }

    // ===================== ÚJRAFUTTATÁS =====================

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanRerun))]
    private bool isRerunning;

    public bool CanRerun => !IsRerunning;

    [RelayCommand(CanExecute = nameof(CanRerun))]
    private Task RerunWholeAsync(TestRunSummaryRow? row) => RerunAsync(row, RerunMode.WholeTest);

    [RelayCommand(CanExecute = nameof(CanRerun))]
    private Task RerunFromFailedAsync(TestRunSummaryRow? row) => RerunAsync(row, RerunMode.FromFailedStep);

    [RelayCommand(CanExecute = nameof(CanRerun))]
    private Task RerunOnlyFailedAsync(TestRunSummaryRow? row) => RerunAsync(row, RerunMode.OnlyFailedStep);

    partial void OnIsRerunningChanged(bool value)
    {
        RerunWholeCommand.NotifyCanExecuteChanged();
        RerunFromFailedCommand.NotifyCanExecuteChanged();
        RerunOnlyFailedCommand.NotifyCanExecuteChanged();
    }

    private async Task RerunAsync(TestRunSummaryRow? row, RerunMode mode)
    {
        if (row is null)
            return;

        IsRerunning = true;
        _notificationService.Show($"Újrafuttatás indul: {row.TestName}", NotificationType.Info);

        try
        {
            var result = await _rerunService.RerunAsync(row.Record, mode);

            if (!result.Started)
            {
                _notificationService.Show(result.ErrorMessage ?? "Az újrafuttatás nem indult el.", NotificationType.Warning);
                return;
            }

            var record = result.Record!;
            _notificationService.Show(
                record.HasFailures
                    ? $"Az újrafuttatás hibával zárult: {record.FailedCount} hibás lépés."
                    : "Az újrafuttatás sikeres.",
                record.HasFailures ? NotificationType.Error : NotificationType.Success);

            await LoadAsync();
        }
        catch (Exception ex)
        {
            _notificationService.Show($"Az újrafuttatás sikertelen: {ex.Message}", NotificationType.Error);
        }
        finally
        {
            IsRerunning = false;
        }
    }

    [RelayCommand]
    private async Task ExportReportAsync(TestRunSummaryRow? row)
    {
        if (row is null)
            return;

        var result = await ReportExporter.ExportAsync(row.Record, _reportService, row.Record.TestName);
        if (result is not null)
            _notificationService.Show(result.Message, result.Success ? NotificationType.Success : NotificationType.Error);
    }

    [RelayCommand]
    private async Task DeleteRunAsync(TestRunSummaryRow? row)
    {
        if (row is null)
            return;

        try
        {
            await _historyService.DeleteRunAsync(row.Record.Id);
            Runs.Remove(row);
            _allRecords.RemoveAll(r => r.Id == row.Record.Id);
            OnPropertyChanged(nameof(HasRuns));
            _notificationService.Show("Előzmény törölve.", NotificationType.Info);
        }
        catch (Exception ex)
        {
            _notificationService.Show($"Törlés sikertelen: {ex.Message}", NotificationType.Error);
        }
    }
}

// UI-oldali wrapper egy TestRunRecord köré, olvasható, előfeldolgozott mezőkkel a listához
public sealed partial class TestRunSummaryRow : ObservableObject
{
    [ObservableProperty]
    private bool isSelectedForCompare;

    public TestRunRecord Record { get; }

    // Előre feloldott kategória-név (a TestCategory.Id alapján).
    public string CategoryLabel { get; }

    public TestRunSummaryRow(TestRunRecord record, string categoryLabel)
    {
        Record = record;
        CategoryLabel = categoryLabel;
    }

    public string TestName => string.IsNullOrWhiteSpace(Record.TestName) ? "Névtelen teszt" : Record.TestName;

    public string TargetLabel => Record.Target switch
    {
        AutomationTarget.Web => "Web",
        AutomationTarget.Desktop => "Windows desktop",
        AutomationTarget.Android => "Mobil (Android)",
        _ => Record.Target.ToString()
    };

    public string StartedAtText => Record.StartedAt.ToString("yyyy.MM.dd. HH:mm:ss");

    public string SummaryText => $"{Record.PassedCount}/{Record.TotalSteps} sikeres";

    public bool HasFailures => Record.HasFailures;

    public string DurationText => Record.TotalDuration.TotalMinutes >= 1
        ? $"{(int)Record.TotalDuration.TotalMinutes} perc {Record.TotalDuration.Seconds} mp"
        : $"{Record.TotalDuration.TotalSeconds:0.00} mp";
}
