using System.Globalization;

using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

using Shirabe.Core.Playback;

namespace Shirabe.Client.Views;

/// <summary>
/// What the equaliser's bands do across the audible range, 20 Hz to 20 kHz on a logarithmic scale. Only drawn: the rows
/// below it are what is edited, and what a screen reader reads.
/// </summary>
public sealed class EqualizerCurve : Control
{
    // shortcut: drawn as for 48 kHz output; near the top it differs a little for files at other rates.
    private const int SampleRate = 48000;

    public static readonly StyledProperty<IReadOnlyList<EqualizerBand>?> BandsProperty =
        AvaloniaProperty.Register<EqualizerCurve, IReadOnlyList<EqualizerBand>?>(nameof(Bands));

    public static readonly StyledProperty<IBrush?> StrokeProperty =
        AvaloniaProperty.Register<EqualizerCurve, IBrush?>(nameof(Stroke));

    public static readonly StyledProperty<IBrush?> GridBrushProperty =
        AvaloniaProperty.Register<EqualizerCurve, IBrush?>(nameof(GridBrush));

    static EqualizerCurve() => AffectsRender<EqualizerCurve>(BandsProperty, StrokeProperty, GridBrushProperty);

    public IReadOnlyList<EqualizerBand>? Bands
    {
        get => GetValue(BandsProperty);
        set => SetValue(BandsProperty, value);
    }

    public IBrush? Stroke
    {
        get => GetValue(StrokeProperty);
        set => SetValue(StrokeProperty, value);
    }

    public IBrush? GridBrush
    {
        get => GetValue(GridBrushProperty);
        set => SetValue(GridBrushProperty, value);
    }

    public override void Render(DrawingContext context)
    {
        var (width, height) = (Bounds.Width, Bounds.Height);
        if (width <= 0 || height <= 0) return;

        double X(double frequency) => width * Math.Log(frequency / ParametricEq.MinFrequency)
                                      / Math.Log(ParametricEq.MaxFrequency / ParametricEq.MinFrequency);
        double Y(double gain) => height / 2 * (1 - Math.Clamp(gain / ParametricEq.MaxGain, -1, 1));

        var grid = new Pen(GridBrush, 0.3);
        void Label(string text, double x, double y) => context.DrawText(
            new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Typeface.Default, 10,
                GridBrush), new Point(x, y));

        foreach (var (frequency, text) in new[] { (100.0, "100"), (1000.0, "1k"), (10000.0, "10k") })
        {
            context.DrawLine(grid, new Point(X(frequency), 0), new Point(X(frequency), height));
            Label(text, X(frequency) + 3, height - 13);
        }

        foreach (var (gain, text) in new[] { (12.0, "+12"), (0.0, "0"), (-12.0, "-12") })
        {
            context.DrawLine(grid, new Point(0, Y(gain)), new Point(width, Y(gain)));
            Label(text, 0, Y(gain) - 13);
        }

        var bands = Bands ?? [];
        var curve = new StreamGeometry();
        using (var path = curve.Open())
        {
            for (var x = 0.0; x <= width; x += 2)
            {
                var frequency = ParametricEq.MinFrequency
                                * Math.Pow(ParametricEq.MaxFrequency / ParametricEq.MinFrequency, x / width);
                var point = new Point(x, Y(ParametricEq.ResponseDb(bands, frequency, SampleRate)));
                if (x == 0) path.BeginFigure(point, isFilled: false);
                else path.LineTo(point);
            }

            path.EndFigure(isClosed: false);
        }

        context.DrawGeometry(null, new Pen(Stroke, 2), curve);
    }
}
