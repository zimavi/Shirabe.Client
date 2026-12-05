using System.Diagnostics;
using System.Net;
using System.Net.Sockets;

using Shirabe.Client.Services;
using Shirabe.PluginHost;
using Shirabe.PluginHost.Sandbox;

using Xunit;

namespace Shirabe.Tests;

/// <summary>What a plugin in the Windows sandbox cannot do. CI runs these without skips on Windows.</summary>
public sealed class WindowsSandboxTests : PluginHostTestBase
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string DataFolder => Path.Combine(_root, "plugin-data", Id);

    [Theory]
    [InlineData(true)]
    [InlineData(false)] // the same attempts without it, or "blocked" would prove nothing
    public async Task A_plugin_in_the_sandbox_reaches_nothing_but_its_own_folder(bool sandboxed)
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Needs Windows.");
        if (!OperatingSystem.IsWindows()) return; // for the analyzer

        var manager = NewManager(sandbox: sandboxed ? PluginSandbox.ForThisSystem() : PluginSandbox.None);
        var info = await manager.InstallAsync(Pack());
        await manager.EnableAsync(Id, AllAllowed(info));
        Assert.Equal(sandboxed ? PluginIsolation.Sandboxed : PluginIsolation.Unsandboxed, manager.Find(Id)!.Isolation);

        var secret = Path.Combine(_work, "secret.txt");
        File.WriteAllText(secret, "the user's");
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var credential = "tests/" + Guid.NewGuid().ToString("N");
        var store = new WindowsSecretStore();
        store.Write(credential, "secret");
        try
        {
            File.WriteAllLines(Path.Combine(DataFolder, "escape.txt"),
                [secret, Path.Combine(_work, "written.txt"), ((IPEndPoint)listener.LocalEndpoint).Port.ToString(), "Shirabe/" + credential]);
            Behave("lyrics-escape");

            var lines = (await Ask(Assert.Single(manager.LyricsProviders)))!.Text.Split('\n');

            var rest = sandboxed ? "blocked" : "done";
            // Looking up a name needs a network, which the machine that runs the control may not have.
            Assert.Equal(["data=done", $"read={rest}", $"write={rest}", $"connect={rest}", $"start={rest}", $"credential={rest}"],
                lines.Where(line => !line.StartsWith("resolve=", StringComparison.Ordinal)));
            if (sandboxed)
            {
                Assert.Contains("resolve=blocked", lines);
                Assert.False(listener.Pending());
                Assert.False(File.Exists(Path.Combine(_work, "written.txt")));
            }
        }
        finally
        {
            store.Delete(credential);
        }
    }

    [Fact]
    public async Task A_data_folder_turned_into_a_link_is_not_given_to_the_plugin()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Needs Windows.");
        var elsewhere = Directory.CreateDirectory(Path.Combine(_work, "elsewhere")).FullName;
        Directory.CreateDirectory(Path.GetDirectoryName(DataFolder)!);
        using (var link = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{DataFolder}\" \"{elsewhere}\"")
        { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true })!)
        {
            await link.WaitForExitAsync(Ct);
            Assert.Equal(0, link.ExitCode);
        }

        var manager = await InstalledAndRunning();

        var info = manager.Find(Id)!;
        Assert.Equal(PluginStatus.Failed, info.Status);
        Assert.Contains("link", info.Error);
        Assert.Null(info.SandboxProblem); // not a reason to offer running without
        Directory.Delete(DataFolder); // the link, not what it points to
    }

    [Fact]
    public async Task Removing_a_plugin_removes_its_container()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Needs Windows.");
        if (!OperatingSystem.IsWindows()) return;

        var manager = await InstalledAndRunning();
        var container = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Packages",
            WindowsSandbox.ProfileName(DataFolder));
        Assert.True(Directory.Exists(container));

        await manager.RemoveAsync(Id, deleteData: true);

        Assert.False(Directory.Exists(container));
    }

    [Fact]
    public void A_folder_that_holds_more_than_a_program_is_never_opened_to_containers()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Needs Windows.");
        if (!OperatingSystem.IsWindows()) return;

        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        Assert.True(PluginSandbox.IsSharedFolder(@"C:\"));
        Assert.True(PluginSandbox.IsSharedFolder(profile + @"\"));
        Assert.True(PluginSandbox.IsSharedFolder(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory)));
        Assert.True(PluginSandbox.IsSharedFolder(Path.Combine(profile, "Downloads")));
        Assert.True(PluginSandbox.IsSharedFolder(Path.GetDirectoryName(profile)!)); // above the user's folder
        Assert.False(PluginSandbox.IsSharedFolder(Path.Combine(profile, "Downloads", "Shirabe")));
    }
}