using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Threading;
using AT.App.Models;

namespace AT.App.Views;

/// <summary>
/// A Web / Desktop / Mobil nézet közös elrendezés-viselkedése.
///
/// Az elrendezés három oszlop: a bal oldali menü (főablak), középen a lépések listája
/// (önmagában görgethető), jobbra a teszt adatai és az Új lépés űrlap (fix).
///
///  - A nézet pontosan a főablak látható területét tölti ki, ezért a főablak saját
///    görgetősávja nem jelenik meg.
///  - Egy lépés szerkesztésére kattintva a fókusz az űrlap első mezőjére kerül.
///  - A Mentés / Mégse után a lista visszagörget a szerkesztett lépéshez.
/// </summary>
internal sealed class SplitViewBehavior
{
    // Ennél alacsonyabb ablaknál a főablak görgethetővé válik, hogy a lista használható maradjon.
    private const double MinimumViewHeight = 420;

    private readonly UserControl _view;
    private readonly FrameworkElement _newStepCard;
    private readonly Control _firstField;
    private readonly ItemsControl _stepsList;
    private readonly Func<(bool IsEditing, TestStepRow? Row)> _readState;

    private INotifyPropertyChanged? _viewModel;
    private TestStepRow? _lastEditedRow;

    public SplitViewBehavior(
        UserControl view,
        FrameworkElement newStepCard,
        Control firstField,
        ItemsControl stepsList,
        Func<(bool IsEditing, TestStepRow? Row)> readState)
    {
        _view = view;
        _newStepCard = newStepCard;
        _firstField = firstField;
        _stepsList = stepsList;
        _readState = readState;


        _view.MinHeight = MinimumViewHeight;
        _view.Loaded += OnLoaded;
        _view.Unloaded += OnUnloaded;
        _view.DataContextChanged += (_, _) => HookViewModel();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        var host = FindAncestor<ScrollViewer>(_view);
        if (host != null)
        {
            // Élő kötés: a nézet magassága mindig a főablak görgethető területének magassága.
            _view.SetBinding(FrameworkElement.HeightProperty,
                new Binding(nameof(ScrollViewer.ViewportHeight)) { Source = host });
        }

        HookViewModel();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        BindingOperations.ClearBinding(_view, FrameworkElement.HeightProperty);

        if (_viewModel != null)
            _viewModel.PropertyChanged -= ViewModelPropertyChanged;
        _viewModel = null;
    }

    private void HookViewModel()
    {
        if (_viewModel != null)
            _viewModel.PropertyChanged -= ViewModelPropertyChanged;

        _viewModel = _view.DataContext as INotifyPropertyChanged;

        if (_viewModel != null)
            _viewModel.PropertyChanged += ViewModelPropertyChanged;
    }

    private void ViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != "IsEditing")
            return;

        var (isEditing, row) = _readState();

        if (isEditing)
        {
            _lastEditedRow = row;
            _view.Dispatcher.BeginInvoke(new Action(() =>
            {
                _newStepCard.BringIntoView();
                _firstField.Focus();
            }), DispatcherPriority.ContextIdle);
        }
        else if (_lastEditedRow != null)
        {
            var target = _lastEditedRow;
            _lastEditedRow = null;
            _view.Dispatcher.BeginInvoke(new Action(() =>
            {
                if (_stepsList.ItemContainerGenerator.ContainerFromItem(target) is FrameworkElement container)
                    container.BringIntoView();
            }), DispatcherPriority.ContextIdle);
        }
    }

    private static T? FindAncestor<T>(DependencyObject start) where T : DependencyObject
    {
        var current = VisualTreeHelper.GetParent(start);
        while (current != null)
        {
            if (current is T match)
                return match;
            current = VisualTreeHelper.GetParent(current);
        }

        return null;
    }
}
