using System.Runtime.InteropServices;

using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace Shirabe.Client.Views;

/// <summary>
/// The still picture behind the shell: a few soft patches of grainy light, and two families of thin wavy lines that
/// cross like a warped net. It is drawn in one colour (<see cref="Tint"/>, a theme's text colour) at low strength over
/// whatever is behind it, so a theme changes it by changing that colour. It scales with its bounds and never moves.
/// </summary>
public sealed class AppBackdrop : Control
{
    public static readonly StyledProperty<IBrush?> TintProperty =
        AvaloniaProperty.Register<AppBackdrop, IBrush?>(nameof(Tint));

    private const double GlowStrength = 0.20; // peak alpha of a patch; the grain halves it on average
    private const double LineStrength = 0.07;
    private const int Segments = 72; // per line; the curves are gentle enough that this reads as smooth

    // Centre and radii as shares of the width and height; stronger patches are brighter.
    private static readonly (double X, double Y, double RadiusX, double RadiusY, double Strength)[] Glows =
    [
        (0.60, 0.02, 0.15, 0.20, 0.9),
        (0.99, 0.46, 0.17, 0.30, 0.9),
        (0.06, 0.74, 0.30, 0.55, 1.0),
        (0.56, 0.86, 0.16, 0.26, 0.9),
    ];

    private static readonly Lazy<ImageBrush> Grain = new(MakeGrain);

    private Size _builtFor;
    private List<Geometry> _lines = [];

    static AppBackdrop() => AffectsRender<AppBackdrop>(TintProperty);

    public AppBackdrop()
    {
        IsHitTestVisible = false;
        RenderOptions.SetBitmapInterpolationMode(this, BitmapInterpolationMode.None); // keep the grain crisp
    }

    public IBrush? Tint
    {
        get => GetValue(TintProperty);
        set => SetValue(TintProperty, value);
    }

    public override void Render(DrawingContext context)
    {
        var bounds = new Rect(Bounds.Size);
        if (bounds.Width < 1 || bounds.Height < 1) return;

        var tint = (Tint as ISolidColorBrush)?.Color ?? Colors.White;

        using (context.PushOpacityMask(Grain.Value, bounds))
        {
            foreach (var glow in Glows)
            {
                var centre = new RelativePoint(glow.X, glow.Y, RelativeUnit.Relative);
                var strength = GlowStrength * glow.Strength;
                context.DrawRectangle(new RadialGradientBrush
                {
                    Center = centre,
                    GradientOrigin = centre,
                    RadiusX = new RelativeScalar(glow.RadiusX, RelativeUnit.Relative),
                    RadiusY = new RelativeScalar(glow.RadiusY, RelativeUnit.Relative),
                    GradientStops = FadeOut(tint, strength),
                }, null, bounds);
            }
        }

        if (_builtFor != bounds.Size) Rebuild(bounds.Size);
        var pen = new Pen(new SolidColorBrush(WithAlpha(tint, LineStrength)), 1);
        foreach (var line in _lines) context.DrawGeometry(null, pen, line);
    }

    private void Rebuild(Size size)
    {
        _builtFor = size;
        _lines = [];

        // A ribbon of lines that follows one wave across the window, spreading and pinching as it goes.
        const int ribbon = 13;
        for (var k = 0; k < ribbon; k++)
        {
            var s = (k - (ribbon - 1) / 2.0) / ((ribbon - 1) / 2.0); // -1 to 1 across the ribbon
            _lines.Add(Line(u =>
            {
                var centre = 0.40 + 0.21 * Math.Sin(Math.Tau * (u - 0.27) / 0.8) + 0.04 * Math.Sin(Math.Tau * 2.3 * u + 1);
                var spread = 0.115 + 0.035 * Math.Sin(Math.Tau * (u - 0.1) / 0.8);
                return new Point(u * size.Width, (centre + s * spread) * size.Height);
            }));
        }

        // Lines from the top that lean to the right as they come down, crossing the ribbon.
        const int across = 10;
        for (var k = 0; k < across; k++)
        {
            var phase = k * 0.06;
            var lean = 0.12 + 0.02 * k;
            _lines.Add(Line(v =>
            {
                var x = 0.36 + 0.033 * k + lean * Math.Pow(v, 1.7) + 0.02 * Math.Sin(Math.Tau * (v * 1.2 + phase));
                return new Point(x * size.Width, v * 1.02 * size.Height);
            }));
        }
    }

    // The line through point(t) for t from 0 to 1.
    private static Geometry Line(Func<double, Point> point)
    {
        var geometry = new StreamGeometry();
        using var context = geometry.Open();
        context.BeginFigure(point(0), false);
        for (var i = 1; i <= Segments; i++) context.LineTo(point((double)i / Segments));
        context.EndFigure(false);
        return geometry;
    }

    // Full strength in the middle, easing out to nothing: a straight ramp shows its start and end as edges.
    private static GradientStops FadeOut(Color tint, double strength)
    {
        var stops = new GradientStops();
        for (var i = 0; i <= 8; i++)
        {
            var t = i / 8.0;
            var eased = Math.Clamp((t - 0.1) / 0.9, 0, 1);
            stops.Add(new GradientStop(WithAlpha(tint, strength * (1 - eased * eased * (3 - 2 * eased))), t));
        }

        return stops;
    }

    private static Color WithAlpha(Color color, double alpha) =>
        Color.FromArgb((byte)Math.Round(alpha * 255), color.R, color.G, color.B);

    // White noise as alpha only, so it can mask the patches of light. Fixed seed: the same grain on every run.
    private static ImageBrush MakeGrain()
    {
        const int side = 128;
        var random = new Random(7);
        var pixels = new byte[side * side * 4];
        for (var i = 0; i < pixels.Length; i += 4)
            pixels[i] = pixels[i + 1] = pixels[i + 2] = pixels[i + 3] = (byte)random.Next(256); // premultiplied white

        var bitmap = new WriteableBitmap(new PixelSize(side, side), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
        using (var frame = bitmap.Lock())
        {
            for (var row = 0; row < side; row++)
                Marshal.Copy(pixels, row * side * 4, frame.Address + row * frame.RowBytes, side * 4);
        }

        return new ImageBrush(bitmap)
        {
            TileMode = TileMode.Tile,
            DestinationRect = new RelativeRect(0, 0, side, side, RelativeUnit.Absolute),
        };
    }
}