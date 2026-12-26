using System.Windows;
using System.Windows.Controls;
using AT.App.ViewModels;

namespace AT.App.Views;

public partial class ElementGroupsEditor : UserControl
{
    public ElementGroupsEditor()
    {
        InitializeComponent();
        Loaded += OnLoaded;
    }

    // Minden megjelenítéskor újraolvassa az Elemtár fájlt (a mappa a Beállításokban módosítható).
    private void OnLoaded(object sender, RoutedEventArgs e)
        => (DataContext as ElementGroupsViewModel)?.LoadCommand.Execute(null);
}
