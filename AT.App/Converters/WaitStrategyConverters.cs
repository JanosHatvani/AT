using System.Globalization;
using System.Windows;
using System.Windows.Data;
using AT.Core.Models;

namespace AT.App.Converters;

/// <summary>A lépéslista "Vár: …" jelvényéhez: csak akkor látható, ha a stratégia nem az alapértelmezett (Present).</summary>
public sealed class WaitStrategyToVisibilityConverter : IValueConverter
{
    public static readonly WaitStrategyToVisibilityConverter Instance = new();

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => value is WaitStrategy strategy && strategy != WaitStrategy.Present ? Visibility.Visible : Visibility.Collapsed;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

/// <summary>A várakozási stratégia magyar felirata (jelvény, listák).</summary>
public sealed class WaitStrategyToLabelConverter : IValueConverter
{
    public static readonly WaitStrategyToLabelConverter Instance = new();

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => value is WaitStrategy strategy
            ? strategy switch
            {
                WaitStrategy.Present => "Megjelenik (alap)",
                WaitStrategy.Visible => "Látható",
                WaitStrategy.Clickable => "Kattintható (ajánlott)",
                WaitStrategy.Stable => "Stabil (nem mozog)",
                _ => strategy.ToString()
            }
            : string.Empty;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}
