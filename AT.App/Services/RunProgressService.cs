using System.Collections.ObjectModel;
using System.Windows;
using AT.Core.Models;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AT.App.Services;

/// <summary>Egy éppen futó (vagy az imént befejeződött) teszt/csomag élő állapota.</summary>
public sealed partial class ActiveRun : ObservableObject
{
    public ActiveRun(string title, string targetLabel, string sourceLabel, int totalSteps)
    {
        Title = title;
        TargetLabel = targetLabel;
        SourceLabel = sourceLabel;
        StartedAt = DateTime.Now;
        this.totalSteps = totalSteps;
    }

    public string Title { get; }

    /// <summary>Csomag belsejében futó teszt esetén a csomag futása (a kis futásablak csak a legfelső szintet mutatja).</summary>
    public ActiveRun? Parent { get; internal set; }
    public string TargetLabel { get; }
    public string SourceLabel { get; }
    public DateTime StartedAt { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Percent))]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    [NotifyPropertyChangedFor(nameof(StepNumberText))]
    private int totalSteps;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Percent))]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    [NotifyPropertyChangedFor(nameof(StepNumberText))]
    private int completedSteps;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    [NotifyPropertyChangedFor(nameof(HasFailedSteps))]
    [NotifyPropertyChangedFor(nameof(FailedText))]
    private int failedSteps;

    [ObservableProperty]
    private string currentStepName = "";

    /// <summary>A korábbi futásokból becsült teljes futásidő (null, ha nincs becslés).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RemainingText))]
    private TimeSpan? estimatedTotal;

    /// <summary>"kb. 8 mp van hátra" — a becsült időből; üres, ha nincs becslés vagy a futás véget ért.</summary>
    public string RemainingText
    {
        get
        {
            if (IsFinished || EstimatedTotal is not { } estimate)
                return "";

            var remaining = estimate - (DateTime.Now - StartedAt);
            return remaining > TimeSpan.Zero
                ? $"kb. {AT.Infrastructure.RunEstimator.Format(remaining)} van hátra"
                : "a szokásosnál tovább tart";
        }
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Percent))]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    [NotifyPropertyChangedFor(nameof(CanStop))]
    [NotifyPropertyChangedFor(nameof(StepNumberText))]
    private bool isFinished;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    [NotifyPropertyChangedFor(nameof(HasFailedSteps))]
    private bool hasFailures;

    public bool HasFailedSteps => FailedSteps > 0 || HasFailures;

    // ===================== VEZÉRLÉS (kis futásablak: szünet / leállítás) =====================

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanStop))]
    [NotifyPropertyChangedFor(nameof(StateText))]
    [NotifyCanExecuteChangedFor(nameof(StopCommand))]
    private bool isStopRequested;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PauseButtonText))]
    [NotifyPropertyChangedFor(nameof(StateText))]
    private bool isPaused;

    public bool CanStop => !IsFinished && !IsStopRequested;

    /// <summary>Ha a futás töréspontnál áll, a lépés neve (különben null).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StateText))]
    [NotifyPropertyChangedFor(nameof(IsAtBreakpoint))]
    private string? breakpointStepName;

    public bool IsAtBreakpoint => BreakpointStepName is not null;

    partial void OnIsPausedChanged(bool value)
    {
        if (!value)
            BreakpointStepName = null;
    }

    // "3. lépés / 10" (csomagnál "2. teszt / 5")
    public string StepNumberText
    {
        get
        {
            if (IsFinished)
                return "Befejezve";

            var unit = Title.StartsWith("Csomag:", StringComparison.Ordinal) ? "teszt" : "lépés";
            return $"{Math.Min(CompletedSteps + 1, Math.Max(TotalSteps, 1))}. {unit} / {TotalSteps}";
        }
    }

    public string FailedText => $"{FailedSteps} hibás";
    public string PauseButtonText => IsPaused ? "Folytatás" : "Szünet";

    public string StateText => IsStopRequested ? "Leállítás… (az aktuális lépés után áll meg)"
        : BreakpointStepName is not null ? $"Töréspontnál megállt: {BreakpointStepName}"
        : IsPaused ? "Szünetel (az aktuális lépés után)"
        : "";

    // Eltelt idő a futás kezdete óta (a kis ablak másodpercenként frissíti).
    public DateTime? FinishedAt { get; internal set; }
    public string ElapsedText
    {
        get
        {
            var elapsed = (FinishedAt ?? DateTime.Now) - StartedAt;
            return elapsed.TotalHours >= 1 ? $"{(int)elapsed.TotalHours}:{elapsed.Minutes:00}:{elapsed.Seconds:00}" : $"{(int)elapsed.TotalMinutes}:{elapsed.Seconds:00}";
        }
    }

    public void RefreshElapsed()
    {
        OnPropertyChanged(nameof(ElapsedText));
        OnPropertyChanged(nameof(RemainingText));
    }

    [RelayCommand(CanExecute = nameof(CanStop))]
    private void Stop()
    {
        IsStopRequested = true;
        IsPaused = false;
    }

    [RelayCommand]
    private void TogglePause() => IsPaused = !IsPaused;

    // Az ugrások (visszalépések) miatt a lefutott lépések száma meghaladhatja az összeset: 100%-ra vágjuk.
    public double Percent => IsFinished ? 100 : TotalSteps <= 0 ? 0 : Math.Min(100, 100.0 * CompletedSteps / TotalSteps);

    public string StatusText => IsFinished
        ? (HasFailures ? $"Hibával zárult · {FailedSteps} hibás" : "Sikeresen lefutott")
        : $"{Math.Min(CompletedSteps, TotalSteps)}/{TotalSteps}" + (FailedSteps > 0 ? $" · {FailedSteps} hibás" : "");
}

