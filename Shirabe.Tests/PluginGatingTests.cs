using System.Net;

using Shirabe.PluginHost;
using Shirabe.Plugins;

using Xunit;

namespace Shirabe.Tests;

/// <summary>What the app offers plugins, with doubles that record what reaches them.</summary>
public sealed class FakeServices : IPluginServices
{
    public FakePlayback FakePlayback { get; } = new();
    public FakeQueue FakeQueue { get; } = new();
    public FakeSecrets FakeSecrets { get; } = new();
    public FakeSettings FakeSettings { get; } = new();
    public List<string> Logs { get; } = [];
    public List<string> Notifications { get; } = [];

    public IPlayback Playback => FakePlayback;
    public IQueue Queue => FakeQueue;
    public ISecrets Secrets => FakeSecrets;
    public string Language { get; set; } = "en";
    public event EventHandler? LanguageChanged;
    public void RaiseLanguageChanged() => LanguageChanged?.Invoke(this, EventArgs.Empty);
    public void Log(string pluginId, string message)
    {
        lock (Logs) Logs.Add($"{pluginId}: {message}");
    }

    public void Notify(string pluginId, string message) => Notifications.Add($"{pluginId}: {message}");

    public List<string> Deleted { get; } = [];

    public Task DeleteDataAsync(string pluginId)
    {
        Deleted.Add(pluginId);
        return Task.CompletedTask;
    }
}

public sealed class FakePlayback : IPlayback
{
    private static readonly PlaybackSnapshot Snapshot = new(null, PlaybackState.Stopped, TimeSpan.Zero, null, 1, 1);

    public List<string> Calls { get; } = [];
    public event EventHandler<PlaybackChangedEventArgs>? Changed;
    public void Raise(PlaybackChangeReason reason) => Changed?.Invoke(this, new PlaybackChangedEventArgs(Snapshot, reason));
    public bool HasSubscribers => Changed is not null;
    public Task<PlaybackSnapshot> GetSnapshotAsync(CancellationToken cancellationToken = default) => Task.FromResult(Snapshot);
    public Task PlayPauseAsync(CancellationToken cancellationToken = default) => Record("play-pause");
    public Task NextAsync(CancellationToken cancellationToken = default) => Record("next");
    public Task PreviousAsync(CancellationToken cancellationToken = default) => Record("previous");
    public Task SeekAsync(TimeSpan position, CancellationToken cancellationToken = default) => Record("seek");
    public Task SetVolumeAsync(double volume, CancellationToken cancellationToken = default) => Record("volume");

    private Task Record(string call)
    {
        Calls.Add(call);
        return Task.CompletedTask;
    }
}

public sealed class FakeQueue : IQueue
{
    public List<string> Calls { get; } = [];
    public event EventHandler<QueueChangedEventArgs>? Changed;
    public void Raise() => Changed?.Invoke(this, new QueueChangedEventArgs([]));
    public Task<IReadOnlyList<QueueEntry>> GetAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<QueueEntry>>([]);

    public Task<bool> JumpAsync(string entryId, CancellationToken cancellationToken = default) => Record("jump");
    public Task<bool> RemoveAsync(string entryId, CancellationToken cancellationToken = default) => Record("remove");
    public Task<bool> MoveAsync(string entryId, int newIndex, CancellationToken cancellationToken = default) => Record("move");

    public Task ClearUpcomingAsync(CancellationToken cancellationToken = default) => Record("clear");

    private Task<bool> Record(string call)
    {
        Calls.Add(call);
        return Task.FromResult(true);
    }
}

public sealed class FakeSecrets : ISecrets
{
    public Dictionary<string, string> Stored { get; } = [];
    public Task<string?> GetAsync(string name, CancellationToken cancellationToken = default) => Task.FromResult(Stored.GetValueOrDefault(name));

    public Task SetAsync(string name, string secret, CancellationToken cancellationToken = default)
    {
        Stored[name] = secret;
        return Task.CompletedTask;
    }

    public Task DeleteAsync(string name, CancellationToken cancellationToken = default)
    {
        Stored.Remove(name);
        return Task.CompletedTask;
    }
}

public sealed class FakeSettings : IPluginSettings
{
    public event EventHandler<SettingEventArgs>? Changed;
    public event EventHandler<SettingEventArgs>? ButtonClicked;
    public void Press(string key) => ButtonClicked?.Invoke(this, new SettingEventArgs(key));
    public void Change(string key) => Changed?.Invoke(this, new SettingEventArgs(key));
    public Task DeclareAsync(IReadOnlyList<SettingField> fields, CancellationToken cancellationToken = default) => Task.CompletedTask;
    public Task<string?> GetAsync(string key, CancellationToken cancellationToken = default) => Task.FromResult<string?>("value");
}

