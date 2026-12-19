using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Rendering;
using Avalonia.VisualTree;

using Shirabe.Core.Playback;

namespace Shirabe.Client.Views;

/// <summary>
/// Draws the section over the seek bar, with a grip at each end to drag. Shift and drag across the bar makes a new one.
/// Sits in the same cell as the slider, and takes the pointer only at the grips and on Shift, so everything else still seeks.
/// Raises <see cref="Committed"/> when a drag is let go; the section itself is changed by whoever listens.
/// </summary>
public sealed class SectionRange : Control, ICustomHitTest
{
    public static readonly StyledProperty<PlaybackSection?> SectionProperty =
        AvaloniaProperty.Register<SectionRange, PlaybackSection?>(nameof(Section));

    /// <summary>The length of the song in seconds; 0 while nothing is loaded.</summary>
    public static readonly StyledProperty<double> LengthProperty = AvaloniaProperty.Register<SectionRange, double>(nameof(Length));

    private const double GripWidth = 4;
    private const double GrabDistance = 8;

    private InputElement? _parent;
    private (double Start, double End)? _drag;
    private bool _creating;
    private bool _movingStart;
    private double _anchor;

    static SectionRange()
    {
        AffectsRender<SectionRange>(SectionProperty, LengthProperty);
    }

    public SectionRange()
    {
        Cursor = new Cursor(StandardCursorType.SizeWestEast);
    }

    public PlaybackSection? Section
    {
        get => GetValue(SectionProperty);
        set => SetValue(SectionProperty, value);
    }

    public double Length
    {
        get => GetValue(LengthProperty);
        set => SetValue(LengthProperty, value);
    }

    /// <summary>A drag was let go on a usable range: start and end, and whether it was drawn new (Shift) or an end moved.</summary>
    public event EventHandler<(TimeSpan Start, TimeSpan End, bool IsNew)>? Committed;

    // What is shown: the drag while there is one, else the section.
    private (double Start, double End)? Shown =>
        _drag ?? (Section is { } s ? (s.Start.TotalSeconds, s.End.TotalSeconds) : null);

    private double X(double seconds) => SectionGeometry.XOf(seconds, Bounds.Width, Length);

    bool ICustomHitTest.HitTest(Point point)
    {
        if (Section is not { } section || Length <= 0 || point.Y < 0 || point.Y > Bounds.Height) return false;

        return Math.Abs(point.X - X(section.Start.TotalSeconds)) <= GrabDistance
               || Math.Abs(point.X - X(section.End.TotalSeconds)) <= GrabDistance;
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        // Tunnelling: the slider under this would take the press first and seek.
        _parent = this.GetVisualParent() as InputElement;
        _parent?.AddHandler(PointerPressedEvent, OnShiftPressed, RoutingStrategies.Tunnel);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _parent?.RemoveHandler(PointerPressedEvent, OnShiftPressed);
        _parent = null;
    }

    private void OnShiftPressed(object? sender, PointerPressedEventArgs e)
    {
        if (Length <= 0 || !e.KeyModifiers.HasFlag(KeyModifiers.Shift)) return;
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed || !new Rect(Bounds.Size).Contains(e.GetPosition(this))) return;

        _creating = true;
        _anchor = SectionGeometry.SecondsAt(e.GetPosition(this).X, Bounds.Width, Length);
        _drag = (_anchor, _anchor);
        e.Pointer.Capture(this);
        e.Handled = true;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (_drag is not null || Section is not { } section || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;

        var x = e.GetPosition(this).X;
        _movingStart = Math.Abs(x - X(section.Start.TotalSeconds)) <= Math.Abs(x - X(section.End.TotalSeconds));
        _creating = false;
        _drag = (section.Start.TotalSeconds, section.End.TotalSeconds);
        e.Pointer.Capture(this);
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_drag is not { } drag) return;

        var at = SectionGeometry.SecondsAt(e.GetPosition(this).X, Bounds.Width, Length);
        _drag = _creating
            ? SectionGeometry.Between(_anchor, at)
            : SectionGeometry.MoveEnd(_movingStart, drag.Start, drag.End, at, Length);
        InvalidateVisual();
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_drag is not { } range) return;

        _drag = null;
        e.Pointer.Capture(null);
        InvalidateVisual();

        var unchanged = Section is { } s && s.Start.TotalSeconds == range.Start && s.End.TotalSeconds == range.End;
        if (SectionGeometry.IsUsable(range) && !unchanged)
            Committed?.Invoke(this, (TimeSpan.FromSeconds(range.Start), TimeSpan.FromSeconds(range.End), _creating));
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        if (_drag is null) return;

        _drag = null; // taken away (the window lost focus...): nothing is changed
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        if (Shown is not { } range || Length <= 0) return;

        var brush = this.TryFindResource("TextPrimaryBrush", ActualThemeVariant, out var found) && found is IBrush b
            ? b
            : Brushes.White;
        var (x1, x2) = (X(range.Start), X(range.End));
        var middle = Bounds.Height / 2;

        // Dimmed while the section is off, but still there to drag.
        using var dim = context.PushOpacity(_drag is not null || Section is { Enabled: true } ? 1 : 0.4);
        using (context.PushOpacity(0.5))
            context.DrawRectangle(brush, null, new RoundedRect(new Rect(x1, middle - 3, Math.Max(0, x2 - x1), 6), 3));
        foreach (var x in (double[])[x1, x2])
            context.DrawRectangle(brush, null, new RoundedRect(new Rect(x - GripWidth / 2, middle - 7, GripWidth, 14), 2));
    }
}