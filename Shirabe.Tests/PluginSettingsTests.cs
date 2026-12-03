using System.Net;

using Shirabe.PluginHost;
using Shirabe.Plugins;

using Xunit;

namespace Shirabe.Tests;

/// <summary>The settings a plugin declares, the secrets, server addresses, plain http and the order of plugins.</summary>
public sealed class PluginSettingsTests : PluginHostTestBase
{
    private string EventsFile => Path.Combine(_root, "plugin-data", Id, "events.txt");

    private async Task WaitForEventAsync(string line)
    {
        for (var i = 0; i < 100; i++)
        {
            if (File.Exists(EventsFile) && File.ReadAllLines(EventsFile).Contains(line)) return;

            await Task.Delay(50, TestContext.Current.CancellationToken);
        }

        Assert.Fail($"The plugin was never told \"{line}\".");
    }

    [Fact]
    public async Task The_declared_settings_are_listed_with_their_defaults_while_the_plugin_runs()
    {
        var manager = await InstalledAndRunning();

        var info = manager.Find(Id)!;
        Assert.Equal(["greeting", "loud", "volume", "mode", "token", "server", "ping"], info.Fields.Select(f => f.Key));
        Assert.Empty(info.Values);

        await manager.DisableAsync(Id);
        Assert.Empty(manager.Find(Id)!.Fields);
    }

    [Fact]
    public async Task A_value_the_user_sets_reaches_the_plugin_and_survives_a_restart()
    {
        var manager = await InstalledAndRunning();

        await manager.SetSettingAsync(Id, "greeting", "hello");
        await manager.SetSettingAsync(Id, "mode", "b");

        Assert.Equal("hello", manager.Find(Id)!.Values["greeting"]);
        await WaitForEventAsync("changed:greeting");
        Assert.Equal("hello", (await Ask(Assert.Single(manager.LyricsProviders)))!.Text.Split('|')[4]);

        await manager.StopAllAsync();
        var again = NewManager();
        await again.LoadEnabledAsync();
        Assert.Equal("hello", again.Find(Id)!.Values["greeting"]);
        Assert.Equal("hello", (await Ask(Assert.Single(again.LyricsProviders)))!.Text.Split('|')[4]);

        await again.SetSettingAsync(Id, "greeting", null); // back to the default
        Assert.DoesNotContain("greeting", again.Find(Id)!.Values.Keys);
        Assert.Equal("hi", (await Ask(Assert.Single(again.LyricsProviders)))!.Text.Split('|')[4]);
    }

    [Theory]
    [InlineData("loud", "maybe")]
    [InlineData("volume", "loud")]
    [InlineData("mode", "c")]
    [InlineData("server", "not an address")]
    [InlineData("server", "ftp://example.org")]
    [InlineData("nothing", "x")]
    [InlineData("ping", "x")]
    public async Task A_value_that_does_not_fit_the_setting_is_refused(string key, string value)
    {
        var manager = await InstalledAndRunning();

        await Assert.ThrowsAsync<ArgumentException>(() => manager.SetSettingAsync(Id, key, value));

        Assert.Empty(manager.Find(Id)!.Values);
    }

    [Fact]
    public async Task Settings_cannot_be_changed_while_the_plugin_is_not_running()
    {
        var manager = NewManager();
        await manager.InstallAsync(Pack());

        await Assert.ThrowsAsync<InvalidOperationException>(() => manager.SetSettingAsync(Id, "greeting", "x"));
        Assert.Throws<InvalidOperationException>(() => manager.PressButton(Id, "ping"));
    }

    [Fact]
    public async Task A_button_press_reaches_the_plugin()
    {
        var manager = await InstalledAndRunning();

        manager.PressButton(Id, "ping");

        await WaitForEventAsync("button:ping");
        Assert.Throws<ArgumentException>(() => manager.PressButton(Id, "greeting")); // not a button
    }

    [Fact]
    public async Task A_secret_setting_goes_to_secure_storage_and_is_deleted_with_the_plugins_data()
    {
        var manager = await InstalledAndRunning();

        await manager.SetSettingAsync(Id, "token", "s3cret");

        Assert.Equal("s3cret", _services.FakeSecrets.Stored[Id + ":token"]);
        var info = manager.Find(Id)!;
        Assert.Contains("token", info.SecretNames);
        Assert.DoesNotContain("token", info.Values.Keys); // never in plugins.json
        Assert.DoesNotContain("s3cret", await File.ReadAllTextAsync(Path.Combine(_root, "plugins.json"), TestContext.Current.CancellationToken));

        await manager.SetSettingAsync(Id, "token", ""); // cleared
        Assert.Empty(_services.FakeSecrets.Stored);
        Assert.Empty(manager.Find(Id)!.SecretNames);

        await manager.SetSettingAsync(Id, "token", "again");
        await manager.RemoveAsync(Id, deleteData: false);
        Assert.Single(_services.FakeSecrets.Stored); // kept when the user keeps the data
    }

