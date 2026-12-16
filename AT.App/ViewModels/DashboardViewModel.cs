using System.Collections.ObjectModel;
using System.Windows;
using AT.App.Models;
using AT.App.Services;
using AT.Core.Models;
using AT.Infrastructure;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AT.App.ViewModels;

/// <summary>Egy sor az "Utolsó futások" listában.</summary>
public sealed class DashboardRunItem
{
    public required string Name { get; init; }
    public required string TargetLabel { get; init; }
    public required string CategoryName { get; init; }
    public required string WhenText { get; init; }
    public required string ResultText { get; init; }
    public required string DurationText { get; init; }
    public required bool IsFailed { get; init; }
}

/// <summary>Egy sor a "Következő ütemezések" listában.</summary>
public sealed class DashboardScheduleItem
{
    public required string Name { get; init; }
    public required string TargetLabel { get; init; }
    public required string CadenceText { get; init; }
    public required string WhenText { get; init; }
    public required string RelativeText { get; init; }
}

/// <summary>
/// A kezdőlap: összesítés az utolsó 30 nap futásairól (sikeres/hibás arány), az utolsó
/// futások és a legközelebbi ütemezések. Minden megnyitáskor frissül (lásd MainViewModel).
/// </summary>
public sealed partial class DashboardViewModel : ObservableObject
{
    private const int StatsDays = 30;
    private const int RecentRunsCount = 8;
    private const int UpcomingCount = 6;

    private readonly ITestRunHistoryService _historyService;
    private readonly IScheduledTaskService _scheduledTaskService;
    private readonly ITestCategoryService _categoryService;
    private readonly INavigationService _navigationService;

    public string Title => "Áttekintés";
    public string Description => $"Összesítés az elmúlt {StatsDays} nap futásairól és a közelgő ütemezésekről.";

    public ObservableCollection<DashboardRunItem> RecentRuns { get; } = new();
    public ObservableCollection<DashboardScheduleItem> UpcomingSchedules { get; } = new();

    [ObservableProperty]
    private int totalRuns;

    [ObservableProperty]
    private int passedRuns;

    [ObservableProperty]
    private int failedRuns;

    [ObservableProperty]
    private string successRateText = "–";

    [ObservableProperty]
    private GridLength passedBarWidth = new(0, GridUnitType.Star);

    [ObservableProperty]
    private GridLength failedBarWidth = new(0, GridUnitType.Star);

    [ObservableProperty]
    private bool hasRuns;

    [ObservableProperty]
    private bool hasSchedules;

    public DashboardViewModel(
        ITestRunHistoryService historyService,
        IScheduledTaskService scheduledTaskService,
        ITestCategoryService categoryService,
        INavigationService navigationService)
    {
        _historyService = historyService;
        _scheduledTaskService = scheduledTaskService;
        _categoryService = categoryService;
        _navigationService = navigationService;
    }

    [RelayCommand]
    private async Task LoadAsync()
    {
        try
        {
            var runs = await _historyService.GetAllRunsAsync();
            var since = DateTime.Now.AddDays(-StatsDays);
            var recent = runs.Where(r => ToDateTime(r.StartedAt) >= since).ToList();

            TotalRuns = recent.Count;
            FailedRuns = recent.Count(r => r.HasFailures);
            PassedRuns = TotalRuns - FailedRuns;
            HasRuns = TotalRuns > 0;

            SuccessRateText = HasRuns ? $"{Math.Round(100.0 * PassedRuns / TotalRuns):0}%" : "–";
            PassedBarWidth = new GridLength(PassedRuns, GridUnitType.Star);
            FailedBarWidth = new GridLength(FailedRuns, GridUnitType.Star);

            RecentRuns.Clear();
            foreach (var r in runs.OrderByDescending(r => r.StartedAt).Take(RecentRunsCount))
                RecentRuns.Add(ToRunItem(r));
        }
        catch
        {
            // Az áttekintés nem kritikus — olvasási hiba esetén üres marad.
            TotalRuns = PassedRuns = FailedRuns = 0;
            HasRuns = false;
            RecentRuns.Clear();
        }

        var now = DateTime.Now;
        UpcomingSchedules.Clear();
        foreach (var t in _scheduledTaskService.Tasks
                     .Where(t => t.IsEnabled && t.NextRunAt.HasValue)
                     .OrderBy(t => t.NextRunAt!.Value)
                     .Take(UpcomingCount))
        {
            UpcomingSchedules.Add(new DashboardScheduleItem
            {
                Name = t.Name,
                TargetLabel = TargetLabel(t.Target),
                CadenceText = CadenceLabel(t.Cadence),
                WhenText = FormatWhen(t.NextRunAt!.Value, now),
                RelativeText = FormatRelative(t.NextRunAt!.Value, now)
            });
        }

        HasSchedules = UpcomingSchedules.Count > 0;
    }

