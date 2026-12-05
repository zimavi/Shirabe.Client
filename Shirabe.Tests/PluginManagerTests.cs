using Shirabe.PluginHost;
using Shirabe.Plugins;
using Shirabe.Plugins.Packaging;

using Xunit;

namespace Shirabe.Tests;

/// <summary>
/// The plugin host with a real plugin (Shirabe.Tests.Plugins/TestPlugin) loaded from disk, run in a runner process as in
/// the app; what is about unloading from memory is tested with the plugin loaded in this process.
/// </summary>
public sealed class PluginManagerTests : PluginHostTestBase
{
    [Fact]
    public async Task An_installed_plugin_is_disabled_and_every_permission_is_pending()
    {
        var manager = NewManager();

        var info = await manager.InstallAsync(Pack());

        Assert.Equal(Id, info.Id);
        Assert.Equal("Test plugin", info.Name);
        Assert.False(info.Enabled);
        Assert.Equal(PluginStatus.Disabled, info.Status);
        Assert.Empty(info.Answers);
        Assert.Contains("network:example.com", info.PendingPermissions);
        Assert.Equal(info.Manifest!.Permissions.Count + 1, info.PendingPermissions.Count);
        Assert.True(File.Exists(Path.Combine(_root, "plugins", Id, "plugin.json")));
        Assert.Empty(manager.LyricsProviders);
    }

    [Fact]
    public async Task A_package_for_another_plugin_api_is_refused_and_nothing_is_installed()
    {
        var manager = NewManager();

        var error = await Assert.ThrowsAsync<InvalidPackageException>(() => manager.InstallAsync(Pack(m => Copy(m, api: "9.9"))));

        Assert.Contains("9.9", error.Problems[0]);
        Assert.Empty(manager.Plugins);
        Assert.False(Directory.Exists(Path.Combine(_root, "plugins", Id)));
        Assert.Empty(Directory.GetDirectories(Path.Combine(_root, "plugins"))); // no temporary folder left
    }

    [Fact]
    public async Task Enabling_runs_the_plugin_in_its_own_context_and_remembers_the_answers()
    {
        var manager = NewManager();
        var info = await manager.InstallAsync(Pack());

        var answers = AllAllowed(info);
        answers[PluginPermissions.Notifications] = false;
        await manager.EnableAsync(Id, answers);

        var running = manager.Find(Id)!;
        Assert.Equal(PluginStatus.Running, running.Status);
        Assert.Empty(running.PendingPermissions);
        Assert.True(running.Answers[PluginPermissions.LyricsProvide]);
        Assert.False(running.Answers[PluginPermissions.Notifications]);

        var provider = Assert.Single(manager.LyricsProviders);
        Assert.Equal("Test plugin", provider.PluginName);
        var lyrics = (await Ask(provider))!.Text.Split('|');
        Assert.Equal("Song", lyrics[0]);
        Assert.Equal(Id, lyrics[1]); // its own Shirabe.Metadata is loaded into the plugin's context ...
        Assert.Equal("Default", lyrics[2]); // ... while the contract is the app's own
        Assert.Equal("0.1.1.0", lyrics[3]); // an older version than the app's, side by side with it
        Assert.Equal("hi", lyrics[4]); // the plugin reads its own setting (the default, as the user set none)
    }

    // An interface thread that is blocked waiting (as at exit): whatever is posted to it never runs.
    private sealed class BlockedContext : SynchronizationContext
    {
        public override void Post(SendOrPostCallback d, object? state)
        {
        }
    }

    [Fact]
    public async Task Stopping_does_not_run_the_plugin_on_the_callers_thread()
    {
        var manager = await InstalledAndRunning();
        var previous = SynchronizationContext.Current;
        Task stopping;
        SynchronizationContext.SetSynchronizationContext(new BlockedContext());
        try
        {
            stopping = manager.StopAllAsync();
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
        }

        await stopping.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        Assert.Contains("stopped", File.ReadAllLines(Path.Combine(_root, "plugin-data", Id, "events.txt")));
    }

    [Fact]
    public async Task Answers_survive_a_restart_and_enabled_plugins_start_again()
    {
        var first = await InstalledAndRunning();
        first.SetPermission(Id, PluginPermissions.LyricsProvide, false);
        await first.StopAllAsync();

        var second = NewManager();
        Assert.Equal(PluginStatus.Disabled, second.Find(Id)!.Status);
        PluginStatus? lastAnnounced = null;
        second.Changed += (_, _) => lastAnnounced = second.Find(Id)!.Status;
        await second.LoadEnabledAsync();

        Assert.Equal(PluginStatus.Running, lastAnnounced); // the page learns the result, not just "Starting"
        var info = second.Find(Id)!;
        Assert.Equal(PluginStatus.Running, info.Status);
        Assert.False(info.Answers[PluginPermissions.LyricsProvide]);
        Assert.True(info.Answers[PluginPermissions.QueueEdit]);
        Assert.Empty(second.LyricsProviders); // denied: never asked
    }

