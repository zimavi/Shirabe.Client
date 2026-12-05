using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;

using Shirabe.PluginHost;
using Shirabe.PluginHost.Sandbox;

using Xunit;

namespace Shirabe.Tests;

/// <summary>What a plugin in the Linux sandbox cannot do. CI runs these without skips on Linux.</summary>
public sealed class LinuxSandboxTests : PluginHostTestBase
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string DataFolder => Path.Combine(_root, "plugin-data", Id);

    [Theory]
    [InlineData(true)]
    [InlineData(false)] // the same attempts without it, or "blocked" would prove nothing
    public async Task A_plugin_in_the_sandbox_reaches_nothing_but_its_own_folder(bool sandboxed)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Needs Linux.");
        if (!OperatingSystem.IsLinux()) return; // for the analyzer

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
            Assert.Contains(secret, await OpenFilesOfAChild()); // or the runner would have nothing to close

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
    public async Task A_runner_outlives_the_thread_that_asked_for_it()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Needs Linux.");
        if (!OperatingSystem.IsLinux()) return;

        var data = Directory.CreateDirectory(Path.Combine(_work, "data-folder")).FullName;
        var shadow = Directory.CreateDirectory(Path.Combine(_work, "shadow")).FullName;
        RunnerProcess? runner = null;
        var thread = new Thread(() =>
            runner = PluginSandbox.ForThisSystem().Start(new SandboxRequest(RemotePlugin.DefaultRunnerPath, data, shadow)));
        thread.Start();
        thread.Join();

        using var started = runner!;
        using var enough = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => started.WaitForExitAsync(enough.Token));

        started.Kill();
        await started.WaitForExitAsync(Ct);
    }

    [Fact]
    public async Task A_data_folder_turned_into_a_link_is_not_given_to_the_plugin()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Needs Linux.");
        var elsewhere = Directory.CreateDirectory(Path.Combine(_work, "elsewhere")).FullName;
        Directory.CreateDirectory(Path.GetDirectoryName(DataFolder)!);
        Directory.CreateSymbolicLink(DataFolder, elsewhere);

        var manager = await InstalledAndRunning();

        var info = manager.Find(Id)!;
        Assert.Equal(PluginStatus.Failed, info.Status);
        Assert.Contains("link", info.Error);
        Assert.Null(info.SandboxProblem); // not a reason to offer running without
    }

    [Fact]
    public void A_folder_that_holds_more_than_a_program_is_never_shown_to_a_plugin()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Needs Linux.");
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        Assert.True(PluginSandbox.IsSharedFolder("/"));
        Assert.True(PluginSandbox.IsSharedFolder(Path.GetDirectoryName(home)!));
        Assert.True(PluginSandbox.IsSharedFolder(home + "/"));
        Assert.True(PluginSandbox.IsSharedFolder(Path.Combine(home, "Downloads")));
        Assert.False(PluginSandbox.IsSharedFolder(Path.Combine(home, "Downloads", "Shirabe")));
        Assert.False(PluginSandbox.IsSharedFolder("/opt/shirabe"));
    }

    private static async Task<string> OpenFilesOfAChild()
    {
        using var child = Process.Start(new ProcessStartInfo("/bin/sh", ["-c", "ls -l /proc/self/fd"])
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
        })!;
        var listed = await child.StandardOutput.ReadToEndAsync(Ct);
        await child.WaitForExitAsync(Ct);
        return listed;
    }

    [DllImport("libc.so.6")]
    private static extern int open([MarshalAs(UnmanagedType.LPUTF8Str)] string path, int flags);

    [DllImport("libc.so.6")]
    private static extern int close(int descriptor);
}