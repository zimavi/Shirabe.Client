using System.ComponentModel;
using System.Runtime.CompilerServices;

using Shirabe.Client.ViewModels;
using Shirabe.Core.Playback;
using Shirabe.Rooms;

namespace Shirabe.Client.Services;

/// <summary>The app's player as a room's host sees it.</summary>
public sealed class RoomHostPlayer : IHostPlayer, IDisposable
{
    private readonly PlayerViewModel _player;
    private readonly SongIndex _songs;
    private readonly ConditionalWeakTable<QueueItem, object> _ids = [];

    // The entry whose song is loaded. While the next one loads, the queue has moved on but the position has not.
    private QueueItem? _loaded;

    public RoomHostPlayer(PlayerViewModel player, SongIndex songs)
    {
        _player = player;
        _songs = songs;
        _loaded = Marked();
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

    public async Task<Guid?> AddAsync(RoomTrack track, bool playNext)
    {
        if (await _songs.FindAsync(track) is not { } mine) return null;

        var before = _player.QueueItems.ToHashSet();
        await (playNext ? _player.PlayNextAsync(mine) : _player.EnqueueAsync(mine));
        return _player.QueueItems.FirstOrDefault(item => !before.Contains(item)) is { } added ? Id(added) : null;
    }

    // Opened for each part, so that the file is never held: its tags can still be written while it is sent.
    public HostSong? Open(Guid id)
    {
        if (Find(id) is not { } item || !Uri.TryCreate(item.Track.MediaUri, UriKind.Absolute, out var uri) ||
            !uri.IsFile) return null;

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
        Changed?.Invoke();
    }

    private void OnSeeked(object? sender, EventArgs e) => Changed?.Invoke();

    public void Dispose()
    {
        _player.PropertyChanged -= OnPlayerChanged;
        _player.TrackLoaded -= OnTrackLoaded;
        _player.Seeked -= OnSeeked;
    }
}