public class PluginGatingTests
{
    private readonly FakeServices _services = new();
    private readonly HashSet<string> _granted = [];
    private readonly List<string> _secretChanges = [];

    private PluginHostApi NewHost()
    {
        lock (_granted) return new PluginHostApi("test.plugin", Path.GetTempPath(), _services, _services.FakeSettings, Gate(), (name, saved) => _secretChanges.Add($"{name}:{saved}"));
    }

    private PluginGate Gate()
    {
        return new PluginGate(permission =>
        {
            lock (_granted) return _granted.Contains(permission);
        });
    }

    private void Grant(params string[] permissions)
    {
        lock (_granted)
        {
            foreach (var permission in permissions) _granted.Add(permission);
        }
    }

    private static async Task<List<T>> Collect<T>(Func<Action<T>, Action> subscribe, Action raise, int expected)
    {
        var received = new List<T>();
        var done = new TaskCompletionSource();
        var unsubscribe = subscribe(item =>
        {
            lock (received)
            {
                received.Add(item);
                if (received.Count == expected) done.TrySetResult();
            }
        });
        raise();
        await done.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        unsubscribe();
        return received;
    }

    [Fact]
    public async Task Playback_needs_observe_to_read_and_control_to_steer()
    {
        var host = NewHost();
        await Assert.ThrowsAsync<PermissionDeniedException>(() => host.Playback.GetSnapshotAsync(TestContext.Current.CancellationToken));
        var denied = await Assert.ThrowsAsync<PermissionDeniedException>(() => host.Playback.NextAsync(TestContext.Current.CancellationToken));
        Assert.Equal(PluginPermissions.PlaybackControl, denied.Permission);
        Assert.Empty(_services.FakePlayback.Calls);

        Grant(PluginPermissions.PlaybackObserve);
        await host.Playback.GetSnapshotAsync(TestContext.Current.CancellationToken);
        await Assert.ThrowsAsync<PermissionDeniedException>(() => host.Playback.NextAsync(TestContext.Current.CancellationToken)); // observing is not controlling

        Grant(PluginPermissions.PlaybackControl);
        await host.Playback.NextAsync(TestContext.Current.CancellationToken);
        await host.Playback.PlayPauseAsync(TestContext.Current.CancellationToken);
        await host.Playback.PreviousAsync(TestContext.Current.CancellationToken);
        await host.Playback.SeekAsync(TimeSpan.FromSeconds(3), TestContext.Current.CancellationToken);
        await host.Playback.SetVolumeAsync(0.5, TestContext.Current.CancellationToken);
        Assert.Equal(["next", "play-pause", "previous", "seek", "volume"], _services.FakePlayback.Calls);
    }

