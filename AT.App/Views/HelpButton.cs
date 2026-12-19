using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using AT.App.ViewModels;

namespace AT.App.Views;

/// <summary>Egy fejezetre ugrik a Súgóban (a Topic a fejezet száma, pl. "18.7" vagy "10").</summary>
public static class HelpNavigator
{
    public static void Open(string topic)
    {
        if (Application.Current?.MainWindow?.DataContext is not MainViewModel main) return;

        if (main.CurrentViewModel is not HelpViewModel)
            main.NavigateCommand.Execute(typeof(HelpViewModel));

        (main.CurrentViewModel as HelpViewModel)?.GoToTopic(topic);
    }
}

/// <summary>Kis "?" gomb: kattintásra megnyitja a Súgót a megadott fejezetnél.</summary>
public sealed class HelpButton : Button
{
    public static readonly DependencyProperty TopicProperty =
        DependencyProperty.Register(nameof(Topic), typeof(string), typeof(HelpButton), new PropertyMetadata(""));

    public string Topic
    {
        get => (string)GetValue(TopicProperty);
        set => SetValue(TopicProperty, value);
    }

    public HelpButton()
    {
        Width = 22;
        Height = 22;
        Padding = new Thickness(0);
        Margin = new Thickness(6, 0, 0, 0);
        VerticalAlignment = VerticalAlignment.Center;
        Cursor = System.Windows.Input.Cursors.Hand;
        ToolTip = "Súgó erről a részről";
        Focusable = false;

        if (TryFindResource("GhostButtonStyle") is Style ghost) Style = ghost;

        var accent = TryFindResource("Brush.Accent") as Brush ?? Brushes.SteelBlue;
        Content = new Border
        {
            Width = 18, Height = 18, CornerRadius = new CornerRadius(9),
            BorderThickness = new Thickness(1.5), BorderBrush = accent,
            Child = new TextBlock
            {
                Text = "?", FontSize = 11, FontWeight = FontWeights.Bold, Foreground = accent,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
            }
        };
        Click += (_, _) => { if (!string.IsNullOrWhiteSpace(Topic)) HelpNavigator.Open(Topic); };
    }
}