    [Fact]
    public async Task Removing_with_the_data_deletes_every_secret_of_the_plugin_including_those_it_saved_itself()
    {
        var manager = await InstalledAndRunning();
        await manager.SetSettingAsync(Id, "token", "s3cret");
        manager.PressButton(Id, "ping"); // the plugin saves the secret "pinged"
        for (var i = 0; i < 100 && !_services.FakeSecrets.Stored.ContainsKey(Id + ":pinged"); i++)
            await Task.Delay(50, TestContext.Current.CancellationToken);
        Assert.Contains("pinged", manager.Find(Id)!.SecretNames);
        _services.FakeSecrets.Stored["other.plugin:token"] = "not ours";

        await manager.RemoveAsync(Id, deleteData: true);

        Assert.Equal(["other.plugin:token"], _services.FakeSecrets.Stored.Keys);
    }

    [Fact]
    public async Task A_server_address_adds_a_network_permission_that_waits_for_an_answer()
    {
        var manager = await InstalledAndRunning();
        Assert.DoesNotContain("network:music.example.org", manager.Find(Id)!.Requested);

        await manager.SetSettingAsync(Id, "server", "https://Music.Example.org:8443/api");

        var info = manager.Find(Id)!;
        Assert.Contains("network:music.example.org", info.Requested);
        Assert.Equal(["network:music.example.org"], info.PendingPermissions);
        Assert.Equal("music.example.org", info.ServerHosts["server"]);

        manager.SetPermission(Id, "network:music.example.org", true);
        Assert.Empty(manager.Find(Id)!.PendingPermissions);

        await manager.SetSettingAsync(Id, "server", "https://other.example.org"); // the old host is no longer asked for
        Assert.DoesNotContain("network:music.example.org", manager.Find(Id)!.Requested);
        Assert.Contains("network:other.example.org", manager.Find(Id)!.Requested);

        await manager.SetSettingAsync(Id, "server", null);
        Assert.Empty(manager.Find(Id)!.ServerHosts);
    }

    [Fact]
    public async Task Plain_http_is_remembered_per_host_and_ends_with_the_address()
    {
        var manager = await InstalledAndRunning();
        await manager.SetSettingAsync(Id, "server", "http://192.168.1.5:8080");
        Assert.Empty(manager.Find(Id)!.PlainHttpHosts);
        Assert.Throws<ArgumentException>(() => manager.AllowPlainHttp(Id, "evil.example.com"));

        manager.AllowPlainHttp(Id, "192.168.1.5");
        Assert.Equal(["192.168.1.5"], manager.Find(Id)!.PlainHttpHosts);

        await manager.StopAllAsync();
        var again = NewManager();
        Assert.Equal(["192.168.1.5"], again.Find(Id)!.PlainHttpHosts); // remembered

        await again.LoadEnabledAsync();
        await again.SetSettingAsync(Id, "server", "https://192.168.1.5");
        Assert.Empty(again.Find(Id)!.PlainHttpHosts);
    }

    [Fact]
    public async Task Plain_http_works_only_for_an_accepted_host_that_the_user_also_allowed()
    {
        var accepted = new HashSet<string> { "lan.example.org" };
        var granted = new HashSet<string> { PluginPermissions.Network("lan.example.org"), PluginPermissions.Network("other.example.org") };
        var gate = new PluginGate(granted.Contains, accepted.Contains);
        using var client = new HttpClient(new GatedHandler(gate, new Stub(request => request.RequestUri!.AbsolutePath == "/to-plain-other"
            ? new HttpResponseMessage(HttpStatusCode.Found) { Headers = { Location = new Uri("http://other.example.org/") } }
            : new HttpResponseMessage(HttpStatusCode.OK))));

        using var ok = await client.GetAsync("http://lan.example.org/x", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);

        await Assert.ThrowsAsync<HttpRequestException>(() => client.GetAsync("http://other.example.org/", TestContext.Current.CancellationToken)); // not accepted for plain http
        await Assert.ThrowsAsync<HttpRequestException>(() => client.GetAsync("https://lan.example.org/to-plain-other", TestContext.Current.CancellationToken)); // nor by redirect

        granted.Remove(PluginPermissions.Network("lan.example.org"));
        await Assert.ThrowsAsync<PermissionDeniedException>(() => client.GetAsync("http://lan.example.org/x", TestContext.Current.CancellationToken)); // the network permission still counts
    }

    [Fact]
    public async Task The_users_order_decides_which_plugin_is_asked_first()
    {
        var manager = await InstalledAndRunning();
        var other = Path.Combine(_work, "other");
        CopyFolder(Fixture, other);
        var json = File.ReadAllText(Path.Combine(other, "plugin.json")).Replace(Id, "test.shirabe.other");
        File.WriteAllText(Path.Combine(other, "plugin.json"), json);
        var info = manager.AddDeveloperFolder(other);
        await manager.EnableAsync(info.Id, AllAllowed(info));

        Assert.Equal([Id, "test.shirabe.other"], manager.LyricsProviders.Select(p => p.PluginId));

        manager.Move("test.shirabe.other", 0);
        Assert.Equal(["test.shirabe.other", Id], manager.LyricsProviders.Select(p => p.PluginId));
        Assert.Equal(["test.shirabe.other", Id], manager.Plugins.Select(p => p.Id));

        manager.Move(Id, 99); // out of range goes to the end
        Assert.Equal(["test.shirabe.other", Id], manager.Plugins.Select(p => p.Id));

        await manager.StopAllAsync();
        Assert.Equal(["test.shirabe.other", Id], NewManager().Plugins.Select(p => p.Id)); // kept
    }

    private sealed class Stub(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(respond(request));
    }
}