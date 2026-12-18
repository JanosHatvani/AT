using System.Windows;
using System.Windows.Threading;
using AT.App.Views;
using AT.Infrastructure;

namespace AT.App.Services;

/// <summary>
/// Futás közben átvált a kis futásablakra: amikor egy teszt/csomag elindul, az AT Studio főablaka
/// a tálcára kerül, a jobb alsó sarokban pedig megjelenik a kis ablak; a futás végén a főablak visszajön.
/// Egész rövid futásoknál (&lt; 0,7 mp) nem vált át, hogy ne villogjon. A beállításokban kikapcsolható.
/// </summary>
public sealed class RunOverlayController
{
    private const int StartDelayMilliseconds = 700;

    private readonly ISettingsService _settingsService;
    private RunOverlayWindow? _overlay;
    private WindowState? _stateBeforeRun;
    private bool _switchPending;

    public RunOverlayController(ISettingsService settingsService)
    {
        _settingsService = settingsService;
    }

    public void Start() => RunProgressService.Instance.Changed += (_, _) => OnChanged();

    private void OnChanged()
    {
        var active = RunProgressService.Instance.HasActive;

        // Töréspontnál a főablak előjön, hogy lásd, hol állt meg a futás (a kis ablak marad).
        if (_overlay is not null && RunProgressService.Instance.RunningTopLevel.Any(r => r.IsAtBreakpoint))
        {
            var main = Application.Current?.MainWindow;
            if (main is { WindowState: WindowState.Minimized })
            {
                main.WindowState = _stateBeforeRun ?? WindowState.Normal;
                main.Activate();
            }
        }

        if (active && _overlay is null && !_switchPending)
        {
            if (!_settingsService.Current.ShowRunOverlay)
                return;

            // Rövid késleltetés: a pillanatok alatt lefutó tesztnél nem érdemes ablakot váltani.
            _switchPending = true;
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(StartDelayMilliseconds) };
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                _switchPending = false;
                if (RunProgressService.Instance.HasActive && _overlay is null)
                    ShowOverlay();
            };
            timer.Start();
        }
        else if (!active && _overlay is not null)
        {
            HideOverlay();
        }
    }

    private void ShowOverlay()
    {
        var main = Application.Current?.MainWindow;

        // Ha a főablak nem volt már eleve lent, lekicsinyítjük, és a futás végén visszahozzuk.
        var atBreakpoint = RunProgressService.Instance.RunningTopLevel.Any(r => r.IsAtBreakpoint);
        if (main is not null && main.WindowState != WindowState.Minimized && !atBreakpoint)
        {
            _stateBeforeRun = main.WindowState;
            main.WindowState = WindowState.Minimized;
        }
        else
        {
            _stateBeforeRun = null;
        }

        _overlay = new RunOverlayWindow();
        _overlay.Show();
    }

    private void HideOverlay()
    {
        _overlay?.Close();
        _overlay = null;

        var main = Application.Current?.MainWindow;
        if (main is not null && _stateBeforeRun is { } previous)
        {
            main.WindowState = previous;
            main.Activate();
        }

        _stateBeforeRun = null;
    }
}
