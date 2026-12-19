using System.Globalization;

using Avalonia;
using Avalonia.Data.Converters;
using Avalonia.Media;

using Shirabe.Client.ViewModels;

namespace Shirabe.Client.Converters;

/// <summary>
/// Turns where the glow of a word is (<see cref="GlowTrail"/>) into the mask of the glow's copy of the word: full at the sung
/// edge, fading linearly to nothing at the tail, nothing beyond the edge. The glow is the drop shadow of what the mask lets
/// through, so it is a trail behind the singer. Like <see cref="WordFillConverter"/> this masks a copy instead of colouring the
/// text, to keep the glyphs drawn the normal way.
/// </summary>
public sealed class GlowTrailConverter : IValueConverter
{
    public static readonly GlowTrailConverter Instance = new();

    private const double Lead = 0.06; // the glow stops this far (as a fraction of the word) ahead of the edge

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is not GlowTrail trail) return null;

        var offsets = new SortedSet<double> { 0, 1 };
        foreach (var point in new[] { trail.Tail, trail.Front, trail.Front + Lead })
            if (point is > 0 and < 1) offsets.Add(point);

        var brush = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(1, 0, RelativeUnit.Relative),
        };
        foreach (var offset in offsets)
            brush.GradientStops.Add(
                new GradientStop(Color.FromArgb((byte)Math.Round(AlphaAt(trail, offset) * 255), 0, 0, 0), offset));
        return brush;
    }

    /// <summary>How much glow there is at a point of the word, 0 to 1.</summary>
    public static double AlphaAt(GlowTrail trail, double at) =>
        at <= trail.Front
            ? Math.Clamp((at - trail.Tail) / (trail.Front - trail.Tail), 0, 1)
            : Math.Max(0, 1 - (at - trail.Front) / Lead);

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}