using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Threading;
using AT.App.Services;
using AT.App.ViewModels;

namespace AT.App.Views;

/// <summary>Üres szövegnél Collapsed, különben Visible.</summary>
public sealed class TextToVisibilityConverter : System.Windows.Data.IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture)
        => string.IsNullOrEmpty(value as string) ? Visibility.Collapsed : Visibility.Visible;

    public object ConvertBack(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture)
        => throw new NotSupportedException();
}

public partial class HelpView : UserControl
{
    private ScrollViewer? _hostScroll;
    private HelpViewModel? _vm;

    public HelpView()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        DataContextChanged += (_, _) => HookViewModel();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        HookViewModel();

        // A főablak tartalma egy külső ScrollViewerben ül (végtelen magasságot ad), ezért a
        // súgó magasságát a látható területhez kötjük — így a bal lista és a dokumentum is
        // a saját görgetősávjával görgethető, a külső oldal pedig nem mozdul el.
        _hostScroll = FindAncestor<ScrollViewer>(this);
        if (_hostScroll != null)
        {
            _hostScroll.SizeChanged += HostSizeChanged;
            FitHeight();
        }

        // Szélesebb görgetősáv a dokumentumon és a fejezetlistán.
        Dispatcher.BeginInvoke(new Action(WidenScrollBars), DispatcherPriority.Loaded);

        // Ha a Súgót egy "?" gomb nyitotta meg, a nézet felépülése után a kért fejezetre görget.
        if (_vm?.PendingAnchor is { } pending) ScrollTo(pending);
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (_hostScroll != null) _hostScroll.SizeChanged -= HostSizeChanged;
        if (_vm != null) _vm.ScrollRequested -= ScrollTo;
        _vm = null;
    }

    private void HostSizeChanged(object sender, SizeChangedEventArgs e) => FitHeight();

    private void FitHeight()
    {
        if (_hostScroll == null) return;
        var h = _hostScroll.ViewportHeight;
        if (h > 100) Height = h;
    }

    private void HookViewModel()
    {
        if (_vm != null) _vm.ScrollRequested -= ScrollTo;
        _vm = DataContext as HelpViewModel;
        if (_vm != null) _vm.ScrollRequested += ScrollTo;
    }

    private void ScrollTo(Block anchor)
    {
        Dispatcher.BeginInvoke(new Action(() =>
        {
            _vm?.TakePending();
            var sv = FindDescendant<ScrollViewer>(DocViewer);
            if (sv == null) return;
            var rect = anchor.ContentStart.GetCharacterRect(LogicalDirection.Forward);
            if (rect.IsEmpty) return;
            sv.ScrollToVerticalOffset(Math.Max(0, sv.VerticalOffset + rect.Top - 8));
        }), DispatcherPriority.ContextIdle);
    }

    private void WidenScrollBars()
    {
        foreach (var bar in FindDescendants<ScrollBar>(this))
        {
            if (bar.Orientation != Orientation.Vertical) continue;
            bar.Width = 16;
            bar.MinWidth = 16;
        }
    }

    private static T? FindAncestor<T>(DependencyObject start) where T : DependencyObject
    {
        for (var p = VisualTreeHelper.GetParent(start); p != null; p = VisualTreeHelper.GetParent(p))
            if (p is T t) return t;
        return null;
    }

    private static T? FindDescendant<T>(DependencyObject root) where T : DependencyObject
        => FindDescendants<T>(root).FirstOrDefault();

    private static IEnumerable<T> FindDescendants<T>(DependencyObject root) where T : DependencyObject
    {
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T t) yield return t;
            foreach (var d in FindDescendants<T>(child)) yield return d;
        }
    }
}
