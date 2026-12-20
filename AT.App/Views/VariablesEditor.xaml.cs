using System.Windows.Controls;

namespace AT.App.Views;

public partial class VariablesEditor : UserControl
{
    public VariablesEditor()
    {
        InitializeComponent();
    }

    /// <summary>Kinyitja a változók panelt (a külön ablakban nincs értelme összecsukva kezdeni).</summary>
    public void Expand() => RootExpander.IsExpanded = true;
}
