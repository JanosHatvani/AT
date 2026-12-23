using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Input;
using AT.App.ViewModels;

namespace AT.App.Views;

/// <summary>
/// A futás közben a jobb alsó sarokban megjelenő kis ablak: haladás, eltelt idő, szünet / leállítás.
/// Nem veszi el a fókuszt (ShowActivated=false), hogy a tesztelt alkalmazás ne veszítse el a bemenetet.
/// </summary>
public partial class RunOverlayWindow : Window
{
    public RunOverlayWindow()
    {
        InitializeComponent();
        DataContext = new RunOverlayViewModel();
        Loaded += (_, _) => PositionBottomRight();
        SizeChanged += (_, _) => PositionBottomRight();
        SourceInitialized += (_, _) => RegisterStopHotKey();
        Closed += (_, _) => UnregisterStopHotKey();
    }

    // ===================== GLOBÁLIS LEÁLLÍTÁS-BILLENTYŰ (Ctrl+Alt+F5) =====================
    // Futás közben a tesztelt alkalmazás (vagy böngésző) kapja a fókuszt, ezért az AT Studio saját
    // Shift+F5 billentyűje nem érne el hozzá. A Ctrl+Alt+F5 rendszerszintű, bárhonnan leállítja a futást
    // (az aktuális lépés után áll meg, ugyanúgy, mint a Leállítás gomb).

    private const int HotKeyId = 0x4154;
    private const int WmHotKey = 0x0312;
    private const uint ModAlt = 0x0001;
    private const uint ModControl = 0x0002;
    private const uint ModNoRepeat = 0x4000;
    private const uint VkF5 = 0x74;

    [DllImport("user32.dll")]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll")]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    private HwndSource? _source;

    private void RegisterStopHotKey()
    {
        try
        {
            var handle = new WindowInteropHelper(this).Handle;
            _source = HwndSource.FromHwnd(handle);
            _source?.AddHook(WndProc);
            // Ha a kombinációt másik program már lefoglalta, a regisztráció sikertelen — ilyenkor a gomb marad.
            RegisterHotKey(handle, HotKeyId, ModControl | ModAlt | ModNoRepeat, VkF5);
        }
        catch
        {
            // a billentyű nem kritikus funkció
        }
    }

    private void UnregisterStopHotKey()
    {
        try
        {
            var handle = new WindowInteropHelper(this).Handle;
            UnregisterHotKey(handle, HotKeyId);
            _source?.RemoveHook(WndProc);
        }
        catch
        {
        }
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmHotKey && wParam.ToInt32() == HotKeyId)
        {
            if (DataContext is RunOverlayViewModel { Current: { } run } && run.StopCommand.CanExecute(null))
                run.StopCommand.Execute(null);
            handled = true;
        }

        return IntPtr.Zero;
    }

    private void PositionBottomRight()
    {
        var area = SystemParameters.WorkArea;
        Left = area.Right - ActualWidth - 6;
        Top = area.Bottom - ActualHeight - 48; // kicsit feljebb, hogy ne lógjon rá az alsó sávra/toastokra
    }

    // Ha valaki félre akarja húzni, megteheti.
    private void Window_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is FrameworkElement { } element && element.TemplatedParent is null && e.ButtonState == MouseButtonState.Pressed)
        {
            // gombokra kattintáskor ne induljon húzás
            for (DependencyObject? d = element; d is not null; d = System.Windows.Media.VisualTreeHelper.GetParent(d))
            {
                if (d is System.Windows.Controls.Primitives.ButtonBase)
                    return;
            }

            try { DragMove(); } catch (InvalidOperationException) { }
        }
    }
}
