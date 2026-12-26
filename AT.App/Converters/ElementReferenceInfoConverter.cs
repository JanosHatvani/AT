using System.Globalization;
using System.Windows.Data;
using AT.Core.Models;

namespace AT.App.Converters;

/// <summary>
/// A lépéslistában az Elemtár-hivatkozású ("@Név") lépések alatt mutatja az elem tényleges lokátorát és tartalékát,
/// hogy ne csak a hivatkozás neve látsszon. Ha a lépés nem hivatkozik elemre, null.
/// </summary>
public sealed class ElementReferenceInfoConverter : IValueConverter
{
    public static readonly ElementReferenceInfoConverter Instance = new();

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is not TestStep step || !ElementCatalog.IsReference(step.Locator))
            return null;

        return Describe(step.Locator!, step.Target, singleLine: true);
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();

    /// <summary>Az elem adatai olvasható szövegként (a lépésszerkesztő panelhez többsoros, a listához egysoros).</summary>
    public static string Describe(string reference, AutomationTarget target, bool singleLine)
    {
        var element = ElementCatalog.Find(ElementCatalog.ReferenceName(reference), target);
        if (element is null)
            return "Az Elemtárban nincs ilyen elem — a lépés futáskor hibás lesz.";

        var primary = $"{element.LocatorType} · {element.Locator}";
        var fallback = string.IsNullOrWhiteSpace(element.FallbackLocator)
            ? null
            : $"{element.FallbackLocatorType} · {element.FallbackLocator}";

        if (singleLine)
            return "Elemtár: " + primary + (fallback is null ? "" : "   |   tartalék: " + fallback);

        var text = $"Elem: {element.FullName}\nElsődleges lokátor: {primary}";
        if (fallback is not null)
            text += $"\nTartalék lokátor: {fallback}";
        if (!string.IsNullOrWhiteSpace(element.Note))
            text += $"\nMegjegyzés: {element.Note}";
        return text;
    }
}
