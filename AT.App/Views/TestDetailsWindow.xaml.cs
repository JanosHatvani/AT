using System.Windows;

namespace AT.App.Views;

/// <summary>
/// A teszt leírásának és változóinak szerkesztő ablaka (a Web / Desktop / Mobil nézet közös ablaka).
/// A DataContext maga a nézet ViewModelje, így a TestDescription és a Variables közvetlenül szerkeszthető.
/// </summary>
public partial class TestDetailsWindow : Window
{
    public TestDetailsWindow(object viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
        Loaded += (_, _) => VariablesPanel.Expand();
    }
}
