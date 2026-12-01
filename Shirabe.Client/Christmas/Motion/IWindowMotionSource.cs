using Avalonia;

namespace Shirabe.Client.Christmas.Motion;

/// <summary>
/// Where the window is on the screen, so that moving it can shake the snow. Who can tell depends on the platform, see
/// <see cref="WindowMotion"/>.
/// </summary>
public interface IWindowMotionSource
{
    /// <summary>
    /// The window's position in device-independent pixels, as last learnt; null while it is not known. Read on the UI
    /// thread.
    /// </summary>
    Point? Position { get; }

    /// <summary>Begins to follow the window. Does nothing when already following. Never throws.</summary>
    void Start();

    /// <summary>Stops following; <see cref="Position"/> is null until started again. May be started again.</summary>
    void Stop();
}