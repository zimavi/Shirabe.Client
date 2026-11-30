namespace Shirabe.Client.Services;

/// <summary>
/// Tells whether the session runs a tiling window manager, which sizes windows itself, so minimise and maximise
/// buttons mean nothing there.
/// </summary>
/// <remarks>
/// Neither X11 nor Wayland has a standard "is tiling" query, so this recognises known names from the session's
/// environment variables. An unknown window manager, or one started without setting them (a bare startx), counts
/// as not tiling and keeps the buttons.
/// </remarks>
public static class TilingWindowManager
{
    private static readonly HashSet<string> Names = new(StringComparer.OrdinalIgnoreCase)
    {
        "awesome", "bspwm", "dwl", "dwm", "herbstluftwm", "hyprland", "i3", "leftwm", "miracle-wm", "niri", "qtile",
        "river", "spectrwm", "sway", "xmonad"
    };

    // Set by the running compositor for its IPC clients, even when the session was started by hand.
    private static readonly string[] SocketVariables =
        ["HYPRLAND_INSTANCE_SIGNATURE", "I3SOCK", "NIRI_SOCKET", "SWAYSOCK"];

    public static bool IsActive { get; } =
        OperatingSystem.IsLinux() && Detect(Environment.GetEnvironmentVariable);

    public static bool Detect(Func<string, string?> variable)
    {
        // The desktop the session says it is wins: a socket variable can be left over from another session in the
        // user's service manager. The value is a colon-separated list, such as "sway:wlroots".
        if (variable("XDG_CURRENT_DESKTOP") is { Length: > 0 } desktop)
            return desktop.Split(':').Any(Names.Contains);

        if (SocketVariables.Any(name => !string.IsNullOrEmpty(variable(name)))) return true;

        // DESKTOP_SESSION can be the path of the session file.
        return new[] { variable("XDG_SESSION_DESKTOP"), variable("DESKTOP_SESSION") }
            .Any(session => Names.Contains(Path.GetFileNameWithoutExtension(session) ?? ""));
    }
}