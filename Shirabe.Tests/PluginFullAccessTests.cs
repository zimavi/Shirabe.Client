using Shirabe.PluginHost;
using Shirabe.Plugins.Packaging;

using Xunit;

namespace Shirabe.Tests;

/// <summary>A plugin that asks to run inside the app: nothing of it runs there before the user accepted.</summary>
public sealed class PluginFullAccessTests : PluginHostTestBase
{
    private string ProcessFile => Path.Combine(_root, "plugin-data", Id, "pid.txt");

    private bool RunsHere() => File.ReadAllText(ProcessFile) == Environment.ProcessId.ToString();

    [Fact]
    public async Task It_does_not_start_until_the_user_accepts_and_stops_when_that_is_withdrawn()
    {
        var manager = NewManager();
        var info = await manager.InstallAsync(PackInProcess());

        await manager.EnableAsync(Id, AllAllowed(info));

        info = manager.Find(Id)!;
        Assert.Equal((PluginStatus.Failed, true, true), (info.Status, info.Enabled, info.NeedsFullAccess));
        Assert.False(File.Exists(ProcessFile)); // none of it ran

        await manager.AllowFullAccessAsync(Id, true);

        info = manager.Find(Id)!;
        Assert.Equal((PluginStatus.Running, PluginIsolation.InProcess, false), (info.Status, info.Isolation, info.NeedsFullAccess));
        Assert.True(RunsHere());

        await manager.StopAllAsync();
        var again = NewManager();
        await again.LoadEnabledAsync();
        Assert.Equal(PluginIsolation.InProcess, again.Find(Id)!.Isolation); // remembered

        await again.AllowFullAccessAsync(Id, false);

        info = again.Find(Id)!;
        Assert.Equal((PluginStatus.Failed, PluginIsolation.None, true), (info.Status, info.Isolation, info.NeedsFullAccess));
        Assert.Empty(again.LyricsProviders);
    }

    [Fact]
    public async Task An_update_that_newly_asks_does_not_load_until_it_is_accepted()
    {
        var manager = await InstalledAndRunning();
        Assert.False(RunsHere());

        await manager.InstallAsync(PackInProcess());
        Assert.Equal(PluginStatus.Running, manager.Find(Id)!.Status); // the old copy, until it is reloaded
        File.Delete(ProcessFile);
        await manager.ReloadAsync(Id);

        var info = manager.Find(Id)!;
        Assert.Equal((PluginStatus.Failed, true), (info.Status, info.NeedsFullAccess));
        Assert.False(File.Exists(ProcessFile));
    }

    [Fact]
    public async Task Installing_a_package_asks_again_even_when_it_asked_before()
    {
        var manager = await InstalledAndRunning(inProcess: true);

        await manager.InstallAsync(PackInProcess());

        Assert.False(manager.Find(Id)!.AllowsFullAccess);
        Assert.False(NewManager().Find(Id)!.AllowsFullAccess); // saved
        File.Delete(ProcessFile);
        await manager.ReloadAsync(Id);
        var info = manager.Find(Id)!;
        Assert.Equal((PluginStatus.Failed, true), (info.Status, info.NeedsFullAccess));
        Assert.False(File.Exists(ProcessFile));
    }

    [Fact]
    public async Task A_developer_folder_keeps_the_answer_while_it_asks_and_loses_it_when_it_stops()
    {
        var folder = Path.Combine(_work, "dev");
        CopyFolder(Fixture, folder);
        var manifestFile = Path.Combine(folder, "plugin.json");
        var quiet = File.ReadAllText(manifestFile);
        Assert.True(PluginManifest.TryParse(quiet, out var manifest, out _));
        var asking = Copy(manifest, isolation: PluginManifest.InProcessIsolation).ToJson();
        File.WriteAllText(manifestFile, asking);
        var manager = NewManager();
        await manager.EnableAsync(Id, AllAllowed(manager.AddDeveloperFolder(folder)));
        await manager.AllowFullAccessAsync(Id, true);

        await manager.ReloadAsync(Id); // as after another build
        Assert.Equal(PluginIsolation.InProcess, manager.Find(Id)!.Isolation);

        File.WriteAllText(manifestFile, quiet);
        await manager.ReloadAsync(Id);
        Assert.False(manager.Find(Id)!.AllowsFullAccess);
        Assert.NotEqual(PluginIsolation.InProcess, manager.Find(Id)!.Isolation);

        File.WriteAllText(manifestFile, asking);
        await manager.ReloadAsync(Id);
        Assert.True(manager.Find(Id)!.NeedsFullAccess);
    }

    [Fact]
    public async Task It_cannot_be_allowed_to_a_plugin_that_does_not_ask()
    {
        var manager = await InstalledAndRunning();

        await Assert.ThrowsAsync<InvalidOperationException>(() => manager.AllowFullAccessAsync(Id, true));

        Assert.False(manager.Find(Id)!.AllowsFullAccess);
    }
}