/// <summary>A futtató kód ezen keresztül jelenti a haladást (lépés indult / végzett / a futás vége).</summary>
public sealed class RunProgressHandle
{
    private readonly RunProgressService _service;
    private readonly ActiveRun _run;
    private bool _finished;

    internal ActiveRun Run => _run;

    internal RunProgressHandle(RunProgressService service, ActiveRun run)
    {
        _service = service;
        _run = run;
    }

    public void StepStarted(string stepName) => _service.Update(() =>
    {
        _run.CurrentStepName = stepName;

        // Csomagban futó teszt: a csomag futásán is látszik, melyik teszt melyik lépésénél tart.
        if (_run.Parent is { } parent)
            parent.CurrentStepName = $"{_run.Title} › {stepName}";
    });

    /// <summary>Töréspont: a futás megáll, amíg a Resume() (vagy a kis ablak "Folytatás" gombja) fel nem oldja.</summary>
    public void PauseAtBreakpoint(string stepName) => _service.Update(() =>
    {
        _run.BreakpointStepName = stepName;
        _run.IsPaused = true;
    });

    public void Resume() => _service.Update(() => _run.IsPaused = false);

    /// <summary>A korábbi futásokból becsült teljes futásidő — a kis futásablak ebből számolja a hátralévő időt.</summary>
    public void SetEstimate(TimeSpan? estimate) => _service.Update(() => _run.EstimatedTotal = estimate);

    public void RequestStop() => _service.Update(() =>
    {
        _run.IsStopRequested = true;
        _run.IsPaused = false;
    });

    /// <summary>Kérték-e a futás leállítását (a saját futásra vagy a csomagra, amelyben fut).</summary>
    public bool StopRequested => _run.IsStopRequested || (_run.Parent?.IsStopRequested ?? false);

    /// <summary>Szünet alatt vár; a leállítás kérése is feloldja.</summary>
    public async Task WaitIfPausedAsync()
    {
        while ((_run.IsPaused || (_run.Parent?.IsPaused ?? false)) && !StopRequested)
            await Task.Delay(200);
    }

    public void StepFinished(bool success) => _service.Update(() =>
    {
        _run.CompletedSteps++;
        if (!success)
            _run.FailedSteps++;
    });

    public void StepSkipped() => _service.Update(() => _run.CompletedSteps++);

    /// <summary>Csomagoknál: a lefutott és a hibás tesztek abszolút száma.</summary>
    public void SetProgress(int completed, int failed) => _service.Update(() =>
    {
        _run.CompletedSteps = completed;
        _run.FailedSteps = failed;
    });

    public void Finish(bool hasFailures)
    {
        if (_finished)
            return;
        _finished = true;
        _service.Finish(_run, hasFailures);
    }
}

