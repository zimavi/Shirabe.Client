using System.Globalization;

using Avalonia.Data.Converters;
using Avalonia.Media;

namespace Shirabe.Client.Converters;

/// <summary>
/// Turns the stretch of a word (0 to 1) into how much wider it is drawn. The view anchors it on the word's left edge, so the
/// word grows to the right. Drawing it differently does not change the layout.
/// </summary>
public sealed class StretchConverter : IValueConverter
{
    public static readonly StretchConverter Instance = new();

    private const double Amount = 0.025; // "subtle": 2.5% wider at most

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is double stretch && stretch > 0 ? new ScaleTransform(1 + stretch * Amount, 1) : null;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}