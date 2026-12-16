using System.Globalization;

using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Transformation;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace Shirabe.Client.Immersive;

// The controls and the pointer go out of sight while nothing is done (see IdleFade and ".idle" in Controls.axaml),
// and the cover and title move to the middle. Over a video the title goes too, and the caption moves to the foot.
public partial class ImmersiveView
{
    private const double TitleBarHeight = 40;

    private readonly IdleFade _idle = new();
    private readonly DispatcherTimer _idleTimer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private TopLevel? _input;
    private Point? _pointer;
    private bool _pressed;
    private double _shift;

    private static TimeSpan Now => TimeSpan.FromMilliseconds(Environment.TickCount64);

    private void WatchInput()
    {
        _idleTimer.Tick += (_, _) => UpdateIdle();
        // On the window: the title bar belongs to the same surface, and keys may go to nothing in particular.
        AttachedToVisualTree += (_, _) =>
        {
            _input = TopLevel.GetTopLevel(this);
            _input?.AddHandler(PointerMovedEvent, OnPointerActivity, RoutingStrategies.Tunnel, true);
            _input?.AddHandler(PointerPressedEvent, OnPressed, RoutingStrategies.Tunnel, true);
            _input?.AddHandler(PointerReleasedEvent, OnReleased, RoutingStrategies.Tunnel, true);
            _input?.AddHandler(PointerWheelChangedEvent, OnOtherActivity, RoutingStrategies.Tunnel, true);
            _input?.AddHandler(KeyDownEvent, OnOtherActivity, RoutingStrategies.Tunnel, true);
        };
        DetachedFromVisualTree += (_, _) =>
        {
            _input?.RemoveHandler(PointerMovedEvent, OnPointerActivity);
            _input?.RemoveHandler(PointerPressedEvent, OnPressed);
            _input?.RemoveHandler(PointerReleasedEvent, OnReleased);
            _input?.RemoveHandler(PointerWheelChangedEvent, OnOtherActivity);
            _input?.RemoveHandler(KeyDownEvent, OnOtherActivity);
            _input = null;
            _idleTimer.Stop();
        };
    }

    // Runs only while immersive mode is open.
    private void StartOrStopIdle(bool open)
    {
        _pressed = false;
        _idle.Activity(Now);
        if (open) _idleTimer.Start();
        else _idleTimer.Stop();
        SetIdle(false);
    }

    private void OnPointerActivity(object? sender, PointerEventArgs e)
    {
        // A move is also reported when what is under a resting pointer changes.
        var position = e.GetPosition(_input);
        if (position == _pointer) return;

        _pointer = position;
        Wake();
    }

    private void OnPressed(object? sender, PointerPressedEventArgs e)
    {
        _pressed = true;
        Wake();
    }

    private void OnReleased(object? sender, PointerReleasedEventArgs e)
    {
        _pressed = false;
        Wake();
    }

    private void OnOtherActivity(object? sender, RoutedEventArgs e) => Wake();

    private void Wake()
    {
        if (_model is not { IsOpen: true }) return;

        _idle.Activity(Now);
        SetIdle(false);
    }

    private void UpdateIdle() => SetIdle(_idle.IsIdle(Now, IsHeld()));

    // What the person is in the middle of, or may be reading.
    private bool IsHeld() =>
        _model is not { Player.IsPlaying: true }
        || _pressed // dragging a slider, say
        || Controls.IsPointerOver
        || ViewSwitch.IsPointerOver
        || (_input?.IsPointerOver == true && _pointer is { Y: < TitleBarHeight })
        || Controls.GetVisualDescendants().OfType<Button>().Any(b => b.Flyout is FlyoutBase { IsOpen: true })
        || (_input?.FocusManager?.GetFocusedElement() is Control focused
            && focused.Classes.Contains(":focus-visible")
            && (Controls.IsVisualAncestorOf(focused) || ViewSwitch.IsVisualAncestorOf(focused)));

    private void SetIdle(bool idle)
    {
        Classes.Set("idle", idle);
        if (_model is not null) _model.IsIdle = idle;
        Centre(idle);
    }

    // What stays in sight moves to the middle. A transform, so that nothing is laid out again.
    private void Centre(bool idle)
    {
        var margin = NowPlaying.Margin;
        var shift = !idle ? 0
            : _model is { IsVideoShown: true } ? Info.Bounds.Height // all of it is out of sight
            : ImmersiveLayout.IdleShift(Controls.Bounds.Height, (margin.Top - margin.Bottom) / 2);
        if (shift == _shift) return; // setting it again would restart the transition

        _shift = shift;
        NowPlaying.RenderTransform = TransformOperations.Parse(
            string.Create(CultureInfo.InvariantCulture, $"translateY({shift}px)"));
    }
}