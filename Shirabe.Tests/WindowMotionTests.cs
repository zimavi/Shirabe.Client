using System.Net.Sockets;
using System.Text;

using Avalonia;

using Shirabe.Client.Christmas.Motion;

using Xunit;

namespace Shirabe.Tests;

public class WindowMotionTests
{
    // Cut down from a real answer of Hyprland to j/clients.
    private const string Clients = """
        [{"address":"0x1","mapped":true,"at":[12,60],"size":[941,1008],"floating":false,"class":"kitty","pid":100},
         {"address":"0x2","mapped":true,"at":[-97,202],"size":[1164,724],"floating":true,"class":"Shirabe","pid":200}]
        """;

    [Theory]
    [InlineData(false, "", "", "", "", WindowMotionKind.Window)] // Windows, macOS
    [InlineData(true, "", "", "", "", WindowMotionKind.Window)] // X11
    [InlineData(true, "", "abc", "", "", WindowMotionKind.Window)] // X11, with a variable left from another session
    [InlineData(true, "wayland-1", "abc", "", "Hyprland", WindowMotionKind.Hyprland)]
    [InlineData(true, "wayland-1", "abc", "", "", WindowMotionKind.Hyprland)] // started by hand
    [InlineData(true, "wayland-1", "", "/sway.sock", "sway:wlroots", WindowMotionKind.Sway)]
    [InlineData(true, "wayland-1", "abc", "/sway.sock", "sway", WindowMotionKind.Sway)] // the desktop's name wins
    [InlineData(true, "wayland-0", "abc", "/sway.sock", "KDE", WindowMotionKind.KWin)]
    [InlineData(true, "", "", "", "KDE", WindowMotionKind.Window)] // Plasma on X11
    [InlineData(true, "wayland-0", "", "", "GNOME", WindowMotionKind.None)]
    public void The_source_follows_the_platform(bool linux, string wayland, string hyprland, string sway,
        string desktop, WindowMotionKind expected)
    {
        var variables = new Dictionary<string, string>
        {
            ["WAYLAND_DISPLAY"] = wayland,
            ["HYPRLAND_INSTANCE_SIGNATURE"] = hyprland,
            ["SWAYSOCK"] = sway,
            ["XDG_CURRENT_DESKTOP"] = desktop,
        };

        Assert.Equal(expected, WindowMotion.Select(linux, variables.GetValueOrDefault));
    }

    // Cut down from the shape sway-ipc(7) describes: not captured from a running Sway.
    private const string Tree = """
        {"type":"root","rect":{"x":0,"y":0},"nodes":[
          {"type":"output","rect":{"x":0,"y":0},"nodes":[
            {"type":"workspace","rect":{"x":0,"y":0},
             "nodes":[{"type":"con","pid":100,"rect":{"x":10,"y":20},"nodes":[]}],
             "floating_nodes":[{"type":"floating_con","pid":200,"rect":{"x":300,"y":-40},"nodes":[]}]}]}]}
        """;

    [Theory]
    [InlineData(100, 10, 20)]
    [InlineData(200, 300, -40)]
    public void The_window_of_the_process_is_found_in_Sways_tree(int process, double x, double y) =>
        Assert.Equal(new Point(x, y), SwayMotion.Parse(Encoding.UTF8.GetBytes(Tree), process));

