using System.Windows;
using System.Windows.Input;
using AT.App.ViewModels;
using AT.Core.Models;

namespace AT.App.Views;

public partial class ElementPickerWindow : Window
{
    private readonly ElementPickerViewModel _viewModel;

    /// <summary>A kiválasztott elem (csak akkor érvényes, ha a ShowDialog() igazat adott).</summary>
    public ElementDefinition? SelectedElement { get; private set; }

    public ElementPickerWindow(IEnumerable<ElementDefinition> elements)
    {
        InitializeComponent();
        _viewModel = new ElementPickerViewModel(elements);
        DataContext = _viewModel;
        Loaded += (_, _) => SearchBox.Focus();
    }

    private void ItemList_MouseDoubleClick(object sender, MouseButtonEventArgs e) => Accept();

    private void Ok_Click(object sender, RoutedEventArgs e) => Accept();

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
    }

    private void Accept()
    {
        if (_viewModel.SelectedItem is null)
            return;

        SelectedElement = _viewModel.SelectedItem.Definition;
        DialogResult = true;
    }
}
