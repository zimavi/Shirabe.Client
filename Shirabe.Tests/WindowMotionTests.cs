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
    [InlineData(false, "", "", WindowMotionKind.Window)] // Windows, macOS
    [InlineData(true, "", "", WindowMotionKind.Window)] // X11
    [InlineData(true, "", "abc", WindowMotionKind.Window)] // X11, with a variable left from another session
    [InlineData(true, "wayland-1", "abc", WindowMotionKind.Hyprland)]
    [InlineData(true, "wayland-0", "", WindowMotionKind.None)]
    public void The_source_follows_the_platform(bool linux, string wayland, string hyprland, WindowMotionKind expected) =>
        Assert.Equal(expected, WindowMotion.Select(linux,
            name => name == "WAYLAND_DISPLAY" ? wayland : name == "HYPRLAND_INSTANCE_SIGNATURE" ? hyprland : null));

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