    [Fact]
    public async Task Revoking_a_permission_stops_the_provider_at_once_and_granting_brings_it_back()
    {
        var manager = await InstalledAndRunning();
        var provider = Assert.Single(manager.LyricsProviders);

        manager.SetPermission(Id, PluginPermissions.LyricsProvide, false);

        Assert.Empty(manager.LyricsProviders);
        Assert.Null(await Ask(provider)); // a provider fetched earlier is not called either

        manager.SetPermission(Id, PluginPermissions.LyricsProvide, true);
        Assert.NotNull(await Ask(Assert.Single(manager.LyricsProviders)));
    }

    [Fact]
    public async Task Disabling_unloads_a_well_behaved_plugin_completely()
    {
        var manager = await InstalledAndRunning(inProcess: true);

        await manager.DisableAsync(Id);

        var info = manager.Find(Id)!;
        Assert.Equal(PluginStatus.Disabled, info.Status);
        Assert.False(info.Enabled);
        Assert.Empty(manager.LyricsProviders);
        Assert.Empty(Directory.GetDirectories(Path.Combine(_root, "plugin-cache"))); // the loaded copy is deleted

        await manager.EnableAsync(Id); // and it can load again, in the same session
        Assert.Equal(PluginStatus.Running, manager.Find(Id)!.Status);
    }

    [Fact]
    public async Task A_plugin_that_keeps_itself_alive_cannot_be_unloaded_until_restart()
    {
        Behave("leak");
        var manager = await InstalledAndRunning(inProcess: true);
        Assert.Equal(PluginStatus.Running, manager.Find(Id)!.Status);

        await manager.DisableAsync(Id);

        Assert.Equal(PluginStatus.RestartRequired, manager.Find(Id)!.Status);
        Assert.Contains("Restart", manager.Find(Id)!.Error);
        Assert.Empty(manager.LyricsProviders);

        AppDomain.CurrentDomain.SetData("shirabe.test.leak", null);
        await manager.EnableAsync(Id);
        Assert.Equal(PluginStatus.RestartRequired, manager.Find(Id)!.Status); // not loaded a second time next to the first
    }

    [Fact]
    public async Task A_plugin_that_throws_while_starting_fails_cleanly_and_can_be_tried_again()
    {
        Behave("start-throw");
        var manager = NewManager();
        var info = await manager.InstallAsync(Pack());

        await manager.EnableAsync(Id, AllAllowed(info));

        var failed = manager.Find(Id)!;
        Assert.Equal(PluginStatus.Failed, failed.Status);
        Assert.Contains("refuses to start", failed.Error);
        Assert.Empty(manager.LyricsProviders);
        Assert.Empty(Directory.GetFiles(Path.Combine(_root, "plugin-cache"), "*.starting"));

        Behave("");
        await manager.ReloadAsync(Id);
        Assert.Equal(PluginStatus.Running, manager.Find(Id)!.Status);
    }

    [Fact]
    public async Task A_plugin_that_never_finishes_starting_is_given_up_on()
    {
        Behave("start-hang");
        var manager = NewManager(TimeSpan.FromSeconds(1));
        var info = await manager.InstallAsync(Pack());

        await manager.EnableAsync(Id, AllAllowed(info));

        var failed = manager.Find(Id)!;
        Assert.NotEqual(PluginStatus.Running, failed.Status);
        Assert.Contains("did not finish starting", failed.Error);
        Assert.Empty(manager.LyricsProviders);
    }

    [Fact]
    public async Task A_provider_that_throws_or_hangs_has_nothing_to_offer()
    {
        var manager = NewManager(TimeSpan.FromSeconds(1));
        var info = await manager.InstallAsync(Pack());
        await manager.EnableAsync(Id, AllAllowed(info));
        var provider = Assert.Single(manager.LyricsProviders);

        Behave("lyrics-throw");
        Assert.Null(await Ask(provider));

        Behave("lyrics-hang");
        Assert.Null(await Ask(provider));

        Behave("");
        Assert.NotNull(await Ask(provider));
        Assert.Contains(_services.Logs, line => line.Contains("No lyrics today"));
        Assert.Contains(_services.Logs, line => line.Contains("took too long"));
    }

