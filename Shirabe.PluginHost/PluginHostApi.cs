using Shirabe.Plugins;

namespace Shirabe.PluginHost;

/// <summary>
/// What one plugin sees of Shirabe: <see cref="IPluginServices"/> with a permission check in front of each member, and
/// events delivered in order on the plugin's own thread. <see cref="Stop"/> ends all of it: afterwards every member
/// throws, and nothing of the plugin is referenced from here any more, which lets the plugin be unloaded.
/// </summary>
internal sealed class PluginHostApi : IPluginHost
{
    private readonly string _id;
    private readonly IPluginServices _services;
    private readonly PluginGate _gate;
    private readonly EventPump _pump;
    private readonly GatedHandler _handler;
    private readonly HttpClient _http;
    private readonly PermissionView _permissions;
    private readonly GatedPlayback _playback;
    private readonly GatedQueue _queue;
    private readonly ForwardedSettings _settings;
    private readonly GatedSecrets _secrets;
    private readonly List<object> _providers = [];
    private EventHandler? _languageChanged;

    /// <param name="settings">The plugin's settings; the manager owns them, because their values outlive the plugin.</param>
    /// <param name="secretChanged">Told when the plugin saves (true) or deletes (false) a secret, to know what to delete when the plugin is removed.</param>
    public PluginHostApi(string id, string dataFolder, IPluginServices services, IPluginSettings settings, PluginGate gate,
        Action<string, bool> secretChanged)
    {
        _id = id;
        _services = services;
        _gate = gate;
        DataFolder = dataFolder;
        _pump = new EventPump(message => services.Log(id, message));
        _handler = new GatedHandler(gate);
        _http = new HttpClient(_handler);
        _permissions = new PermissionView(gate, _pump);
        _playback = new GatedPlayback(services.Playback, gate, _pump);
        _queue = new GatedQueue(services.Queue, gate, _pump);
        _settings = new ForwardedSettings(settings, gate, _pump);
        _secrets = new GatedSecrets(services.Secrets, gate, id + ":", secretChanged);
        services.LanguageChanged += OnLanguageChanged;
    }

    public IPermissions Permissions => _permissions;

    public IPlayback Playback => Guard(_playback);

    public IQueue Queue => Guard(_queue);

    public IPluginSettings Settings => Guard(_settings);

    public ISecrets Secrets => Guard(_secrets);

    public HttpClient Http => Guard(_http);

    public string DataFolder { get; }

    public string Language
    {
        get
        {
            _gate.ThrowIfStopped();
            return _services.Language;
        }
    }

    public event EventHandler? LanguageChanged
    {
        add => _languageChanged += value;
        remove => _languageChanged -= value;
    }

    public void Log(string message)
    {
        _gate.ThrowIfStopped();
        _services.Log(_id, message);
    }

    public void Notify(string message)
    {
        _gate.ThrowIfStopped();
        if (_gate.Allows(PluginPermissions.Notifications)) _services.Notify(_id, message);
    }

    public void Register(ILyricsProvider provider) => Add(provider);

    public void Register(ICoverProvider provider) => Add(provider);

    public void Register(IMetadataProvider provider) => Add(provider);

    public void Register(IDspProcessorFactory factory) => Add(factory);

    /// <summary>What the plugin registered, whether or not it may be asked.</summary>
    public IReadOnlyList<T> Providers<T>()
    {
        lock (_providers) return _providers.OfType<T>().ToList();
    }

    /// <summary>Tells the plugin the user switched a permission.</summary>
    public void PermissionsChanged() => _permissions.Raise();

    public void Stop()
    {
        _gate.Stop();
        _services.LanguageChanged -= OnLanguageChanged;
        _languageChanged = null;
        _permissions.Detach();
        _playback.Detach();
        _queue.Detach();
        _settings.Detach();
        lock (_providers) _providers.Clear();
        _pump.Complete();
        _handler.Stop();
        _http.Dispose();
    }

    private T Guard<T>(T value)
    {
        _gate.ThrowIfStopped();
        return value;
    }

