using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;

using Shirabe.PluginHost;
using Shirabe.PluginHost.Sandbox;

using Xunit;

namespace Shirabe.Tests;

/// <summary>What a plugin in a sandbox of Linux or macOS cannot do. Each has a class that runs these on it.</summary>
public abstract class UnixSandboxTests : PluginHostTestBase
{
    private protected static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string DataFolder => Path.Combine(_root, "plugin-data", Id);

    /// <summary>Whether this is the system of the sandbox under test, and its name.</summary>
    protected abstract bool Here { get; }

    protected abstract string Needs { get; }

    [Theory]
    [InlineData(true)]
    [InlineData(false)] // the same attempts without it, or "blocked" would prove nothing
    public async Task A_plugin_in_the_sandbox_reaches_nothing_but_its_own_folder(bool sandboxed)
    {
        Assert.SkipUnless(Here, "Needs " + Needs + ".");
        if (OperatingSystem.IsWindows()) return; // for the analyzer

        var manager = NewManager(sandbox: sandboxed ? PluginSandbox.ForThisSystem() : PluginSandbox.None);
        var info = await manager.InstallAsync(Pack());

        // Not under /tmp, which the sandbox replaces: the user's own files.
        var outside = Directory.CreateDirectory(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            ".shirabe-sandbox-test-" + Guid.NewGuid().ToString("N"))).FullName;
        var secret = Path.Combine(outside, Path.GetFileName(outside) + ".secret");
        var held = -1;
        try
        {
            File.WriteAllText(secret, "the user's");
            held = open(secret, 0); // for reading, and without close-on-exec, as a careless library would
            Assert.True(held >= 0);
            Assert.Contains("the user's", await ReadByAChild(held)); // or the runner would have nothing to close

            await manager.EnableAsync(Id, AllAllowed(info));
            Assert.Equal(sandboxed ? PluginIsolation.Sandboxed : PluginIsolation.Unsandboxed, manager.Find(Id)!.Isolation);

            using var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            // A socket the user's session listens on, as the one secrets are asked from.
            var socketPath = Path.Combine(outside, "bus");
            using var bus = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            bus.Bind(new UnixDomainSocketEndPoint(socketPath));
            bus.Listen();

            File.WriteAllLines(Path.Combine(DataFolder, "escape.txt"),
            [
                secret, Path.Combine(outside, "written.txt"), ((IPEndPoint)listener.LocalEndpoint).Port.ToString(), socketPath,
                Path.GetFileName(secret),
            ]);
            Behave("lyrics-escape");

            var lines = (await Ask(Assert.Single(manager.LyricsProviders)))!.Text.Split('\n');

            var rest = sandboxed ? "blocked" : "done";
            // A program can be started, and stays inside. What was held open is closed by the runner either way.
            // Looking up a name needs a network, which the machine that runs the control may not have.
            Assert.Equal(["data=done", $"read={rest}", $"write={rest}", $"connect={rest}", "start=done", $"credential={rest}", "inherited=blocked"],
                lines.Where(line => !line.StartsWith("resolve=", StringComparison.Ordinal)));
            if (sandboxed)
            {
                Assert.Contains("resolve=blocked", lines);
                Assert.False(File.Exists(Path.Combine(outside, "written.txt")));
            }
        }
        finally
        {
            if (held >= 0) close(held);
            Directory.Delete(outside, recursive: true);
        }
    }

    [Fact]
    public async Task A_data_folder_turned_into_a_link_is_not_given_to_the_plugin()
    {
        Assert.SkipUnless(Here, "Needs " + Needs + ".");
        var elsewhere = Directory.CreateDirectory(Path.Combine(_work, "elsewhere")).FullName;
        Directory.CreateDirectory(Path.GetDirectoryName(DataFolder)!);
        Directory.CreateSymbolicLink(DataFolder, elsewhere);

        var manager = await InstalledAndRunning();

        var info = manager.Find(Id)!;
        Assert.Equal(PluginStatus.Failed, info.Status);
        Assert.Contains("link", info.Error);
        Assert.Null(info.SandboxProblem); // not a reason to offer running without
    }

    // The child is given the descriptor, as any program Shirabe starts would be.
    private static async Task<string> ReadByAChild(int descriptor)
    {
        using var child = Process.Start(new ProcessStartInfo("/bin/sh", ["-c", $"cat /dev/fd/{descriptor}"])
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
        })!;
        var read = await child.StandardOutput.ReadToEndAsync(Ct);
        await child.WaitForExitAsync(Ct);
        return read;
    }

    // "libc" alone is not found on every Linux, and the versioned name is not there on macOS.
    private static int open(string path, int flags) =>
        OperatingSystem.IsMacOS() ? MacOpen(path, flags) : LinuxOpen(path, flags);

    private static int close(int descriptor) =>
        OperatingSystem.IsMacOS() ? MacClose(descriptor) : LinuxClose(descriptor);

    [DllImport("libc.so.6", EntryPoint = "open")]
    private static extern int LinuxOpen([MarshalAs(UnmanagedType.LPUTF8Str)] string path, int flags);

    [DllImport("libc.so.6", EntryPoint = "close")]
    private static extern int LinuxClose(int descriptor);

    [DllImport("libSystem.B.dylib", EntryPoint = "open")]
    private static extern int MacOpen([MarshalAs(UnmanagedType.LPUTF8Str)] string path, int flags);

    [DllImport("libSystem.B.dylib", EntryPoint = "close")]
    private static extern int MacClose(int descriptor);
}