using System.Text.Json;

using Shirabe.PluginHost;
using Shirabe.PluginHost.Ipc;
using Shirabe.Plugins;

namespace Shirabe.PluginRunner;

/// <summary>
/// The host a plugin sees in the runner: every member asks Shirabe, which checks the permission. Only what is synchronous
/// in the contract (the permissions and the language) is kept here, as Shirabe last sent it.
/// </summary>
internal sealed class RemoteHost : IPluginHost
{
    private const int MaxTextLength = 16 * 1024;

    private readonly RpcChannel _channel;
    private readonly EventPump _pump;
    private readonly List<object> _providers = [];
    private readonly RemotePermissions _permissions;
    private readonly RemotePlayback _playback;
    private readonly RemoteQueue _queue;
    private readonly RemoteSettings _settings;
    private volatile string _language;

    public RemoteHost(RpcChannel channel, InitBody init)
    {
        _channel = channel;
        PluginId = init.PluginId;
        DataFolder = init.DataFolder;
        _language = init.Language;
        _pump = new EventPump(message => Log(message));
        _permissions = new RemotePermissions(init.Granted);
        _playback = new RemotePlayback(channel);
        _queue = new RemoteQueue(channel);
        _settings = new RemoteSettings(channel);
        Secrets = new RemoteSecrets(channel);
        Http = new HttpClient(new NoNetwork());
    }

    public string PluginId { get; }

    public IPermissions Permissions => _permissions;

    public IPlayback Playback => _playback;

    public IQueue Queue => _queue;

    public IPluginSettings Settings => _settings;

    public ISecrets Secrets { get; }

    public HttpClient Http { get; }

    public string DataFolder { get; }

    public string Language => _language;

    public event EventHandler? LanguageChanged;

    public void Log(string message) => Tell("log", message);

    public void Notify(string message) => Tell("notify", message);

    public void Register(ILyricsProvider provider) => Add("lyrics", provider);

    public void Register(ICoverProvider provider) => Add("cover", provider);

    public void Register(IMetadataProvider provider) => Add("metadata", provider);

    public T Provider<T>(int index) where T : class
    {
        lock (_providers)
            return index >= 0 && index < _providers.Count && _providers[index] is T provider
                ? provider
                : throw new ProtocolException("A provider that was not registered.");
    }

    // On the reading thread: what is kept here changes now, the plugin's handlers run on its own pump.
    public void OnEvent(string method, JsonElement body)
    {
        switch (method)
        {
            case "playback":
                var playback = Wire.Read<PlaybackChangedEventArgs>(body);
                _pump.Post(() => _playback.Raise(playback));
                break;
            case "queue":
                var queue = Wire.Read<QueueChangedEventArgs>(body);
                _pump.Post(() => _queue.Raise(queue));
                break;
            case "setting":
                var setting = new SettingEventArgs(Wire.Read<KeyBody>(body).Key);
                _pump.Post(() => _settings.RaiseChanged(setting));
                break;
            case "button":
                var button = new SettingEventArgs(Wire.Read<KeyBody>(body).Key);
                _pump.Post(() => _settings.RaiseClicked(button));
                break;
            case "permissions":
                _permissions.Set(Wire.Read<GrantedBody>(body).Granted);
                _pump.Post(_permissions.Raise);
                break;
            case "language":
                _language = Wire.Read<TextBody>(body).Text;
                _pump.Post(() => LanguageChanged?.Invoke(this, EventArgs.Empty));
                break;
            default:
                throw new ProtocolException($"An unknown event \"{method}\".");
        }
    }

    private void Tell(string method, string message)
    {
        ArgumentNullException.ThrowIfNull(message);
        _channel.Send(method, new TextBody(message.Length <= MaxTextLength ? message : message[..MaxTextLength]));
    }

    private void Add(string kind, object provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        lock (_providers)
        {
            _providers.Add(provider);
            _channel.Send("register", new RegisterBody(kind, _providers.Count - 1));
        }
    }

