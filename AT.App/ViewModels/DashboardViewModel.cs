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

/// <summary>Egy sor az "Instabil tesztek" listában.</summary>
public sealed class DashboardFlakyItem
{
    public required string Name { get; init; }
    public required string TargetLabel { get; init; }
    public required string SummaryText { get; init; }
    public required string StepsText { get; init; }
    public required bool HasSteps { get; init; }
    public required string ScoreText { get; init; }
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

/// <summary>Egy mai ütemezett időpont az idővonalon.</summary>
public sealed class DashboardTimelineItem
{
    public required string TimeText { get; init; }
    public required string Name { get; init; }
    public required string TargetLabel { get; init; }

    /// <summary>Done | Failed | Missed | Running | Pending — a színezéshez.</summary>
    public required string Kind { get; init; }

    public required string StatusText { get; init; }
    public required string DetailText { get; init; }
    public bool IsNext { get; init; }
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
    private const int FlakyCount = 5;

    private readonly ITestRunHistoryService _historyService;
    private readonly IScheduledTaskService _scheduledTaskService;
    private readonly ITestCategoryService _categoryService;
    private readonly INavigationService _navigationService;

    public string Title => "Áttekintés";
    public string Description => $"Összesítés az elmúlt {StatsDays} nap futásairól és a közelgő ütemezésekről.";

    // Élő futások (a RunProgressService-ből) — futás közben a lista tetején jelennek meg.
    public ObservableCollection<ActiveRun> ActiveRuns => RunProgressService.Instance.ActiveRuns;
    public bool HasActiveRuns => ActiveRuns.Count > 0;

    public ObservableCollection<DashboardRunItem> RecentRuns { get; } = new();
    public ObservableCollection<DashboardScheduleItem> UpcomingSchedules { get; } = new();
    public ObservableCollection<DashboardFlakyItem> FlakyTests { get; } = new();

    // Mai ütemezések idővonala: lefutott / hibás / kimaradt / fut / vár
    public ObservableCollection<DashboardTimelineItem> TodayTimeline { get; } = new();

    [ObservableProperty]
    private bool hasTodayTimeline;

    [ObservableProperty]
    private string todaySummaryText = "";

    private IReadOnlyList<TestRunRecord> _cachedRuns = Array.Empty<TestRunRecord>();
    private System.Windows.Threading.DispatcherTimer? _timelineTimer;

