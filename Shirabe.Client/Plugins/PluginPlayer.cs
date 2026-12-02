using System.Runtime.CompilerServices;

using Shirabe.Client.ViewModels;
using Shirabe.Core.Library;
using Shirabe.Core.Playback;
using Shirabe.Plugins;

using CorePlaybackState = Shirabe.Core.Playback.PlaybackState;
using PlaybackState = Shirabe.Plugins.PlaybackState;

namespace Shirabe.Client.Plugins;

/// <summary>
/// Gives plugins the player: what plays, and the controls. Every read and write happens on the UI thread, where
/// <see cref="PlayerViewModel"/> lives; the events are raised there too, and the plugin host hands them to the plugin on
/// its own thread. Create it on the UI thread. Permissions are checked by the host, not here.
/// </summary>
internal sealed class PluginPlayback : IPlayback
{
    private readonly PlayerViewModel _player;
    private readonly UiThread _ui = new();

    public PluginPlayback(PlayerViewModel player)
    {
        _player = player;
        player.TrackLoaded += (_, _) => Raise(PlaybackChangeReason.Loaded);
        player.Seeked += (_, _) => Raise(PlaybackChangeReason.Seeked);
        player.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(PlayerViewModel.IsPlaying)) return;

            Raise(_player.IsPlaying ? PlaybackChangeReason.Resumed
                : _player.State == CorePlaybackState.Stopped ? PlaybackChangeReason.Stopped : PlaybackChangeReason.Paused);
        };
    }

    public event EventHandler<PlaybackChangedEventArgs>? Changed;

    public Task<PlaybackSnapshot> GetSnapshotAsync(CancellationToken cancellationToken = default) =>
        _ui.RunAsync(Snapshot, cancellationToken);

    public Task PlayPauseAsync(CancellationToken cancellationToken = default) =>
        _ui.RunAsync(() =>
        {
            if (_player.HasMedia) _player.TogglePlayPauseCommand.Execute(null); // Execute does not look at CanExecute
        }, cancellationToken);

    public Task NextAsync(CancellationToken cancellationToken = default) =>
        _ui.RunAsync(() => _player.HasMedia ? _player.NextCommand.ExecuteAsync(null) : Task.CompletedTask, cancellationToken);

    public Task PreviousAsync(CancellationToken cancellationToken = default) =>
        _ui.RunAsync(() => _player.HasMedia ? _player.PreviousCommand.ExecuteAsync(null) : Task.CompletedTask, cancellationToken);

    public Task SeekAsync(TimeSpan position, CancellationToken cancellationToken = default) =>
        _ui.RunAsync(() => _player.SeekTo(position < TimeSpan.Zero ? TimeSpan.Zero : position), cancellationToken);

    public Task SetVolumeAsync(double volume, CancellationToken cancellationToken = default)
    {
        if (double.IsNaN(volume)) throw new ArgumentOutOfRangeException(nameof(volume));
        return _ui.RunAsync(() => _player.Volume = Math.Clamp(volume, 0, 1), cancellationToken);
    }

    private void Raise(PlaybackChangeReason reason)
    {
        if (Changed is { } handler) handler(this, new PlaybackChangedEventArgs(Snapshot(), reason));
    }

    // Stopped means nothing is loaded. A song that ended at the end of the queue is still loaded (rewound), so it counts as paused.
    private PlaybackSnapshot Snapshot()
    {
        if (_player.CurrentTrack is not { } track)
            return new PlaybackSnapshot(null, PlaybackState.Stopped, TimeSpan.Zero, null, _player.EffectiveSpeed, _player.Volume);

        var duration = _player.DurationSeconds > 0 ? TimeSpan.FromSeconds(_player.DurationSeconds) : track.Duration;
        return new PlaybackSnapshot(PluginTracks.From(track),
            _player.State == CorePlaybackState.Playing ? PlaybackState.Playing : PlaybackState.Paused,
            _player.EnginePosition, duration, _player.EffectiveSpeed, _player.Volume);
    }
}

