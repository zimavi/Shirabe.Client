using Shirabe.PluginHost;
using Shirabe.PluginHost.Sandbox;

using Xunit;

namespace Shirabe.Tests;

/// <summary>What the manager does when there is no sandbox, on every system.</summary>
public sealed class PluginSandboxTests : PluginHostTestBase
{
    private const string Why = "No sandbox here.";

    [Fact]
    public async Task Without_a_sandbox_a_plugin_does_not_start_until_the_user_allows_it_to_run_without()
    {
        var sandbox = new Unavailable();
        var manager = NewManager(sandbox: sandbox);
        var info = await manager.InstallAsync(Pack());

        await manager.EnableAsync(Id, AllAllowed(info));

        info = manager.Find(Id)!;
        Assert.Equal(PluginStatus.Failed, info.Status);
        Assert.Equal(Why, info.Error);
        Assert.Equal(Why, info.SandboxProblem);
        Assert.True(info.Enabled);
        Assert.False(File.Exists(Path.Combine(_root, "plugin-data", Id, "pid.txt"))); // none of it ran

        await manager.AllowUnsandboxedAsync(Id, true);

        info = manager.Find(Id)!;
        Assert.Equal(PluginStatus.Running, info.Status);
        Assert.Equal(PluginIsolation.Unsandboxed, info.Isolation);
        Assert.Equal(Why, info.SandboxProblem);
        Assert.NotNull(await Ask(Assert.Single(manager.LyricsProviders)));

        await manager.StopAllAsync();
        var again = NewManager(sandbox: sandbox);
        await again.LoadEnabledAsync();
        Assert.Equal(PluginIsolation.Unsandboxed, again.Find(Id)!.Isolation); // remembered

        await again.AllowUnsandboxedAsync(Id, false);
        Assert.Equal(PluginStatus.Failed, again.Find(Id)!.Status);
        Assert.Equal(PluginIsolation.None, again.Find(Id)!.Isolation);
    }

    [Fact]
    public async Task Installing_a_package_asks_again_before_running_without_a_sandbox()
    {
        var manager = NewManager(sandbox: new Unavailable());
        await manager.EnableAsync(Id, AllAllowed(await manager.InstallAsync(Pack())));
        await manager.AllowUnsandboxedAsync(Id, true);
        Assert.Equal(PluginIsolation.Unsandboxed, manager.Find(Id)!.Isolation);

        await manager.InstallAsync(Pack());
        await manager.ReloadAsync(Id);

        var info = manager.Find(Id)!;
        Assert.Equal((PluginStatus.Failed, false, Why), (info.Status, info.AllowsUnsandboxed, info.SandboxProblem));
    }

    [Fact]
    public async Task A_plugin_that_fails_by_itself_is_not_offered_to_run_without_a_sandbox()
    {
        Behave("start-throw");
        var manager = await InstalledAndRunning();

        var info = manager.Find(Id)!;
        Assert.Equal(PluginStatus.Failed, info.Status);
        Assert.Null(info.SandboxProblem);
    }

    [Fact]
    public void The_flatpak_sandbox_hands_over_the_pipes_and_two_folders_and_no_network()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Needs Linux.");
        if (!OperatingSystem.IsLinux()) return; // for the analyzer

        Assert.Equal(
            ["--sandbox", "--no-network", "--watch-bus", "--forward-fd=7", "--forward-fd=9", "--sandbox-expose-path=/d",
                "--sandbox-expose-path-ro=/s", "--env=DOTNET_EnableDiagnostics=0", "/app/runner", "7", "9"],
            FlatpakSandbox.Arguments(new SandboxRequest("/app/runner", "/d", "/s"), "7", "9"));
    }

    [Fact]
    public async Task Removing_a_plugin_lets_go_of_what_the_system_keeps_for_it()
    {
        var sandbox = new Unavailable();
        var manager = NewManager(sandbox: sandbox);
        await manager.InstallAsync(Pack());

        await manager.RemoveAsync(Id, deleteData: false);

        Assert.Equal([Path.Combine(_root, "plugin-data", Id)], sandbox.Forgotten);
    }

    private sealed class Unavailable : IPluginSandbox
    {
        public List<string> Forgotten { get; } = [];

        public bool Restricts => true;

        public RunnerProcess Start(SandboxRequest request) => throw new SandboxUnavailableException(Why);

        public void Forget(string dataFolder) => Forgotten.Add(dataFolder);
    }
}