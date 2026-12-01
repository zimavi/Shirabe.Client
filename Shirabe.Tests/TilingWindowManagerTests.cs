using Shirabe.Client.Services;

using Xunit;

namespace Shirabe.Tests;

public class TilingWindowManagerTests
{
    [Theory]
    [InlineData("XDG_CURRENT_DESKTOP", "Hyprland", true)]
    [InlineData("XDG_CURRENT_DESKTOP", "sway:wlroots", true)]
    [InlineData("XDG_CURRENT_DESKTOP", "niri", true)]
    [InlineData("XDG_CURRENT_DESKTOP", "GNOME", false)]
    [InlineData("XDG_CURRENT_DESKTOP", "ubuntu:GNOME", false)]
    [InlineData("XDG_CURRENT_DESKTOP", "KDE", false)]
    [InlineData("XDG_CURRENT_DESKTOP", "labwc:wlroots", false)]
    [InlineData("XDG_SESSION_DESKTOP", "i3", true)]
    [InlineData("DESKTOP_SESSION", "/usr/share/wayland-sessions/hyprland.desktop", true)]
    [InlineData("DESKTOP_SESSION", "plasma", false)]
    [InlineData("SWAYSOCK", "/run/user/1000/sway-ipc.sock", true)]
    [InlineData("I3SOCK", "", false)]
    public void It_recognises_the_window_manager_from_one_variable(string name, string value, bool tiling) =>
        Assert.Equal(tiling, TilingWindowManager.Detect(variable => variable == name ? value : null));

    [Fact]
    public void An_empty_environment_is_not_tiling() => Assert.False(TilingWindowManager.Detect(_ => null));

    [Fact]
    public void The_current_desktop_wins_over_a_leftover_socket_variable()
    {
        var environment = new Dictionary<string, string>
        {
            ["XDG_CURRENT_DESKTOP"] = "KDE",
            ["SWAYSOCK"] = "/run/user/1000/sway-ipc.sock"
        };

        Assert.False(TilingWindowManager.Detect(environment.GetValueOrDefault));
    }
}