using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;

namespace Shirabe.Client.Views;

/// <summary>
/// The words of a lyrics line: side by side, wrapping, and standing on a common baseline. A word in a script the app's
/// font lacks is drawn with another font, whose letters sit higher or lower in their box; aligned by the top, as in a
/// <see cref="WrapPanel"/>, Japanese and Latin words of one line would stand at different heights.
/// </summary>
public sealed class BaselineWrapPanel : Panel
{
    /// <summary>Each line in the middle of the panel, not at its left.</summary>
    public bool IsCentred { get; set; }

    protected override Size MeasureOverride(Size availableSize)
    {
        foreach (var child in Children) child.Measure(new Size(availableSize.Width, double.PositiveInfinity));

        return Flow(Measured(), availableSize.Width).Size;
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var places = Flow(Measured(), finalSize.Width, IsCentred).Places;
        for (var i = 0; i < Children.Count; i++) Children[i].Arrange(places[i]);

        return finalSize;
    }

    private (Size Size, double Baseline)[] Measured() =>
        [.. Children.Select(child => (child.DesiredSize, BaselineOf(child)))];

    // Of the first text in it; a child without any stands on its bottom edge.
    private static double BaselineOf(Control child) =>
        child.GetVisualDescendants().OfType<TextBlock>().FirstOrDefault()?.TextLayout.TextLines[0].Baseline
        ?? child.DesiredSize.Height;

    /// <summary>Where items go in lines no wider than <paramref name="width"/>, and the room they take.</summary>
    /// <param name="items">The size of each, and how far below its top its baseline is.</param>
    public static (Size Size, Rect[] Places) Flow(IReadOnlyList<(Size Size, double Baseline)> items, double width,
        bool centred = false)
    {
        var places = new Rect[items.Count];
        double widest = 0, top = 0;
        for (var start = 0; start < items.Count;)
        {
            // As many as fit, and at least one, with the room needed above and below their baseline.
            double used = 0, above = 0, below = 0;
            var end = start;
            for (; end < items.Count && (end == start || used + items[end].Size.Width <= width); end++)
            {
                var (size, baseline) = items[end];
                used += size.Width;
                above = Math.Max(above, baseline);
                below = Math.Max(below, size.Height - baseline);
            }

            for (var x = centred ? Math.Max(0, (width - used) / 2) : 0; start < end; start++)
            {
                var (size, baseline) = items[start];
                places[start] = new Rect(new Point(x, top + above - baseline), size);
                x += size.Width;
            }

            widest = Math.Max(widest, used);
            top += above + below;
        }

        return (new Size(widest, top), places);
    }
}