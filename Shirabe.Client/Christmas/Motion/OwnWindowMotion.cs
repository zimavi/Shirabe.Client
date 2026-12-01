using Avalonia;
using Avalonia.Controls;

namespace Shirabe.Client.Christmas.Motion;

/// <summary>The position the window itself knows: Windows, macOS and X11.</summary>
public sealed class OwnWindowMotion(Window window) : IWindowMotionSource
{
    private bool _started;

    public Point? Position =>
        _started
            ? new Point(window.Position.X / window.DesktopScaling, window.Position.Y / window.DesktopScaling)
            : null;

    public void Start() => _started = true;

    public void Stop() => _started = false;
}