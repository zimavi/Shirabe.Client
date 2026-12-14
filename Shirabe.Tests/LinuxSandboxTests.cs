using Shirabe.PluginHost;
using Shirabe.PluginHost.Sandbox;

using Xunit;

namespace Shirabe.Tests;

/// <summary>What a plugin in the Linux sandbox cannot do. CI runs these without skips on Linux.</summary>
public sealed class LinuxSandboxTests : UnixSandboxTests
{
    protected override bool Here => OperatingSystem.IsLinux();

    protected override string Needs => "Linux";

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
}