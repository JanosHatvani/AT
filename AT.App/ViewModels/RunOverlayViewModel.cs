using System.Windows.Threading;
using AT.App.Services;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AT.App.ViewModels;

/// <summary>
/// A kis futásablak (jobb alsó sarok) adatai: a legfelső szintű futó teszt/csomag állapota,
/// eltelt idővel. Ha egyszerre több futás megy (pl. két modul), az újabbat mutatja és jelzi a többit.
/// </summary>
public sealed partial class RunOverlayViewModel : ObservableObject
{
    private readonly DispatcherTimer _timer;

    [ObservableProperty]
    private ActiveRun? current;

    [ObservableProperty]
    private string extraRunsText = "";

    [ObservableProperty]
    private bool hasExtraRuns;

    public RunOverlayViewModel()
    {
        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _timer.Tick += (_, _) => Current?.RefreshElapsed();

        Refresh();
        RunProgressService.Instance.Changed += (_, _) => Refresh();
        _timer.Start();
    }

    private void Refresh()
    {
        var running = RunProgressService.Instance.RunningTopLevel;
        Current = running.Count > 0 ? running[0] : Current; // a legutóbbi adat marad látható, amíg az ablak el nem tűnik
        HasExtraRuns = running.Count > 1;
        ExtraRunsText = running.Count > 1 ? $"+{running.Count - 1} további futás" : "";
    }
}
