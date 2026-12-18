using System.Windows;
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
    }

    private void PositionBottomRight()
    {
        var area = SystemParameters.WorkArea;
        Left = area.Right - ActualWidth - 6;
        Top = area.Bottom - ActualHeight - 6;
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
