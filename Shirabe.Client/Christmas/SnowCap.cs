using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Immutable;

namespace Shirabe.Client.Christmas;

/// <summary>
/// The snow on a ledge. Placed just above the top edge of what it lies on (aligned to the top, with a top margin of
/// minus its <see cref="Depth"/>), it moves, fades and is clipped along with it. Clicks pass through. It stays bare
/// unless a <see cref="SnowField"/> is set above it.
/// </summary>
public sealed class SnowCap : Control
{
    public static readonly StyledProperty<double> DepthProperty =
        AvaloniaProperty.Register<SnowCap, double>(nameof(Depth), 10);

    public static readonly StyledProperty<object?> PileKeyProperty =
        AvaloniaProperty.Register<SnowCap, object?>(nameof(PileKey));

    private static readonly IBrush Brush = new ImmutableSolidColorBrush(Color.Parse("#E9F0F6"));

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

    /// <summary>Takes up the pile that belongs on this ledge now.</summary>
    public void TakePile()
    {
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

    // The ledge is the bottom edge of this control.
    private StreamGeometry Shape()
    {
        var shape = new StreamGeometry();
        using var path = shape.Open();
        var ledge = Bounds.Height;
        path.BeginFigure(new Point(0, ledge), true);
        var heights = _pile.Heights;
        for (var i = 0; i < heights.Length; i++)
            path.LineTo(new Point(_pile.ColumnCenter(i), ledge - heights[i]));
        path.LineTo(new Point(_pile.Width, ledge));
        path.EndFigure(true);
        return shape;
    }
}