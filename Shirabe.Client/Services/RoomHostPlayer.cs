using System.ComponentModel;
using System.Runtime.CompilerServices;

using Shirabe.Audio;
using Shirabe.Client.ViewModels;
using Shirabe.Core.Library;
using Shirabe.Core.Playback;
using Shirabe.Rooms;

namespace Shirabe.Client.Services;

/// <summary>The app's player as a room's host sees it.</summary>
public sealed class RoomHostPlayer : IHostPlayer, IDisposable
{
    private readonly PlayerViewModel _player;
    private readonly SongIndex _songs;
    private readonly ConditionalWeakTable<QueueItem, object> _ids = [];

    // Songs members sent, by the address they have in the queue. Kept while they are in it.
    private readonly Dictionary<string, ArrivingSong> _sent = [];

    // Smaller copies of the current and next song, made once for all who need them.
    private readonly Dictionary<Guid, Task<HostSong?>> _smaller = [];
    private readonly Func<Stream, CancellationToken, byte[]> _compress;

    private readonly Func<TrackSummary, Task<SongDetails?>> _details;

    // The entry whose song is loaded. While the next one loads, the queue has moved on but the position has not.
    private QueueItem? _loaded;

    public RoomHostPlayer(PlayerViewModel player, SongIndex songs,
        Func<Stream, CancellationToken, byte[]>? compress = null,
        Func<TrackSummary, Task<SongDetails?>>? details = null)
    {
        _details = details ?? (_ => Task.FromResult<SongDetails?>(null));
        _compress = compress ?? OpusCompressor.Compress;
        _player = player;
        _songs = songs;
        _loaded = Marked();
        _player.MemorySources = uri => _sent.TryGetValue(uri, out var song) ? new ArrivingSource(song) : null;
        _player.PropertyChanged += OnPlayerChanged;
        _player.TrackLoaded += OnTrackLoaded;
        _player.Seeked += OnSeeked;
    }

    public event Action? Changed;

    public IReadOnlyList<HostEntry> Queue =>
        _player.QueueItems.Select(item => new HostEntry(Id(item), SongIndex.Tags(item.Track))).ToList();

    public int CurrentIndex
    {
        get
        {
            var index = IndexOf(_loaded);
            return index >= 0 ? index : IndexOf(Marked());
        }
    }

    public bool IsPlaying => _player.IsPlaying;

    public TimeSpan Position => _player.EnginePosition;

    public double Speed => _player.EffectiveSpeed;

    public void Play() => _player.Play();

    public void Pause() => _player.Pause();

    public void Seek(TimeSpan position) => _player.SeekTo(position);

    public void Next()
    {
        if (_player.NextCommand.CanExecute(null)) _player.NextCommand.Execute(null);
    }

    public void Previous()
    {
        if (_player.PreviousCommand.CanExecute(null)) _player.PreviousCommand.Execute(null);
    }

    public bool Jump(Guid id)
    {
        if (Find(id) is not { } item) return false;
        _player.PlayQueueItemCommand.Execute(item);
        return true;
    }

    public long HeldBytes
    {
        get
        {
            var queued = _player.QueueItems.Select(item => item.Track.MediaUri).ToHashSet();
            foreach (var gone in _sent.Keys.Where(uri => !queued.Contains(uri)).ToList()) _sent.Remove(gone);
            return _sent.Values.Sum(song => song.Length);
        }
    }

    public async Task<Guid?> AddAsync(RoomTrack track, bool playNext, ArrivingSong? sent = null)
    {
        TrackSummary? mine;
        if (sent is not null)
        {
            mine = RoomMemberPlayer.Streamed(track);
            _sent[mine.MediaUri] = sent;
        }
        else
        {
            // A song already sent counts as one the host has.
            mine = await _songs.FindAsync(track) ?? _player.QueueItems.Select(item => item.Track).FirstOrDefault(t =>
                _sent.ContainsKey(t.MediaUri) && SongMatch.Same(SongIndex.Tags(t), track));
            if (mine is null) return null;
        }

        var before = _player.QueueItems.ToHashSet();
        await (playNext ? _player.PlayNextAsync(mine) : _player.EnqueueAsync(mine));
        return _player.QueueItems.FirstOrDefault(item => !before.Contains(item)) is { } added ? Id(added) : null;
    }

