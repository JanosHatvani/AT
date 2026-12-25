using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace AT.App.Views;

// Átlátszó, kattintás-áteresztő keret, amely rövid időre felvillan egy másik alkalmazás elemének helyén
// (Desktop elemkiemelés). Nem kapja meg a fókuszt, és magától eltűnik.

public sealed class ElementHighlightWindow : Window
{
    public static void Flash(System.Drawing.Rectangle physicalBounds)
    {
        var app = Application.Current;
        if (app is null)
            return;

        app.Dispatcher.BeginInvoke(() =>
        {
            var window = new ElementHighlightWindow(physicalBounds);
            window.Show();
        });
    }

    private ElementHighlightWindow(System.Drawing.Rectangle bounds)
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        ResizeMode = ResizeMode.NoResize;
        IsHitTestVisible = false;
        Focusable = false;

        // A UI Automation fizikai pixelt ad, a WPF eszköz-független egységet vár.
        var dpi = Application.Current?.MainWindow is { } main ? VisualTreeHelper.GetDpi(main) : new DpiScale(1, 1);
        const double pad = 3;
        Left = bounds.X / dpi.DpiScaleX - pad;
        Top = bounds.Y / dpi.DpiScaleY - pad;
        Width = bounds.Width / dpi.DpiScaleX + 2 * pad;
        Height = bounds.Height / dpi.DpiScaleY + 2 * pad;

        var border = new Border
        {
            BorderBrush = new SolidColorBrush(Color.FromRgb(0xFF, 0x3D, 0x71)),
            BorderThickness = new Thickness(3),
            CornerRadius = new CornerRadius(3),
            Background = new SolidColorBrush(Color.FromArgb(40, 0xFF, 0x3D, 0x71))
        };
        Content = border;

        var blinks = 0;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        timer.Tick += (_, _) =>
        {
            blinks++;
            border.Visibility = blinks % 2 == 0 ? Visibility.Visible : Visibility.Hidden;
            if (blinks >= 6)
            {
                timer.Stop();
                Close();
            }
        };
        Loaded += (_, _) => timer.Start();
    }
}