/// <summary>
/// Az éppen futó tesztek és csomagok közös, élő állapota — ezt mutatja az Áttekintés és a
/// tálca gombja. Egy példány van (Instance), mert a futtatók (ViewModel-ek, TestExecutionService,
/// PackRunService) nem kapnak külön DI-függőséget. A módosítások mindig a UI szálon történnek.
/// </summary>
public sealed class RunProgressService
{
    private const int FinishedLingerMilliseconds = 8000;

    public static RunProgressService Instance { get; } = new();

    // A csomag-futtató ebben jelzi, hogy a benne indított tesztek a csomag részei (nem külön futások).
    private readonly AsyncLocal<ActiveRun?> _currentParent = new();

    /// <summary>A csomag futtatása erejéig a Begin() hívások a csomag alá kerülnek. A visszaadott objektumot dispose-olni kell.</summary>
    public IDisposable EnterParentScope(RunProgressHandle parent)
    {
        _currentParent.Value = parent.Run;
        return new ParentScope(this);
    }

    private sealed class ParentScope(RunProgressService service) : IDisposable
    {
        public void Dispose() => service._currentParent.Value = null;
    }

    public ObservableCollection<ActiveRun> ActiveRuns { get; } = new();

    /// <summary>Bármi változott (új futás, haladás, vége) — a UI szálon váltódik ki.</summary>
    public event EventHandler? Changed;

    /// <summary>Az éppen futó, legfelső szintű (nem csomagba tartozó) futások — ezeket mutatja a kis futásablak.</summary>
    public IReadOnlyList<ActiveRun> RunningTopLevel => ActiveRuns.Where(r => !r.IsFinished && r.Parent is null).ToList();

    public bool HasActive => ActiveRuns.Any(r => !r.IsFinished && r.Parent is null);
    public bool AnyFailed => RunningTopLevel.Any(r => r.HasFailedSteps);

    /// <summary>A futó munkák átlagos haladása 0..1 között (a tálca gombjához).</summary>
    public double OverallFraction
    {
        get
        {
            var running = RunningTopLevel;
            return running.Count == 0 ? 0 : running.Average(r => r.Percent) / 100.0;
        }
    }

    public string Summary
    {
        get
        {
            var running = RunningTopLevel;
            if (running.Count == 0)
                return "AT Studio";

            var first = running[0];
            var text = $"AT Studio – {first.Title}: {first.StatusText}";
            return running.Count > 1 ? text + $" (+{running.Count - 1} futás)" : text;
        }
    }

    public RunProgressHandle Begin(string title, AutomationTarget target, int totalSteps, bool scheduled)
    {
        var label = target switch
        {
            AutomationTarget.Web => "Web",
            AutomationTarget.Desktop => "Desktop",
            AutomationTarget.Android => "Mobil",
            _ => target.ToString()
        };

        var run = new ActiveRun(string.IsNullOrWhiteSpace(title) ? "Névtelen teszt" : title, label, scheduled ? "Ütemezett" : "Kézi", totalSteps)
        {
            Parent = _currentParent.Value
        };
        OnUi(() =>
        {
            ActiveRuns.Insert(0, run);
            Changed?.Invoke(this, EventArgs.Empty);
        });

        return new RunProgressHandle(this, run);
    }

    internal void Update(Action change) => OnUi(() =>
    {
        change();
        Changed?.Invoke(this, EventArgs.Empty);
    });

    internal void Finish(ActiveRun run, bool hasFailures)
    {
        OnUi(() =>
        {
            run.HasFailures = hasFailures;
            run.FinishedAt = DateTime.Now;
            run.CurrentStepName = "";
            run.IsFinished = true;
            Changed?.Invoke(this, EventArgs.Empty);
        });

        // Az eredmény egy ideig látszik, aztán eltűnik a listából.
        _ = Task.Delay(FinishedLingerMilliseconds).ContinueWith(_ => OnUi(() =>
        {
            ActiveRuns.Remove(run);
            Changed?.Invoke(this, EventArgs.Empty);
        }), TaskScheduler.Default);
    }

    private static void OnUi(Action action)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess())
            action();
        else
            dispatcher.Invoke(action);
    }
}