    [Fact]
    public async Task Queue_needs_read_to_look_and_edit_to_change()
    {
        var host = NewHost();
        await Assert.ThrowsAsync<PermissionDeniedException>(() => host.Queue.GetAsync(TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<PermissionDeniedException>(() => host.Queue.JumpAsync("a", TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<PermissionDeniedException>(() => host.Queue.RemoveAsync("a", TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<PermissionDeniedException>(() => host.Queue.MoveAsync("a", 0, TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<PermissionDeniedException>(() => host.Queue.ClearUpcomingAsync(TestContext.Current.CancellationToken));
        Assert.Empty(_services.FakeQueue.Calls);

        Grant(PluginPermissions.QueueRead, PluginPermissions.QueueEdit);
        await host.Queue.GetAsync(TestContext.Current.CancellationToken);
        await host.Queue.JumpAsync("a", TestContext.Current.CancellationToken);
        await host.Queue.RemoveAsync("a", TestContext.Current.CancellationToken);
        await host.Queue.MoveAsync("a", 0, TestContext.Current.CancellationToken);
        await host.Queue.ClearUpcomingAsync(TestContext.Current.CancellationToken);
        Assert.Equal(["jump", "remove", "move", "clear"], _services.FakeQueue.Calls);
    }

    [Fact]
    public async Task Secrets_need_permission_and_belong_to_the_plugin()
    {
        var host = NewHost();
        await Assert.ThrowsAsync<PermissionDeniedException>(() => host.Secrets.SetAsync("key", "x", TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<PermissionDeniedException>(() => host.Secrets.GetAsync("key", TestContext.Current.CancellationToken));
        Assert.Empty(_services.FakeSecrets.Stored);

        Grant(PluginPermissions.Secrets);
        await host.Secrets.SetAsync("key", "x", TestContext.Current.CancellationToken);
        Assert.Equal("x", await host.Secrets.GetAsync("key", TestContext.Current.CancellationToken));
        Assert.Equal(["test.plugin:key"], _services.FakeSecrets.Stored.Keys);
        await host.Secrets.DeleteAsync("key", TestContext.Current.CancellationToken);
        Assert.Empty(_services.FakeSecrets.Stored);
        Assert.Equal(["key:True", "key:False"], _secretChanges);
    }

    [Fact]
    public void Notifications_are_ignored_without_permission()
    {
        var host = NewHost();
        host.Notify("hello");
        Assert.Empty(_services.Notifications);

        Grant(PluginPermissions.Notifications);
        host.Notify("hello");
        Assert.Equal(["test.plugin: hello"], _services.Notifications);
    }

    [Fact]
    public async Task Playback_events_arrive_in_order_on_a_pool_thread_and_only_with_permission()
    {
        var host = NewHost();
        var onPoolThread = new List<bool>();

        // Not allowed: nothing is delivered.
        var silent = 0;
        host.Playback.Changed += (_, _) => Interlocked.Increment(ref silent);
        _services.FakePlayback.Raise(PlaybackChangeReason.Loaded);

        Grant(PluginPermissions.PlaybackObserve);
        var reasons = Enum.GetValues<PlaybackChangeReason>();
        var received = await Collect<PlaybackChangeReason>(
            add =>
            {
                EventHandler<PlaybackChangedEventArgs> handler = (_, e) =>
                {
                    lock (onPoolThread) onPoolThread.Add(Thread.CurrentThread.IsThreadPoolThread);
                    add(e.Reason);
                };
                host.Playback.Changed += handler;
                return () => host.Playback.Changed -= handler;
            },
            () =>
            {
                for (var i = 0; i < 200; i++) _services.FakePlayback.Raise(reasons[i % reasons.Length]);
            },
            200);

        Assert.Equal(Enumerable.Range(0, 200).Select(i => reasons[i % reasons.Length]), received);
        Assert.All(onPoolThread, onPool => Assert.True(onPool)); // never the thread that raised it, nor the interface thread
        Assert.Equal(200, silent); // the first raise came before the permission and was dropped
    }

    [Fact]
    public async Task Queue_events_need_the_read_permission()
    {
        var host = NewHost();
        var count = 0;
        var done = new TaskCompletionSource();
        host.Queue.Changed += (_, _) =>
        {
            Interlocked.Increment(ref count);
            done.TrySetResult();
        };

        _services.FakeQueue.Raise();
        Grant(PluginPermissions.QueueRead);
        _services.FakeQueue.Raise();
        await done.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        Assert.Equal(1, count);
    }

    [Fact]
    public async Task A_failing_handler_does_not_stop_the_events_after_it()
    {
        Grant(PluginPermissions.PlaybackObserve);
        var host = NewHost();
        var done = new TaskCompletionSource();
        var calls = 0;
        host.Playback.Changed += (_, _) =>
        {
            if (Interlocked.Increment(ref calls) == 1) throw new InvalidOperationException("handler bug");
            done.TrySetResult();
        };

        _services.FakePlayback.Raise(PlaybackChangeReason.Loaded);
        _services.FakePlayback.Raise(PlaybackChangeReason.Paused);
        await done.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        Assert.Equal(2, calls);
        Assert.Contains(_services.Logs, line => line.Contains("handler bug"));
    }

    [Fact]
    public async Task Settings_and_language_events_are_forwarded()
    {
        var host = NewHost();
        var changed = new TaskCompletionSource<string>();
        var pressed = new TaskCompletionSource<string>();
        var language = new TaskCompletionSource();
        host.Settings.Changed += (_, e) => changed.TrySetResult(e.Key);
        host.Settings.ButtonClicked += (_, e) => pressed.TrySetResult(e.Key);
        host.LanguageChanged += (_, _) => language.TrySetResult();

        _services.FakeSettings.Change("a");
        _services.FakeSettings.Press("b");
        _services.Language = "uk-UA";
        _services.RaiseLanguageChanged();

        Assert.Equal("a", await changed.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
        Assert.Equal("b", await pressed.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
        await language.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        Assert.Equal("uk-UA", host.Language);
        Assert.Equal("value", await host.Settings.GetAsync("a", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task A_permission_the_user_takes_back_stops_working_at_once()
    {
        var host = NewHost();
        Grant(PluginPermissions.PlaybackControl);
        await host.Playback.NextAsync(TestContext.Current.CancellationToken);

        lock (_granted) _granted.Remove(PluginPermissions.PlaybackControl);

        await Assert.ThrowsAsync<PermissionDeniedException>(() => host.Playback.NextAsync(TestContext.Current.CancellationToken));
        Assert.False(host.Permissions.IsGranted(PluginPermissions.PlaybackControl));
    }

    [Fact]
    public async Task Permission_changes_are_reported_to_the_plugin()
    {
        var host = NewHost();
        var changed = new TaskCompletionSource();
        host.Permissions.Changed += (_, _) => changed.TrySetResult();

        host.PermissionsChanged();

        await changed.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task A_stopped_host_refuses_everything_and_lets_go_of_the_plugin()
    {
        Grant(PluginPermissions.PlaybackObserve, PluginPermissions.PlaybackControl, PluginPermissions.Notifications);
        var host = NewHost();
        var called = false;
        host.Playback.Changed += (_, _) => called = true;
        host.Register(new FakeLyrics());
        Assert.Single(host.Providers<ILyricsProvider>());

        host.Stop();

        Assert.Throws<ObjectDisposedException>(() => host.Playback);
        Assert.Throws<ObjectDisposedException>(() => host.Http);
        Assert.Throws<ObjectDisposedException>(() => host.Language);
        Assert.Throws<ObjectDisposedException>(() => host.Log("late"));
        Assert.Throws<ObjectDisposedException>(() => host.Notify("late"));
        Assert.Throws<ObjectDisposedException>(() => host.Register(new FakeLyrics()));
        Assert.Throws<ObjectDisposedException>(() => host.Permissions.IsGranted(PluginPermissions.Notifications));
        Assert.Empty(host.Providers<ILyricsProvider>());
        Assert.False(_services.FakePlayback.HasSubscribers);
        _services.FakePlayback.Raise(PlaybackChangeReason.Loaded);
        await Task.Delay(100, TestContext.Current.CancellationToken);
        Assert.False(called);
    }

    [Fact]
    public async Task Web_requests_go_only_to_https_addresses_on_allowed_hosts()
    {
        var sent = new List<Uri>();
        var gate = Gate();
        Grant(PluginPermissions.Network("api.example.com"));
        using var client = new HttpClient(new GatedHandler(gate, new Stub(request =>
        {
            sent.Add(request.RequestUri!);
            return new HttpResponseMessage(HttpStatusCode.OK);
        })));

        using var ok = await client.GetAsync("https://api.example.com/x", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);

        var other = await Assert.ThrowsAsync<PermissionDeniedException>(() => client.GetAsync("https://other.example.com/", TestContext.Current.CancellationToken));
        Assert.Equal("network:other.example.com", other.Permission);
        await Assert.ThrowsAsync<HttpRequestException>(() => client.GetAsync("http://api.example.com/", TestContext.Current.CancellationToken));
        Assert.Equal([new Uri("https://api.example.com/x")], sent);
    }

    [Fact]
    public async Task A_redirect_to_an_unlisted_host_is_refused_and_credentials_do_not_follow()
    {
        var gate = Gate();
        Grant(PluginPermissions.Network("api.example.com"), PluginPermissions.Network("cdn.example.com"));
        var auth = new List<string?>();
        using var client = new HttpClient(new GatedHandler(gate, new Stub(request =>
        {
            auth.Add(request.Headers.Authorization?.ToString());
            return request.RequestUri!.AbsolutePath switch
            {
                "/to-cdn" => Redirect("https://cdn.example.com/file"),
                "/to-evil" => Redirect("https://evil.example.net/file"),
                "/to-http" => Redirect("http://cdn.example.com/file"),
                "/loop" => Redirect("https://api.example.com/loop"),
                _ => new HttpResponseMessage(HttpStatusCode.OK),
            };
        })));
        client.DefaultRequestHeaders.Authorization = new("Bearer", "token");

        using var followed = await client.GetAsync("https://api.example.com/to-cdn", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, followed.StatusCode);
        Assert.Equal(["Bearer token", null], auth); // the token stayed behind at the other host

        await Assert.ThrowsAsync<PermissionDeniedException>(() => client.GetAsync("https://api.example.com/to-evil", TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<HttpRequestException>(() => client.GetAsync("https://api.example.com/to-http", TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<HttpRequestException>(() => client.GetAsync("https://api.example.com/loop", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task A_revoked_host_is_refused_for_the_next_request()
    {
        var gate = Gate();
        Grant(PluginPermissions.Network("api.example.com"));
        using var client = new HttpClient(new GatedHandler(gate, new Stub(_ => new HttpResponseMessage(HttpStatusCode.OK))));
        using var first = await client.GetAsync("https://api.example.com/", TestContext.Current.CancellationToken);

        lock (_granted) _granted.Clear();

        await Assert.ThrowsAsync<PermissionDeniedException>(() => client.GetAsync("https://api.example.com/", TestContext.Current.CancellationToken));
    }

    private static HttpResponseMessage Redirect(string to) =>
        new(HttpStatusCode.Found) { Headers = { Location = new Uri(to) } };

    private sealed class Stub(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(respond(request));
    }

    private sealed class FakeLyrics : ILyricsProvider
    {
        public Task<LyricsText?> FindAsync(TrackInfo track, CancellationToken cancellationToken) => Task.FromResult<LyricsText?>(null);
    }
}