    private sealed class NoNetwork : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw new HttpRequestException("This version of Shirabe does not offer web requests to plugins yet.");
    }

    private sealed class RemotePermissions(string[] granted) : IPermissions
    {
        private volatile HashSet<string> _granted = [.. granted];

        public event EventHandler? Changed;

        public bool IsGranted(string id) => _granted.Contains(id);

        public void Set(string[] now) => _granted = [.. now];

        public void Raise() => Changed?.Invoke(this, EventArgs.Empty);
    }

    private sealed class RemotePlayback(RpcChannel channel) : IPlayback
    {
        public event EventHandler<PlaybackChangedEventArgs>? Changed;

        public async Task<PlaybackSnapshot> GetSnapshotAsync(CancellationToken cancellationToken = default) =>
            Wire.Read<PlaybackSnapshot>(await channel.CallAsync("playback.snapshot", null, cancellationToken).ConfigureAwait(false));

        public Task PlayPauseAsync(CancellationToken cancellationToken = default) => channel.CallAsync("playback.playPause", null, cancellationToken);

        public Task NextAsync(CancellationToken cancellationToken = default) => channel.CallAsync("playback.next", null, cancellationToken);

        public Task PreviousAsync(CancellationToken cancellationToken = default) => channel.CallAsync("playback.previous", null, cancellationToken);

        public Task SeekAsync(TimeSpan position, CancellationToken cancellationToken = default) =>
            channel.CallAsync("playback.seek", new SeekBody(position), cancellationToken);

        public Task SetVolumeAsync(double volume, CancellationToken cancellationToken = default) =>
            channel.CallAsync("playback.volume", new VolumeBody(volume), cancellationToken);

        public void Raise(PlaybackChangedEventArgs e) => Changed?.Invoke(this, e);
    }

    private sealed class RemoteQueue(RpcChannel channel) : IQueue
    {
        public event EventHandler<QueueChangedEventArgs>? Changed;

        public async Task<IReadOnlyList<QueueEntry>> GetAsync(CancellationToken cancellationToken = default) =>
            Wire.Read<QueueEntry[]>(await channel.CallAsync("queue.get", null, cancellationToken).ConfigureAwait(false));

        public Task<bool> JumpAsync(string entryId, CancellationToken cancellationToken = default) =>
            AskAsync("queue.jump", new EntryBody(entryId), cancellationToken);

        public Task<bool> RemoveAsync(string entryId, CancellationToken cancellationToken = default) =>
            AskAsync("queue.remove", new EntryBody(entryId), cancellationToken);

        public Task<bool> MoveAsync(string entryId, int newIndex, CancellationToken cancellationToken = default) =>
            AskAsync("queue.move", new EntryBody(entryId, newIndex), cancellationToken);

        public Task ClearUpcomingAsync(CancellationToken cancellationToken = default) =>
            channel.CallAsync("queue.clearUpcoming", null, cancellationToken);

        public void Raise(QueueChangedEventArgs e) => Changed?.Invoke(this, e);

        private async Task<bool> AskAsync(string method, EntryBody body, CancellationToken cancellationToken) =>
            Wire.Read<bool>(await channel.CallAsync(method, body, cancellationToken).ConfigureAwait(false));
    }

    private sealed class RemoteSettings(RpcChannel channel) : IPluginSettings
    {
        public event EventHandler<SettingEventArgs>? Changed;

        public event EventHandler<SettingEventArgs>? ButtonClicked;

        public Task DeclareAsync(IReadOnlyList<SettingField> fields, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(fields);
            return channel.CallAsync("settings.declare", new DeclareBody([.. fields]), cancellationToken);
        }

        public async Task<string?> GetAsync(string key, CancellationToken cancellationToken = default) =>
            Wire.ReadOptional<string>(await channel.CallAsync("settings.get", new KeyBody(key), cancellationToken).ConfigureAwait(false));

        public void RaiseChanged(SettingEventArgs e) => Changed?.Invoke(this, e);

        public void RaiseClicked(SettingEventArgs e) => ButtonClicked?.Invoke(this, e);
    }

    private sealed class RemoteSecrets(RpcChannel channel) : ISecrets
    {
        public async Task<string?> GetAsync(string name, CancellationToken cancellationToken = default) =>
            Wire.ReadOptional<string>(await channel.CallAsync("secrets.get", new SecretBody(name), cancellationToken).ConfigureAwait(false));

        public Task SetAsync(string name, string secret, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(secret);
            return channel.CallAsync("secrets.set", new SecretBody(name, secret), cancellationToken);
        }

        public Task DeleteAsync(string name, CancellationToken cancellationToken = default) =>
            channel.CallAsync("secrets.delete", new SecretBody(name), cancellationToken);
    }
}