    [Fact]
    public async Task Sway_is_asked_for_its_tree()
    {
        Assert.SkipUnless(Socket.OSSupportsUnixDomainSockets, "No Unix sockets here.");
        var path = Path.Combine(Path.GetTempPath(), $"shirabe-sway-{Guid.NewGuid():N}"[..24]);
        var cancel = TestContext.Current.CancellationToken;
        using var server = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        try
        {
            server.Bind(new UnixDomainSocketEndPoint(path));
            server.Listen();
            var motion = new SwayMotion(path, 200);

            motion.Start();
            using (var connection = await server.AcceptAsync(cancel))
            {
                await using var stream = new NetworkStream(connection);
                var question = new byte[14];
                await stream.ReadExactlyAsync(question, cancel);
                byte[] expected = [.. "i3-ipc"u8, .. BitConverter.GetBytes(0u), .. BitConverter.GetBytes(4u)];
                Assert.Equal(expected, question);

                var tree = Encoding.UTF8.GetBytes(Tree);
                byte[] answer =
                    [.. "i3-ipc"u8, .. BitConverter.GetBytes((uint)tree.Length), .. BitConverter.GetBytes(4u), .. tree];
                await stream.WriteAsync(answer, cancel);
            }

            using (await server.AcceptAsync(cancel)) // asked again, so the first answer has been read
                Assert.Equal(new Point(300, -40), motion.Position);

            motion.Stop();
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData("373.55192906139973;186.5", 373.55192906139973, 186.5)]
    [InlineData("-90;1e-7", -90, 1e-7)]
    public void What_the_script_sends_is_a_position(string text, double x, double y) =>
        Assert.Equal(new Point(x, y), KWinMotion.ParsePosition(text));

    [Theory]
    [InlineData("")]
    [InlineData("12")]
    [InlineData("1;2;3")]
    [InlineData("a;b")]
    [InlineData("NaN;1")]
    public void Anything_else_is_not(string text) => Assert.Null(KWinMotion.ParsePosition(text));

    [Fact]
    public void The_script_names_the_process_and_the_service_it_calls()
    {
        var script = KWinMotion.ScriptFor(4242, "org.shirabe.Client.WindowMotion.p4242");

        Assert.Contains("const PID = 4242;", script);
        Assert.Contains("\"org.shirabe.Client.WindowMotion.p4242\"", script);
        Assert.DoesNotContain("@", script);
    }

    [Fact]
    public void A_window_that_is_not_in_Sways_tree_has_no_place() =>
        Assert.Null(SwayMotion.Parse(Encoding.UTF8.GetBytes(Tree), 300));

    [Fact]
    public void The_window_of_the_process_is_found_in_Hyprlands_answer()
    {
        var answer = Encoding.UTF8.GetBytes(Clients);

        Assert.Equal(new Point(-97, 202), HyprlandMotion.Parse(answer, 200));
        Assert.Null(HyprlandMotion.Parse(answer, 300));
    }

    [Fact]
    public async Task Hyprland_is_asked_until_stopped()
    {
        Assert.SkipUnless(Socket.OSSupportsUnixDomainSockets, "No Unix sockets here.");
        var path = Path.Combine(Path.GetTempPath(), $"shirabe-hypr-{Guid.NewGuid():N}"[..24]);
        var cancel = TestContext.Current.CancellationToken;
        using var server = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        try
        {
            server.Bind(new UnixDomainSocketEndPoint(path));
            server.Listen();
            var motion = new HyprlandMotion(path, 200);

            motion.Start();
            using (var connection = await server.AcceptAsync(cancel))
            {
                var question = new byte[64];
                var length = await connection.ReceiveAsync(question, cancel);
                Assert.Equal("j/clients", Encoding.UTF8.GetString(question, 0, length));
                await connection.SendAsync(Encoding.UTF8.GetBytes(Clients), cancel);
            }

            using (await server.AcceptAsync(cancel)) // asked again, so the first answer has been read
                Assert.Equal(new Point(-97, 202), motion.Position);

            motion.Stop();
            Assert.Null(motion.Position);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task A_compositor_that_cannot_be_reached_only_means_no_position()
    {
        var motion = new HyprlandMotion(Path.Combine(Path.GetTempPath(), "shirabe-no-such-socket"), 200);

        motion.Start();
        await Task.Delay(200, TestContext.Current.CancellationToken);

        Assert.Null(motion.Position);
        motion.Stop();
        motion.Start(); // stays quiet, and does not throw
    }
}