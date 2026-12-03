using System.Collections.Concurrent;

using Shirabe.Client.Localization;
using Shirabe.Client.Services;
using Shirabe.Client.ViewModels;
using Shirabe.Core.Library;
using Shirabe.PluginHost;
using Shirabe.Plugins;

namespace Shirabe.Client.Plugins;

/// <summary>What a plugin said to the user with <see cref="IPluginHost.Notify"/>.</summary>
public sealed record PluginNotification(string PluginId, string Message);

/// <summary>
/// What the app gives its plugins (see <see cref="IPluginServices"/>): secure storage, the language, a log and notifications,
/// and, once <see cref="UsePlayer"/> was called, the player and the queue. Until then a plugin that asks for them gets an
/// exception that says so.
/// </summary>
public sealed class PluginServices : IPluginServices
{
    private const int LogLines = 100;

    private readonly ConcurrentDictionary<string, Queue<string>> _logs = new();

    /// <param name="secretStore">The platform's secure storage; null where there is none, and secrets then stay in memory.</param>
    public PluginServices(ISecretStore? secretStore)
    {
        Secrets = new PluginSecrets(secretStore);
        SecretsInMemoryOnly = secretStore is null;
        Loc.Instance.LanguageChanged += (_, _) => LanguageChanged?.Invoke(this, EventArgs.Empty);
    }

    // Replaced once, on the UI thread, before the plugins start; they read it from other threads.
    private volatile IPlayback _playback = new UnavailablePlayback();
    private volatile IQueue _queue = new UnavailableQueue();

    public IPlayback Playback => _playback;

    public IQueue Queue => _queue;

    /// <summary>Offers the player and the queue to plugins. Call it on the UI thread, before the plugins are loaded.</summary>
    public void UsePlayer(PlayerViewModel player)
    {
        _playback = new PluginPlayback(player);
        _queue = new PluginQueue(player);
    }

    private IPluginCovers? _covers;

    /// <summary>The covers plugins found, so that removing a plugin with its data forgets them.</summary>
    public void UseCovers(IPluginCovers covers) => _covers = covers;

    public Task DeleteDataAsync(string pluginId) => _covers?.ForgetCoversAsync(pluginId) ?? Task.CompletedTask;

    public ISecrets Secrets { get; }

    /// <summary>True when secrets are lost when Shirabe closes, so the page says so.</summary>
    public bool SecretsInMemoryOnly { get; }

    public string Language => Loc.Instance.InUse.Name;

    public event EventHandler? LanguageChanged;

    /// <summary>A plugin wants a message shown. Raised from any thread.</summary>
    public event EventHandler<PluginNotification>? Notified;

    /// <summary>A line was added to a plugin's log. Raised from any thread.</summary>
    public event EventHandler<string>? Logged;

    public void Log(string pluginId, string message)
    {
        var lines = _logs.GetOrAdd(pluginId, _ => new Queue<string>());
        lock (lines)
        {
            lines.Enqueue($"{DateTime.Now:HH:mm:ss} {message}");
            while (lines.Count > LogLines) lines.Dequeue();
        }

        Logged?.Invoke(this, pluginId);
    }

    public void Notify(string pluginId, string message) => Notified?.Invoke(this, new PluginNotification(pluginId, message));

    /// <summary>The last lines a plugin and the host wrote about it, oldest first.</summary>
    public IReadOnlyList<string> LogOf(string pluginId)
    {
        if (!_logs.TryGetValue(pluginId, out var lines)) return [];

        lock (lines) return [.. lines];
    }
}

/// <summary>The platform's secure storage for plugins; a dictionary when the platform has none.</summary>
internal sealed class PluginSecrets(ISecretStore? store) : ISecrets
{
    private readonly ConcurrentDictionary<string, string> _memory = new();

    public Task<string?> GetAsync(string name, CancellationToken cancellationToken = default) =>
        store is null
            ? Task.FromResult(_memory.GetValueOrDefault(name))
            : Task.Run(() => store.Read(name), cancellationToken);

    public Task SetAsync(string name, string secret, CancellationToken cancellationToken = default)
    {
        if (store is null)
        {
            _memory[name] = secret;
            return Task.CompletedTask;
        }

        return Task.Run(() => store.Write(name, secret), cancellationToken);
    }

    public Task DeleteAsync(string name, CancellationToken cancellationToken = default)
    {
        if (store is null)
        {
            _memory.TryRemove(name, out _);
            return Task.CompletedTask;
        }

        return Task.Run(() => store.Delete(name), cancellationToken);
    }
}

internal sealed class UnavailablePlayback : IPlayback
{
    // A new exception every time: a shared one would collect the stack traces of every plugin that ever called it.
    private static NotSupportedException Reason => new("This version of Shirabe does not offer the player to plugins yet.");

    public event EventHandler<PlaybackChangedEventArgs>? Changed
    {
        add { }
        remove { }
    }

    public Task<PlaybackSnapshot> GetSnapshotAsync(CancellationToken cancellationToken = default) => Task.FromException<PlaybackSnapshot>(Reason);

    public Task PlayPauseAsync(CancellationToken cancellationToken = default) => Task.FromException(Reason);

    public Task NextAsync(CancellationToken cancellationToken = default) => Task.FromException(Reason);

    public Task PreviousAsync(CancellationToken cancellationToken = default) => Task.FromException(Reason);

    public Task SeekAsync(TimeSpan position, CancellationToken cancellationToken = default) => Task.FromException(Reason);

    public Task SetVolumeAsync(double volume, CancellationToken cancellationToken = default) => Task.FromException(Reason);
}

internal sealed class UnavailableQueue : IQueue
{
    private static NotSupportedException Reason => new("This version of Shirabe does not offer the play queue to plugins yet.");

    public event EventHandler<QueueChangedEventArgs>? Changed
    {
        add { }
        remove { }
    }

    public Task<IReadOnlyList<QueueEntry>> GetAsync(CancellationToken cancellationToken = default) =>
        Task.FromException<IReadOnlyList<QueueEntry>>(Reason);

    public Task<bool> JumpAsync(string entryId, CancellationToken cancellationToken = default) => Task.FromException<bool>(Reason);

    public Task<bool> RemoveAsync(string entryId, CancellationToken cancellationToken = default) => Task.FromException<bool>(Reason);

    public Task<bool> MoveAsync(string entryId, int newIndex, CancellationToken cancellationToken = default) => Task.FromException<bool>(Reason);

    public Task ClearUpcomingAsync(CancellationToken cancellationToken = default) => Task.FromException(Reason);
}