/// <summary>Gives plugins the play queue. Entry ids are made up here and last as long as the entry is in the queue.</summary>
internal sealed class PluginQueue : IQueue
{
    private readonly PlayerViewModel _player;
    private readonly UiThread _ui = new();
    private readonly ConditionalWeakTable<QueueItem, string> _ids = new();

    public PluginQueue(PlayerViewModel player)
    {
        _player = player;
        player.TrackLoaded += (_, _) => Raise(); // the current entry moved
        player.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(PlayerViewModel.QueueItems)) Raise();
        };
    }

    public event EventHandler<QueueChangedEventArgs>? Changed;

    public Task<IReadOnlyList<QueueEntry>> GetAsync(CancellationToken cancellationToken = default) =>
        _ui.RunAsync(Entries, cancellationToken);

    public Task<bool> JumpAsync(string entryId, CancellationToken cancellationToken = default) =>
        _ui.RunAsync(async () =>
        {
            if (Find(entryId) is not { } item) return false;

            await _player.PlayQueueItemCommand.ExecuteAsync(item);
            return true;
        }, cancellationToken);

    public Task<bool> RemoveAsync(string entryId, CancellationToken cancellationToken = default) =>
        _ui.RunAsync(() => Find(entryId) is { } item && _player.RemoveFromQueue(item), cancellationToken);

    public Task<bool> MoveAsync(string entryId, int newIndex, CancellationToken cancellationToken = default) =>
        _ui.RunAsync(() => Find(entryId) is { } item && _player.MoveInQueue(item, newIndex), cancellationToken);

    public Task ClearUpcomingAsync(CancellationToken cancellationToken = default) =>
        _ui.RunAsync(() => _player.ClearQueueCommand.Execute(null), cancellationToken);

    private void Raise()
    {
        if (Changed is { } handler) handler(this, new QueueChangedEventArgs(Entries()));
    }

    private IReadOnlyList<QueueEntry> Entries() =>
        [.. _player.QueueItems.Select(item => new QueueEntry(IdOf(item), PluginTracks.From(item.Track), item.IsCurrent))];

    private string IdOf(QueueItem item) => _ids.GetValue(item, _ => Guid.NewGuid().ToString("N"));

    private QueueItem? Find(string id) => _player.QueueItems.FirstOrDefault(item => IdOf(item) == id);
}

internal static class PluginTracks
{
    public static TrackInfo From(TrackSummary track)
    {
        // A song that was dropped on the window has "Local file" where an artist would be; that is not a name.
        IReadOnlyList<string> artists = track.Artists.Count > 0 ? [.. track.Artists.Select(a => a.Name)]
            : track.Artist is { } artist && artist != PlayerViewModel.DroppedFileArtist ? [artist] : [];
        return new TrackInfo(track.Title, artists, track.Album, track.Duration);
    }
}

/// <summary>Runs work on the UI thread and hands back the result; inline when there is no UI context (tests).</summary>
internal sealed class UiThread
{
    private readonly SynchronizationContext? _context = SynchronizationContext.Current;

    public Task<T> RunAsync<T>(Func<T> work, CancellationToken cancellationToken) =>
        RunAsync(() => Task.FromResult(work()), cancellationToken);

    public Task RunAsync(Action work, CancellationToken cancellationToken) =>
        RunAsync(() =>
        {
            work();
            return Task.CompletedTask;
        }, cancellationToken);

    public Task RunAsync(Func<Task> work, CancellationToken cancellationToken) =>
        RunAsync(async () =>
        {
            await work();
            return true;
        }, cancellationToken);

    public Task<T> RunAsync<T>(Func<Task<T>> work, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_context is null) return work();

        var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        _context.Post(async _ =>
        {
            try
            {
                done.SetResult(await work());
            }
            catch (Exception ex)
            {
                done.SetException(ex);
            }
        }, null);
        return done.Task.WaitAsync(cancellationToken);
    }
}