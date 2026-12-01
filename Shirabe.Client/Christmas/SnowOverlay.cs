using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Immutable;

using Shirabe.Client.Christmas.Motion;

namespace Shirabe.Client.Christmas;

/// <summary>
/// Snow falling over whatever is below; clicks pass through. It moves only while it can be seen: not when hidden (the
/// "Snow" setting), and not while the window is minimised or in the tray. It also drives the snow gathering on the
/// ledges of its <see cref="Field"/>, shakes them when its own size changes or the window is moved, and draws what
/// falls off them.
/// </summary>
public sealed class SnowOverlay : Control
{
    /// <summary>See <see cref="SnowField.IsCovered"/>.</summary>
    public static readonly StyledProperty<bool> LedgesCoveredProperty =
        AvaloniaProperty.Register<SnowOverlay, bool>(nameof(LedgesCovered));

    // A decoration does not need every display frame; half as often again behind another window.
    private static readonly TimeSpan ActiveStep = TimeSpan.FromSeconds(1.0 / 30);
    private static readonly TimeSpan InactiveStep = TimeSpan.FromSeconds(1.0 / 15);
    private static readonly TimeSpan Tolerance = TimeSpan.FromMilliseconds(4); // display frames are not exact
    private static readonly TimeSpan LongestStep = TimeSpan.FromMilliseconds(100); // after a stall, no leap

    // Small flakes fainter than big ones, which reads as depth.
    private static readonly IBrush[] Brushes =
    [
        new ImmutableSolidColorBrush(Colors.White, 0.35),
        new ImmutableSolidColorBrush(Colors.White, 0.5),
        new ImmutableSolidColorBrush(Colors.White, 0.7),
    ];

    private readonly Snowfall _snow = new(Random.Shared);
    private TopLevel? _topLevel;
    private TimeSpan? _lastStep;
    private bool _frameRequested;
    private Size? _size; // at the last step
    private readonly ShakeDetector _windowShake = ShakeDetector.ForWindow();
    private IWindowMotionSource? _motion; // null where nothing tells where the window is
    private double _clock; // seconds of snowing, for the window's shake

    public SnowOverlay()
    {
        IsHitTestVisible = false;
        Field.Surface = this;
        Field.Dropped = (at, radius, speedX) => _snow.Drop(at.X, at.Y, radius, speedX);
    }

    /// <summary>The ledges this snow gathers on; set it as <c>SnowField.Current</c> above them.</summary>
    public SnowField Field { get; } = new();

    public bool LedgesCovered
    {
        get => GetValue(LedgesCoveredProperty);
        set => SetValue(LedgesCoveredProperty, value);
    }

    public override void Render(DrawingContext context)
    {
        foreach (var flake in _snow.Flakes)
        {
            var depth = (flake.Radius - Snowfall.MinRadius) / (Snowfall.MaxRadius - Snowfall.MinRadius);
            var brush = Brushes[Math.Min(Brushes.Length - 1, (int)(depth * Brushes.Length))];
            context.DrawEllipse(brush, null, new Point(flake.X, flake.Y), flake.Radius, flake.Radius);
        }

        DrawLumps(context);
    }

    // Lumps of settled snow look like the piles they come from.
    private void DrawLumps(DrawingContext context)
    {
        foreach (var lump in _snow.Lumps)
            context.DrawEllipse(SnowCap.Brush, null, new Point(lump.X, lump.Y), lump.Radius, lump.Radius);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _topLevel = TopLevel.GetTopLevel(this);
        if (_topLevel is not null) _topLevel.PropertyChanged += OnTopLevelChanged;
        if (_topLevel is Window window) _motion = WindowMotion.For(window);
        RequestFrame();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        if (_topLevel is not null) _topLevel.PropertyChanged -= OnTopLevelChanged;
        _motion?.Stop();
        _motion = null;
        _topLevel = null;
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == LedgesCoveredProperty) Field.IsCovered = LedgesCovered;
        if (change.Property != IsVisibleProperty) return;

        if (!IsVisible)
        {
            _snow.Clear();
            Field.Clear();
        }

        RequestFrame();
    }

    private void OnTopLevelChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == IsVisibleProperty || e.Property == Window.WindowStateProperty) RequestFrame();
    }

    private bool CanBeSeen =>
        IsEffectivelyVisible && _topLevel is { IsVisible: true }
                             && _topLevel is not Window { WindowState: WindowState.Minimized };

    // Frames come from the display, as in LyricsView; none are asked for while nothing can be seen.
    private void RequestFrame()
    {
        if (_frameRequested || _topLevel is null) return;

        if (!CanBeSeen)
        {
            _lastStep = null;
            _motion?.Stop();
            return;
        }

        _motion?.Start();
        _frameRequested = true;
        _topLevel.RequestAnimationFrame(OnFrame);
    }

    private void OnFrame(TimeSpan time)
    {
        _frameRequested = false;
        if (!CanBeSeen)
        {
            _lastStep = null;
            _motion?.Stop();
            return;
        }

        // After a start or a time out of sight, nothing is known about how things moved.
        if (_lastStep is null)
        {
            _size = null;
            _windowShake.Reset();
            Field.Settle();
        }

        var wanted = _topLevel is Window { IsActive: false } ? InactiveStep : ActiveStep;
        var elapsed = time - (_lastStep ?? time);
        if (_lastStep is null || elapsed >= wanted - Tolerance)
        {
            _lastStep = time;
            var seconds = (elapsed < LongestStep ? elapsed : LongestStep).TotalSeconds;
            _snow.Resize(Bounds.Width, Bounds.Height);
            JoltOnResize(seconds);
            JoltOnMove(seconds);
            Field.Step(seconds);
            _snow.Step(seconds);
            InvalidateVisual();
        }

        RequestFrame();
    }

    private void JoltOnMove(double seconds)
    {
        _clock += seconds;
        if (_motion?.Position is not { } position)
        {
            _windowShake.Reset();
            return;
        }

        var (strength, direction) = _windowShake.Sample(position, _clock);
        if (strength > 0) Field.Jolt(strength, direction);
    }

    private void JoltOnResize(double seconds)
    {
        var size = Bounds.Size;
        if (_size is { } before && before != size && seconds > 0)
        {
            Field.Settle();
            Field.Jolt(ShakeDetector.Resize(
                Math.Abs(size.Width - before.Width) + Math.Abs(size.Height - before.Height), seconds));
        }

        _size = size;
    }
}