    [RelayCommand]
    private void OpenHistory() => _navigationService.NavigateTo<HistoryViewModel>();

    [RelayCommand]
    private void OpenSchedules() => _navigationService.NavigateTo<ScheduledTasksViewModel>();

    private DashboardRunItem ToRunItem(TestRunRecord r)
    {
        var category = string.IsNullOrWhiteSpace(r.CategoryId)
            ? null
            : _categoryService.Categories.FirstOrDefault(c => c.Id == r.CategoryId)?.Name;

        var duration = r.FinishedAt - r.StartedAt;

        return new DashboardRunItem
        {
            Name = string.IsNullOrWhiteSpace(r.TestName) ? "(névtelen teszt)" : r.TestName,
            TargetLabel = TargetLabel(r.Target),
            CategoryName = category ?? "Nincs kategória",
            WhenText = FormatWhen(ToDateTime(r.StartedAt), DateTime.Now),
            ResultText = $"{r.PassedCount}/{r.TotalSteps} lépés sikeres" + (r.FailedCount > 0 ? $", {r.FailedCount} hibás" : ""),
            DurationText = duration.TotalSeconds < 60 ? $"{duration.TotalSeconds:0} mp" : $"{(int)duration.TotalMinutes} p {duration.Seconds} mp",
            IsFailed = r.HasFailures
        };
    }

    // A TestRunRecord időbélyege DateTime vagy DateTimeOffset is lehet — mindkettőt kezeljük.
    private static DateTime ToDateTime(DateTime value) => value;
    private static DateTime ToDateTime(DateTimeOffset value) => value.LocalDateTime;

    private static string TargetLabel(AutomationTarget target) => target switch
    {
        AutomationTarget.Web => "Web",
        AutomationTarget.Desktop => "Windows desktop",
        AutomationTarget.Android => "Mobil (Android)",
        AutomationTarget.Ios => "Mobil (iOS)",
        _ => target.ToString()
    };

    private static string CadenceLabel(ScheduleCadence cadence) => cadence switch
    {
        ScheduleCadence.Hourly => "Óránként",
        ScheduleCadence.Daily => "Naponta",
        ScheduleCadence.Weekly => "Hetente",
        ScheduleCadence.Monthly => "Havonta",
        _ => cadence.ToString()
    };

    private static string FormatWhen(DateTime when, DateTime now)
    {
        if (when.Date == now.Date) return $"ma {when:HH:mm}";
        if (when.Date == now.Date.AddDays(1)) return $"holnap {when:HH:mm}";
        if (when.Date == now.Date.AddDays(-1)) return $"tegnap {when:HH:mm}";
        return when.ToString("MM.dd. HH:mm");
    }

    private static string FormatRelative(DateTime when, DateTime now)
    {
        var diff = when - now;
        if (diff.TotalMinutes < 1) return "most";
        if (diff.TotalMinutes < 60) return $"{(int)diff.TotalMinutes} perc múlva";
        if (diff.TotalHours < 24) return $"{(int)diff.TotalHours} óra múlva";
        return $"{(int)diff.TotalDays} nap múlva";
    }
}