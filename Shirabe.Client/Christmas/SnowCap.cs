using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Immutable;

namespace Shirabe.Client.Christmas;

/// <summary>
/// The snow on a ledge. Placed just above the top edge of what it lies on (aligned to the top, with a top margin of
/// minus its <see cref="Depth"/>), it moves, fades and is clipped along with it. On something with rounded corners, set
/// <see cref="LedgeRadius"/> to match, and the snow lies along the curve. Clicks pass through. It stays bare
/// unless a <see cref="SnowField"/> is set above it.
/// </summary>
public sealed class SnowCap : Control
{
    public static readonly StyledProperty<double> DepthProperty =
        AvaloniaProperty.Register<SnowCap, double>(nameof(Depth), 10);

    public static readonly StyledProperty<double> LedgeRadiusProperty =
        AvaloniaProperty.Register<SnowCap, double>(nameof(LedgeRadius));

    public static readonly StyledProperty<object?> PileKeyProperty =
        AvaloniaProperty.Register<SnowCap, object?>(nameof(PileKey));

    internal static readonly IBrush Brush = new ImmutableSolidColorBrush(Color.Parse("#E9F0F6"));

    private const double ShakeFades = 0.3; // seconds in which a shake dies down to about a third
    private const double Stillness = 0.02; // a weaker shake has ended

    private readonly ShakeDetector _detector = ShakeDetector.ForLedge();
    private readonly List<Clump> _fallen = [];
    private double _shaking;
    private double _slide;
    private SnowPile _pile = new(Random.Shared);
    private StreamGeometry? _shape; // until the pile changes
    private int _drawn; // the version of the pile that is on screen
    private SnowField? _field;

    static SnowCap() => AffectsMeasure<SnowCap>(DepthProperty);

    public SnowCap() => IsHitTestVisible = false;

    /// <summary>How high the snow can get; also the height of this control.</summary>
    public double Depth
    {
        get => GetValue(DepthProperty);
        set => SetValue(DepthProperty, value);
    }

    /// <summary>The radius of the rounded top corners of what the snow lies on.</summary>
    public double LedgeRadius
    {
        get => GetValue(LedgeRadiusProperty);
        set => SetValue(LedgeRadiusProperty, value);
    }

    /// <summary>
    /// What the snow belongs to, for a ledge whose control is reused for one thing after another, as in a scrolling
    /// grid: set it to the thing shown, and its snow stays with it. Unset, the snow is this control's own.
    /// </summary>
    public object? PileKey
    {
        get => GetValue(PileKeyProperty);
        set => SetValue(PileKeyProperty, value);
    }

    /// <summary>Gets what has fallen on the ledge, while it is shown.</summary>
    public void Update()
    {
        CatchUp();
        if (_pile.Version != _drawn) Redraw(); // also when another cap showing the same pile changed it
    }

    /// <summary>Notices how the ledge moved, and shakes its snow accordingly.</summary>
    /// <param name="time">Seconds on a clock that does not go back.</param>
    /// <param name="jolt">A shake of everything at once, 0 to 1.</param>
    /// <param name="joltDirection">Which way that one slides the snow: -1 left, 1 right.</param>
    public void Move(double time, double seconds, double jolt, double joltDirection)
    {
        if (_field?.Surface is not { } surface || !IsEffectivelyVisible
                                               || this.TranslatePoint(default, surface) is not { } position)
        {
            Still();
            return;
        }

        if (_field.IsSettling) _detector.Reset();
        var (strength, direction) = _detector.Sample(position, time);
        if (strength > 0) _slide = direction;
        if (jolt > 0 && jolt >= strength) _slide = joltDirection;
        _shaking = Math.Max(_shaking * Math.Exp(-seconds / ShakeFades), Math.Max(strength, jolt));
        if (_shaking < Stillness || !_pile.Shake(_shaking, _slide, seconds, _fallen)) return;

        foreach (var clump in _fallen)
        {
            var radius = Math.Clamp(Math.Sqrt(clump.Area / Math.PI), 1.5, 4);
            var y = Bounds.Height + Drop(clump.X, _pile.Width, LedgeRadius) - radius;
            _field.Dropped?.Invoke(position + new Point(clump.X, y), radius, _slide * 40);
        }

        _fallen.Clear();
        Redraw();
    }

    /// <summary>Takes up the pile that belongs on this ledge now.</summary>
    public void TakePile()
    {
        Still(); // a control reused for something else did not move there
        _pile = _field is null ? new SnowPile(Random.Shared)
            : PileKey is { } key ? _field.PileFor(key)
            : _field.NewPile();
        CatchUp();
        Redraw();
    }

    public override void Render(DrawingContext context)
    {
        if (_pile.IsEmpty) return;

        context.DrawGeometry(Brush, null, _shape ??= Shape());
    }

    protected override Size MeasureOverride(Size availableSize) => new(0, Depth);

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        Update();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Join(SnowField.GetCurrent(this));
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        Join(null);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == SnowField.CurrentProperty && VisualRoot is not null)
            Join(SnowField.GetCurrent(this));
        else if (change.Property == PileKeyProperty) TakePile();
    }

    private void Join(SnowField? field)
    {
        if (field == _field) return;

        _field?.Remove(this);
        _field = field;
        _field?.Add(this);
        TakePile(); // a shared pile stays as it is in the field it was left in
    }

    private void Still()
    {
        _detector.Reset();
        _shaking = _slide = 0;
    }

    private void CatchUp()
    {
        if (_field is null || Bounds.Width <= 0 || !IsEffectivelyVisible) return;

        _pile.Resize(Bounds.Width, Depth);
        _pile.GrowTo(_field.Now);
    }

    private void Redraw()
    {
        _shape = null;
        _drawn = _pile.Version;
        InvalidateVisual();
    }

    /// <summary>How far below its flat top a ledge is at <paramref name="x"/>: nothing except on a rounded corner.</summary>
    internal static double Drop(double x, double width, double radius)
    {
        radius = Math.Max(0, Math.Min(radius, width / 2));
        var into = radius - Math.Clamp(Math.Min(x, width - x), 0, radius); // how far into the corner
        return radius - Math.Sqrt(radius * radius - into * into);
    }

    // The ledge is the bottom edge of this control, bending down below it at rounded corners.
    private StreamGeometry Shape()
    {
        var shape = new StreamGeometry();
        using var path = shape.Open();
        var (width, ledge, radius) = (_pile.Width, Bounds.Height, LedgeRadius);
        Point Above(double x, double height) => new(x, ledge + Drop(x, width, radius) - height);

        var heights = _pile.Heights;
        path.BeginFigure(Above(0, 0), true);
        for (var i = 0; i < heights.Length; i++) path.LineTo(Above(_pile.ColumnCenter(i), heights[i]));
        path.LineTo(Above(width, 0));
        for (var i = heights.Length - 1; i >= 0; i--) path.LineTo(Above(_pile.ColumnCenter(i), 0)); // back along the ledge
        path.EndFigure(true);
        return shape;
    }
}