    public HostSong? Open(Guid id)
    {
        if (Find(id) is not { } item || Original(item) is not { } song) return null;
        return song with { CanShrink = RoomSongs.CanShrink(song, SongIndex.Tags(item.Track).DurationMs) };
    }

    private HostSong? Original(QueueItem item)
    {
        if (!_sent.TryGetValue(item.Track.MediaUri, out var song)) return FileOf(item.Track.MediaUri);

        return new HostSong(song.Length, (offset, buffer) =>
        {
            using var stream = song.OpenRead();
            stream.Position = offset;
            return stream.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
        }, song.Compressed);
    }

    public Task<SongDetails?> DetailsAsync(Guid id)
    {
        if (Find(id) is not { } item) return Task.FromResult<SongDetails?>(null);
        return _sent.TryGetValue(item.Track.MediaUri, out var sent)
            ? Task.FromResult(sent.Details)
            : _details(item.Track);
    }

    public Task<HostSong?> CompressAsync(Guid id)
    {
        var near = Queue.Skip(Math.Max(0, CurrentIndex)).Take(2).Select(entry => entry.Id).ToList();
        foreach (var old in _smaller.Keys.Where(key => key != id && !near.Contains(key)).ToList()) _smaller.Remove(old);

        if (!_smaller.TryGetValue(id, out var made))
            _smaller[id] = made = Find(id) is { } item && Open(id) is { } song
                ? RoomSongs.SmallerAsync(song, SongIndex.Tags(item.Track).DurationMs, _compress)
                : Task.FromResult<HostSong?>(null);
        return made;
    }

    /// <summary>A song's file, to send; null when it is no file.</summary>
    // Opened for each part, so that it is never held: its tags can still be written while it is sent.
    public static HostSong? FileOf(string mediaUri)
    {
        if (!Uri.TryCreate(mediaUri, UriKind.Absolute, out var uri) || !uri.IsFile) return null;

        var file = new FileInfo(uri.LocalPath);
        if (!file.Exists) return null;

        var path = file.FullName;
        return new HostSong(file.Length, (offset, buffer) =>
        {
            using var handle = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var filled = 0;
            while (filled < buffer.Length &&
                   RandomAccess.Read(handle, buffer.AsSpan(filled), offset + filled) is var read and > 0)
                filled += read;
            return filled;
        });
    }

    public bool Remove(Guid id) => Find(id) is { } item && _player.RemoveFromQueue(item);

    public bool Move(Guid id, int index) => Find(id) is { } item && _player.MoveInQueue(item, index);

    private Guid Id(QueueItem item) => (Guid)_ids.GetValue(item, _ => Guid.NewGuid());

    private QueueItem? Find(Guid id) => _player.QueueItems.FirstOrDefault(item => Id(item) == id);

    private QueueItem? Marked() => _player.QueueItems.FirstOrDefault(item => item.IsCurrent);

    private int IndexOf(QueueItem? item)
    {
        for (var i = 0; item is not null && i < _player.QueueItems.Count; i++)
            if (_player.QueueItems[i] == item)
                return i;
        return -1;
    }

    private void OnPlayerChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(PlayerViewModel.IsPlaying) or nameof(PlayerViewModel.QueueItems)
            or nameof(PlayerViewModel.SpeedText)) Changed?.Invoke();
    }

    private void OnTrackLoaded(object? sender, EventArgs e)
    {
        _loaded = Marked();
        // The host has every song but those members sent.
        _player.RoomDetails = _loaded is { } item ? _sent.GetValueOrDefault(item.Track.MediaUri)?.Details : null;
        Changed?.Invoke();
    }

    private void OnSeeked(object? sender, EventArgs e) => Changed?.Invoke();

    public void Dispose()
    {
        // Sent songs end with the room. The one playing may finish.
        foreach (var item in _player.QueueItems.Where(item => _sent.ContainsKey(item.Track.MediaUri)).ToList())
            _player.RemoveFromQueue(item);
        _ = HeldBytes; // lets go of the bytes of what left the queue
        _player.RoomDetails = null;
        _player.PropertyChanged -= OnPlayerChanged;
        _player.TrackLoaded -= OnTrackLoaded;
        _player.Seeked -= OnSeeked;
    }
}