    [Fact]
    public async Task A_caller_who_cancels_gets_the_cancellation()
    {
        var manager = await InstalledAndRunning();
        Behave("lyrics-hang");
        var provider = Assert.Single(manager.LyricsProviders);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        cts.CancelAfter(200);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            provider.CallAsync<LyricsText>((p, ct) => p.FindAsync(new TrackInfo("Song", []), ct), cts.Token));
    }

    [Fact]
    public async Task A_plugin_that_stopped_shirabe_while_starting_is_switched_off_at_the_next_start()
    {
        var first = await InstalledAndRunning();
        await first.StopAllAsync();
        File.WriteAllText(Path.Combine(_root, "plugin-cache", Id + ".starting"), ""); // what a crash leaves behind

        var second = NewManager();
        await second.LoadEnabledAsync();

        var info = second.Find(Id)!;
        Assert.False(info.Enabled);
        Assert.Equal(PluginStatus.Failed, info.Status);
        Assert.Contains("switched off", info.Error);
        Assert.False(File.Exists(Path.Combine(_root, "plugin-cache", Id + ".starting")));

        var third = NewManager(); // and it stays off
        await third.LoadEnabledAsync();
        Assert.False(third.Find(Id)!.Enabled);
    }

    [Fact]
    public async Task Safe_mode_loads_nothing_and_enables_nothing()
    {
        var first = await InstalledAndRunning();
        await first.StopAllAsync();

        var safe = NewManager(safeMode: true);
        await safe.LoadEnabledAsync();

        Assert.Equal(PluginStatus.Disabled, safe.Find(Id)!.Status);
        Assert.True(safe.Find(Id)!.Enabled); // the user's choice is kept for the next normal start
        await Assert.ThrowsAsync<InvalidOperationException>(() => safe.EnableAsync(Id));
        await Assert.ThrowsAsync<InvalidOperationException>(() => safe.ReloadAsync(Id));
        Assert.Empty(safe.LyricsProviders);
    }

    [Fact]
    public async Task An_update_keeps_the_old_copy_running_until_reload_and_asks_only_about_new_permissions()
    {
        var manager = await InstalledAndRunning();
        var newer = Pack(m => Copy(m, version: "1.1.0", network: [.. m.Network, "example.org"]));

        var updated = await manager.InstallAsync(newer);

        Assert.Equal(PluginStatus.Running, updated.Status);
        Assert.True(updated.UpdatePending);
        Assert.Equal([PluginPermissions.Network("example.org")], updated.PendingPermissions);
        Assert.True(updated.Answers[PluginPermissions.LyricsProvide]); // earlier answers stay
        Assert.NotNull(await Ask(Assert.Single(manager.LyricsProviders))); // the old copy still answers

        await manager.ReloadAsync(Id);

        var reloaded = manager.Find(Id)!;
        Assert.Equal(PluginStatus.Running, reloaded.Status);
        Assert.False(reloaded.UpdatePending);
        Assert.Equal("1.1.0", reloaded.Manifest!.Version);
        Assert.Equal([PluginPermissions.Network("example.org")], reloaded.PendingPermissions); // still not answered, so not granted
    }

    [Fact]
    public async Task A_plugin_with_an_unanswered_new_permission_still_starts_with_the_old_answers()
    {
        var first = await InstalledAndRunning();
        await first.InstallAsync(Pack(m => Copy(m, version: "1.1.0", network: [.. m.Network, "example.org"])));
        await first.StopAllAsync();

        var second = NewManager();
        await second.LoadEnabledAsync();

        var info = second.Find(Id)!;
        Assert.Equal(PluginStatus.Running, info.Status);
        Assert.Equal([PluginPermissions.Network("example.org")], info.PendingPermissions);
        Assert.Single(second.LyricsProviders);
    }

    [Fact]
    public async Task Enabling_denies_what_the_prompt_left_unanswered()
    {
        var manager = NewManager();
        await manager.InstallAsync(Pack());

        await manager.EnableAsync(Id, new Dictionary<string, bool> { [PluginPermissions.LyricsProvide] = true });

        var info = manager.Find(Id)!;
        Assert.Empty(info.PendingPermissions);
        Assert.True(info.Answers[PluginPermissions.LyricsProvide]);
        Assert.False(info.Answers[PluginPermissions.Secrets]);
        Assert.False(info.Answers["network:example.com"]);
    }

    [Fact]
    public async Task A_developer_folder_is_loaded_in_place_and_never_deleted()
    {
        var folder = Path.Combine(_work, "dev");
        CopyFolder(Fixture, folder);
        var manager = NewManager();

        var info = manager.AddDeveloperFolder(folder);
        Assert.True(info.IsDeveloperFolder);
        await manager.EnableAsync(Id, AllAllowed(info));
        Assert.Equal(PluginStatus.Running, manager.Find(Id)!.Status);
        Assert.False(Directory.Exists(Path.Combine(_root, "plugins", Id)));

        Assert.Throws<InvalidOperationException>(() => manager.AddDeveloperFolder(folder)); // the id is taken
        await Assert.ThrowsAsync<InvalidOperationException>(() => manager.InstallAsync(Pack())); // and a package cannot replace it

        await manager.RemoveAsync(Id, deleteData: false);
        Assert.Empty(manager.Plugins);
        Assert.True(File.Exists(Path.Combine(folder, "plugin.json")));
    }

    [Fact]
    public void A_folder_that_is_not_a_plugin_is_refused()
    {
        var manager = NewManager();
        Directory.CreateDirectory(Path.Combine(_work, "empty"));

        Assert.Throws<InvalidPackageException>(() => manager.AddDeveloperFolder(Path.Combine(_work, "empty")));
    }

    [Fact]
    public async Task Removing_deletes_the_files_and_the_plugins_data_only_when_asked()
    {
        var manager = await InstalledAndRunning();
        var data = Path.Combine(_root, "plugin-data", Id);
        File.WriteAllText(Path.Combine(data, "kept.txt"), "x");

        await manager.RemoveAsync(Id, deleteData: false);
        Assert.Empty(manager.Plugins);
        Assert.False(Directory.Exists(Path.Combine(_root, "plugins", Id)));
        Assert.True(File.Exists(Path.Combine(data, "kept.txt")));

        var info = await manager.InstallAsync(Pack());
        await manager.EnableAsync(Id, AllAllowed(info));
        Assert.Empty(_services.Deleted); // removing without the data keeps what the app remembered too
        await manager.RemoveAsync(Id, deleteData: true);
        Assert.False(Directory.Exists(data));
        Assert.Equal([Id], _services.Deleted);
        Assert.Equal([], NewManager().Plugins);
    }

    [Fact]
    public async Task A_damaged_plugins_file_is_kept_and_installed_plugins_are_found_again()
    {
        var first = NewManager();
        await first.InstallAsync(Pack());
        await File.WriteAllTextAsync(Path.Combine(_root, "plugins.json"), "{ not json", TestContext.Current.CancellationToken);

        var second = NewManager();
        await second.LoadEnabledAsync();

        Assert.Equal(Id, Assert.Single(second.Plugins).Id);
        Assert.False(second.Plugins[0].Enabled);
        second.SetPermission(Id, PluginPermissions.Secrets, true); // saving works again
        Assert.Equal("{ not json", await File.ReadAllTextAsync(Path.Combine(_root, "plugins.json.broken"), TestContext.Current.CancellationToken));
        Assert.Contains("secrets", await File.ReadAllTextAsync(Path.Combine(_root, "plugins.json"), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Plugins_keep_the_order_they_were_installed_in()
    {
        var manager = NewManager();
        await manager.InstallAsync(Pack());
        var other = Path.Combine(_work, "other");
        CopyFolder(Fixture, other);
        File.WriteAllText(Path.Combine(other, "plugin.json"), Copy(PluginManifest.TryParse(File.ReadAllText(Path.Combine(other, "plugin.json")), out var m, out _) ? m : null!).ToJson().Replace(Id, "test.shirabe.other"));
        manager.AddDeveloperFolder(other);

        Assert.Equal([Id, "test.shirabe.other"], manager.Plugins.Select(p => p.Id));
        Assert.Equal([Id, "test.shirabe.other"], NewManager().Plugins.Select(p => p.Id));
    }

    [Fact]
    public async Task Changes_are_announced()
    {
        var manager = NewManager();
        var changes = 0;
        manager.Changed += (_, _) => Interlocked.Increment(ref changes);

        var info = await manager.InstallAsync(Pack());
        await manager.EnableAsync(Id, AllAllowed(info));
        manager.SetPermission(Id, PluginPermissions.Secrets, false);
        await manager.DisableAsync(Id);

        Assert.True(changes >= 4);
    }

    [Fact]
    public async Task Unknown_permissions_and_plugins_are_refused()
    {
        var manager = await InstalledAndRunning();

        Assert.Throws<ArgumentException>(() => manager.SetPermission(Id, "root.access", true));
        await Assert.ThrowsAsync<KeyNotFoundException>(() => manager.EnableAsync("no.such.plugin"));
    }
}