    private void Add(object provider)
    {
        _gate.ThrowIfStopped();
        lock (_providers) _providers.Add(provider);
    }

    private void OnLanguageChanged(object? sender, EventArgs e) => _pump.Post(() => _languageChanged?.Invoke(this, EventArgs.Empty));
}

internal sealed class PermissionView(PluginGate gate, EventPump pump) : IPermissions
{
    private EventHandler? _changed;

    public bool IsGranted(string id)
    {
        gate.ThrowIfStopped();
        return gate.Allows(id);
    }

    public event EventHandler? Changed
    {
        add => _changed += value;
        remove => _changed -= value;
    }

    public void Raise() => pump.Post(() => _changed?.Invoke(this, EventArgs.Empty));

    public void Detach() => _changed = null;
}

internal sealed class GatedPlayback : IPlayback
{
    private readonly IPlayback _inner;
    private readonly PluginGate _gate;
    private readonly EventPump _pump;
    private EventHandler<PlaybackChangedEventArgs>? _changed;

    public GatedPlayback(IPlayback inner, PluginGate gate, EventPump pump)
    {
        (_inner, _gate, _pump) = (inner, gate, pump);
        inner.Changed += OnChanged;
    }

    public event EventHandler<PlaybackChangedEventArgs>? Changed
    {
        add => _changed += value;
        remove => _changed -= value;
    }