    [ObservableProperty]
    private bool hasFlakyTests;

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
        ActiveRuns.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasActiveRuns));

        // Ha egy futás befejeződik, az idővonal és az összesítés újratöltődik.
        RunProgressService.Instance.Changed += (_, _) =>
        {
            if (!RunProgressService.Instance.HasActive)
                _ = LoadAsync();
        };

        // Percenként frissül az idővonal (a "vár" → "esedékes" → "kimaradt" átmenetekhez).
        _timelineTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(60) };
        _timelineTimer.Tick += (_, _) => BuildTodayTimeline();
        _timelineTimer.Start();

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
            _cachedRuns = runs;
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

            FlakyTests.Clear();
            foreach (var flaky in FlakyAnalyzer.Analyze(runs).Take(FlakyCount))
                FlakyTests.Add(ToFlakyItem(flaky));
            HasFlakyTests = FlakyTests.Count > 0;
        }
        catch
        {
            // Az áttekintés nem kritikus — olvasási hiba esetén üres marad.
            TotalRuns = PassedRuns = FailedRuns = 0;
            HasRuns = false;
            RecentRuns.Clear();
            FlakyTests.Clear();
            HasFlakyTests = false;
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

        BuildTodayTimeline();
    }

    private void BuildTodayTimeline()
    {
        var now = DateTime.Now;
        var today = now.Date;
        var endOfDay = today.AddDays(1);
        var rows = new List<(DateTime At, DashboardTimelineItem Item)>();

        foreach (var task in _scheduledTaskService.Tasks.Where(t => t.IsEnabled))
        {
            // A mai időpontok: a nap elejétől a következő éjfélig
            var occurrences = new List<DateTime>();
            var cursor = today.AddSeconds(-1);
            for (var i = 0; i < 100; i++)
            {
                var next = SchedulerService.ComputeNextRunAt(task, cursor);
                if (next >= endOfDay)
                    break;

                occurrences.Add(next);
                cursor = next;
            }

            // Óránkénti feladatnál csak a közeli időpontok (különben elnyomná a többit)
            if (task.Cadence == ScheduleCadence.Hourly)
                occurrences = occurrences.Where(o => o >= now.AddHours(-2) && o <= now.AddHours(3)).ToList();

            var isPack = !string.IsNullOrWhiteSpace(task.PackFileName);

            for (var i = 0; i < occurrences.Count; i++)
            {
                var at = occurrences[i];
                var windowEnd = i + 1 < occurrences.Count ? occurrences[i + 1] : at.AddHours(6);
                if (windowEnd > at.AddHours(6))
                    windowEnd = at.AddHours(6);

                var matches = _cachedRuns
                    .Where(r =>
                    {
                        var started = ToDateTime(r.StartedAt);
                        return started >= at.AddMinutes(-2) && started < windowEnd
                               && (isPack || string.Equals(r.TestName, task.Name, StringComparison.CurrentCultureIgnoreCase));
                    })
                    .OrderBy(r => ToDateTime(r.StartedAt))
                    .ToList();

                string kind, status, detail;

                if (matches.Count > 0)
                {
                    var failed = matches.Any(r => r.HasFailures);
                    var first = ToDateTime(matches[0].StartedAt);
                    kind = failed ? "Failed" : "Done";
                    status = failed ? "Hibás" : "Lefutott";
                    detail = isPack
                        ? $"{first:HH:mm} · {matches.Count} teszt futott" + (failed ? $", {matches.Count(r => r.HasFailures)} hibás" : "")
                        : $"{first:HH:mm} · {matches[0].PassedCount}/{matches[0].TotalSteps} lépés sikeres";
                }
                else if (at <= now && RunProgressService.Instance.RunningTopLevel.Any(r => r.SourceLabel == "Ütemezett"
                         && (r.Title == task.Name || (isPack && r.Title.StartsWith("Csomag:", StringComparison.Ordinal)))))
                {
                    kind = "Running";
                    status = "Fut";
                    detail = "Éppen fut";
                }
                else if (at <= now)
                {
                    var late = now - at;
                    if (late < TimeSpan.FromMinutes(2))
                    {
                        kind = "Pending";
                        status = "Esedékes";
                        detail = "Indulás alatt";
                    }
                    else
                    {
                        kind = "Missed";
                        status = "Nem futott le";
                        detail = "Nincs hozzá futás az előzményekben (az alkalmazás ilyenkor nem futott, vagy a modul foglalt volt)";
                    }
                }
                else
                {
                    kind = "Pending";
                    status = "Vár";
                    detail = FormatRelative(at, now);
                }

                rows.Add((at, new DashboardTimelineItem
                {
                    TimeText = at.ToString("HH:mm"),
                    Name = task.Name,
                    TargetLabel = isPack ? "Tesztcsomag · " + TargetLabel(task.Target) : TargetLabel(task.Target),
                    Kind = kind,
                    StatusText = status,
                    DetailText = detail
                }));
            }
        }

        var ordered = rows.OrderBy(r => r.At).ToList();
        var nextIndex = ordered.FindIndex(r => r.At > now && r.Item.Kind == "Pending");

        TodayTimeline.Clear();
        for (var i = 0; i < ordered.Count && i < 40; i++)
        {
            var item = ordered[i].Item;
            TodayTimeline.Add(i == nextIndex
                ? new DashboardTimelineItem
                {
                    TimeText = item.TimeText, Name = item.Name, TargetLabel = item.TargetLabel,
                    Kind = item.Kind, StatusText = "Következő", DetailText = item.DetailText, IsNext = true
                }
                : item);
        }

        HasTodayTimeline = TodayTimeline.Count > 0;

        var done = ordered.Count(r => r.Item.Kind == "Done");
        var failedCount = ordered.Count(r => r.Item.Kind == "Failed");
        var missed = ordered.Count(r => r.Item.Kind == "Missed");
        var pending = ordered.Count(r => r.Item.Kind is "Pending" or "Running");
        var parts = new List<string>();
        if (done > 0) parts.Add($"{done} lefutott");
        if (failedCount > 0) parts.Add($"{failedCount} hibás");
        if (missed > 0) parts.Add($"{missed} kimaradt");
        if (pending > 0) parts.Add($"{pending} hátra van");
        TodaySummaryText = string.Join(" · ", parts);
    }

    [RelayCommand]
    private void OpenHistory() => _navigationService.NavigateTo<HistoryViewModel>();

    [RelayCommand]
    private void OpenSchedules() => _navigationService.NavigateTo<ScheduledTasksViewModel>();

    private static DashboardFlakyItem ToFlakyItem(FlakyTestInfo t)
    {
        var parts = new List<string> { $"{t.Runs} futásból {t.Failures} hibás", $"{t.Flips}× váltott" };
        if (t.RetryRuns > 0)
            parts.Add($"{t.RetryRuns} futásban újrapróbálás kellett");

        var steps = t.Steps.Select(s => s.Failures > 0 && s.Failures < s.Observations
            ? $"{s.StepName} ({s.Failures}/{s.Observations} hibás)"
            : $"{s.StepName} ({s.RetryPasses}× újrapróbálással ment át)");

        return new DashboardFlakyItem
        {
            Name = t.Name,
            TargetLabel = TargetLabel(t.Target),
            SummaryText = string.Join(" · ", parts),
            StepsText = "Gyanús lépések: " + string.Join("; ", steps),
            HasSteps = t.Steps.Count > 0,
            ScoreText = $"{t.Score:0}"
        };
    }

    private DashboardRunItem ToRunItem(TestRunRecord r)
    {
        var category = string.IsNullOrWhiteSpace(r.CategoryId)
            ? null
            : _categoryService.Categories.FirstOrDefault(c => c.Id == r.CategoryId)?.DisplayName;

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
