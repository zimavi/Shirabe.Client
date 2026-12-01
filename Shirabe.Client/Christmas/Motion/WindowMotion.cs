using Avalonia.Controls;

using Shirabe.Library;

namespace Shirabe.Client.Christmas.Motion;

public enum WindowMotionKind
{
    /// <summary>Nobody tells: moving the window shakes nothing.</summary>
    None,

    /// <summary>The window system tells the app itself.</summary>
    Window,

    /// <summary>Hyprland is asked.</summary>
    Hyprland,

    /// <summary>Sway is asked.</summary>
    Sway,

    /// <summary>KWin (KDE Plasma) is asked, through a script.</summary>
    KWin,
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

        // A compositor's variable can be left over from another session, so a desktop that names itself wins, as in
        // TilingWindowManager.
        var desktops = variable("XDG_CURRENT_DESKTOP")?.Split(':', StringSplitOptions.RemoveEmptyEntries) ?? [];

        bool Runs(string name, string socketVariable) =>
            !string.IsNullOrEmpty(variable(socketVariable))
            && (desktops.Length == 0 || desktops.Contains(name, StringComparer.OrdinalIgnoreCase));

        if (Runs("Hyprland", "HYPRLAND_INSTANCE_SIGNATURE")) return WindowMotionKind.Hyprland;
        if (Runs("sway", "SWAYSOCK")) return WindowMotionKind.Sway;
        return desktops.Contains("KDE", StringComparer.OrdinalIgnoreCase) ? WindowMotionKind.KWin : WindowMotionKind.None;
    }

    /// <summary>The source for this window on this system, or null when there is none.</summary>
    public static IWindowMotionSource? For(Window window) =>
        Select(OperatingSystem.IsLinux(), Environment.GetEnvironmentVariable) switch
        {
            WindowMotionKind.Window => new OwnWindowMotion(window),
            WindowMotionKind.Hyprland => HyprlandMotion.FromEnvironment(Environment.GetEnvironmentVariable),
            WindowMotionKind.Sway => SwayMotion.FromEnvironment(Environment.GetEnvironmentVariable),
            WindowMotionKind.KWin => KWinMotion.Create(Path.Combine(DataFolder.Locate(), "kwin"),
                Environment.GetEnvironmentVariable),
            _ => null,
        };
}