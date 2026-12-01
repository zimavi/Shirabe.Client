using Avalonia.Controls;

namespace Shirabe.Client.Christmas.Motion;

public enum WindowMotionKind
{
    /// <summary>Nobody tells: moving the window shakes nothing.</summary>
    None,

    /// <summary>The window system tells the app itself.</summary>
    Window,

    /// <summary>Hyprland is asked.</summary>
    Hyprland,
}

/// <summary>Picks who can tell where the window is.</summary>
public static class WindowMotion
{
    /// <remarks>
    /// Wayland does not tell an application where its window is, so there only a compositor that can be asked helps.
    /// An X11 window under such a session (XWayland) is not told the truth either.
    /// </remarks>
    public static WindowMotionKind Select(bool linux, Func<string, string?> variable)
    {
        if (!linux || string.IsNullOrEmpty(variable("WAYLAND_DISPLAY"))) return WindowMotionKind.Window;

        return string.IsNullOrEmpty(variable("HYPRLAND_INSTANCE_SIGNATURE"))
            ? WindowMotionKind.None
            : WindowMotionKind.Hyprland;
    }

    /// <summary>The source for this window on this system, or null when there is none.</summary>
    public static IWindowMotionSource? For(Window window) =>
        Select(OperatingSystem.IsLinux(), Environment.GetEnvironmentVariable) switch
        {
            WindowMotionKind.Window => new OwnWindowMotion(window),
            WindowMotionKind.Hyprland => HyprlandMotion.FromEnvironment(Environment.GetEnvironmentVariable),
            _ => null,
        };
}