    public async Task<PlaybackSnapshot> GetSnapshotAsync(CancellationToken cancellationToken = default)
    {
        _gate.Need(PluginPermissions.PlaybackObserve);
        return await _inner.GetSnapshotAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task PlayPauseAsync(CancellationToken cancellationToken = default)
    {
        _gate.Need(PluginPermissions.PlaybackControl);
        await _inner.PlayPauseAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task NextAsync(CancellationToken cancellationToken = default)
    {
        _gate.Need(PluginPermissions.PlaybackControl);
        await _inner.NextAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task PreviousAsync(CancellationToken cancellationToken = default)
    {
        _gate.Need(PluginPermissions.PlaybackControl);
        await _inner.PreviousAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task SeekAsync(TimeSpan position, CancellationToken cancellationToken = default)
    {
        _gate.Need(PluginPermissions.PlaybackControl);
        await _inner.SeekAsync(position, cancellationToken).ConfigureAwait(false);
    }

    public async Task SetVolumeAsync(double volume, CancellationToken cancellationToken = default)
    {
        _gate.Need(PluginPermissions.PlaybackControl);
        await _inner.SetVolumeAsync(volume, cancellationToken).ConfigureAwait(false);
    }

    public void Detach()
    {
        _inner.Changed -= OnChanged;
        _changed = null;
    }

    private void OnChanged(object? sender, PlaybackChangedEventArgs e)
    {
        if (_gate.Allows(PluginPermissions.PlaybackObserve)) _pump.Post(() => _changed?.Invoke(this, e));
    }
}

internal sealed class GatedQueue : IQueue
{
    private readonly IQueue _inner;
    private readonly PluginGate _gate;
    private readonly EventPump _pump;
    private EventHandler<QueueChangedEventArgs>? _changed;

    public GatedQueue(IQueue inner, PluginGate gate, EventPump pump)
    {
        (_inner, _gate, _pump) = (inner, gate, pump);
        inner.Changed += OnChanged;
    }

    public event EventHandler<QueueChangedEventArgs>? Changed
    {
        add => _changed += value;
        remove => _changed -= value;
    }

    public async Task<IReadOnlyList<QueueEntry>> GetAsync(CancellationToken cancellationToken = default)
    {
        _gate.Need(PluginPermissions.QueueRead);
        return await _inner.GetAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<bool> JumpAsync(string entryId, CancellationToken cancellationToken = default)
    {
        _gate.Need(PluginPermissions.QueueEdit);
        return await _inner.JumpAsync(entryId, cancellationToken).ConfigureAwait(false);
    }

    public async Task<bool> RemoveAsync(string entryId, CancellationToken cancellationToken = default)
    {
        _gate.Need(PluginPermissions.QueueEdit);
        return await _inner.RemoveAsync(entryId, cancellationToken).ConfigureAwait(false);
    }

    public async Task<bool> MoveAsync(string entryId, int newIndex, CancellationToken cancellationToken = default)
    {
        _gate.Need(PluginPermissions.QueueEdit);
        return await _inner.MoveAsync(entryId, newIndex, cancellationToken).ConfigureAwait(false);
    }

    public async Task ClearUpcomingAsync(CancellationToken cancellationToken = default)
    {
        _gate.Need(PluginPermissions.QueueEdit);
        await _inner.ClearUpcomingAsync(cancellationToken).ConfigureAwait(false);
    }

    public void Detach()
    {
        _inner.Changed -= OnChanged;
        _changed = null;
    }

    private void OnChanged(object? sender, QueueChangedEventArgs e)
    {
        if (_gate.Allows(PluginPermissions.QueueRead)) _pump.Post(() => _changed?.Invoke(this, e));
    }
}

/// <summary>The plugin's settings need no permission; this only delivers their events in order and refuses a stopped plugin.</summary>
internal sealed class ForwardedSettings : IPluginSettings
{
    private readonly IPluginSettings _inner;
    private readonly PluginGate _gate;
    private readonly EventPump _pump;
    private EventHandler<SettingEventArgs>? _changed;
    private EventHandler<SettingEventArgs>? _buttonClicked;

    public ForwardedSettings(IPluginSettings inner, PluginGate gate, EventPump pump)
    {
        (_inner, _gate, _pump) = (inner, gate, pump);
        inner.Changed += OnChanged;
        inner.ButtonClicked += OnButtonClicked;
    }

    public event EventHandler<SettingEventArgs>? Changed
    {
        add => _changed += value;
        remove => _changed -= value;
    }

    public event EventHandler<SettingEventArgs>? ButtonClicked
    {
        add => _buttonClicked += value;
        remove => _buttonClicked -= value;
    }

    public Task DeclareAsync(IReadOnlyList<SettingField> fields, CancellationToken cancellationToken = default)
    {
        _gate.ThrowIfStopped();
        return _inner.DeclareAsync(fields, cancellationToken);
    }

    public Task<string?> GetAsync(string key, CancellationToken cancellationToken = default)
    {
        _gate.ThrowIfStopped();
        return _inner.GetAsync(key, cancellationToken);
    }

    public void Detach()
    {
        _inner.Changed -= OnChanged;
        _inner.ButtonClicked -= OnButtonClicked;
        _changed = null;
        _buttonClicked = null;
    }

    private void OnChanged(object? sender, SettingEventArgs e) => _pump.Post(() => _changed?.Invoke(this, e));

    private void OnButtonClicked(object? sender, SettingEventArgs e) => _pump.Post(() => _buttonClicked?.Invoke(this, e));
}

internal sealed class GatedSecrets(ISecrets inner, PluginGate gate, string prefix, Action<string, bool> changed) : ISecrets
{
    public async Task<string?> GetAsync(string name, CancellationToken cancellationToken = default)
    {
        gate.Need(PluginPermissions.Secrets);
        return await inner.GetAsync(prefix + Checked(name), cancellationToken).ConfigureAwait(false);
    }

    public async Task SetAsync(string name, string secret, CancellationToken cancellationToken = default)
    {
        gate.Need(PluginPermissions.Secrets);
        await inner.SetAsync(prefix + Checked(name), secret, cancellationToken).ConfigureAwait(false);
        changed(name, true);
    }

    public async Task DeleteAsync(string name, CancellationToken cancellationToken = default)
    {
        gate.Need(PluginPermissions.Secrets);
        await inner.DeleteAsync(prefix + Checked(name), cancellationToken).ConfigureAwait(false);
        changed(name, false);
    }

    private static string Checked(string name) =>
        string.IsNullOrWhiteSpace(name) ? throw new ArgumentException("A secret needs a name.", nameof(name)) : name;
}