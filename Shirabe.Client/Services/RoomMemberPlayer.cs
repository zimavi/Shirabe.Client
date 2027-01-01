using Shirabe.Audio;
using Shirabe.Client.Localization;
using Shirabe.Client.ViewModels;
using Shirabe.Core.Library;
using Shirabe.Core.Media;
using Shirabe.Core.Playback;
using Shirabe.Rooms;

namespace Shirabe.Client.Services;

/// <summary>A song a room holds in memory, as something the player can load.</summary>
internal sealed class ArrivingSource(ArrivingSong song) : IMediaSource
{
    public Task<Stream> OpenReadAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(song.OpenRead());
}

/// <summary>
/// The app's player as a member of a room: it plays what the session says with this library's files, and its controls
/// ask the host. Make it, give it the session with <see cref="Join"/>, and <see cref="LeaveAsync"/> when the room is over.
/// </summary>
/// <param name="tell">Shows the user a short message, such as why something was not done.</param>
public sealed class RoomMemberPlayer(PlayerViewModel player, SongIndex songs, Action<string> tell,
    Func<Stream, CancellationToken, byte[]>? compress = null,
    Func<TrackSummary, Task<SongDetails?>>? details = null)
    : IMemberPlayer, IRoomControls
{
    private RoomMemberSession? _session;
    private IReadOnlyList<(QueueItem Item, Guid Id)> _shown = [];
    private (long Revision, Guid? Current) _showing = (-1, null);
    private RoomPermission _permission;

    public event Action? Advanced;

    public TimeSpan Position => player.EnginePosition;

    public bool IsPlaying => player.State == PlaybackState.Playing;

    public double Speed
    {
        set => player.SetRoomSpeed(value);
    }

    public bool CanControl => _session?.Permission == RoomPermission.Control;

    public void Join(RoomMemberSession session)
    {
        _session = session;
        _permission = session.Permission;
        player.EnterRoom(this);
        player.RoomAdvanced += OnAdvanced;
        session.Changed += OnChanged;
    }

    public async Task LeaveAsync()
    {
        if (_session is not { } session) return;

        _session = null;
        session.Changed -= OnChanged;
        player.RoomAdvanced -= OnAdvanced;
        await player.LeaveRoomAsync();
    }

    public async Task<bool> LoadAsync(RoomTrack track, ArrivingSong? streamed = null)
    {
        if (streamed is not null)
            return _session is not null && await player.RoomLoadAsync(Streamed(track), new ArrivingSource(streamed));

        return await songs.FindAsync(track) is { } mine && _session is not null && await player.RoomLoadAsync(mine);
    }

    public async Task<bool> HasAsync(RoomTrack track) => await songs.FindAsync(track) is not null;

    public void Unload()
    {
        var current = _session?.Queue.Entries.FirstOrDefault(e => e.Id == _session.Queue.Current);
        player.RoomUnload(current is null ? null : Placeholder(current));
    }

    public async Task PrepareNextAsync(RoomTrack? next, TimeSpan crossfade, ArrivingSong? streamed = null)
    {
        var mine = next is null ? null : await songs.FindAsync(next);
        if (mine is null && next is not null && streamed is not null)
            await player.RoomPrepareAsync(Streamed(next), crossfade, new ArrivingSource(streamed));
        else await player.RoomPrepareAsync(mine, crossfade);
    }

    // The host's song as its tags say; "room:" is no file, to whoever looks for one beside it.
    internal static TrackSummary Streamed(RoomTrack track)
    {
        var id = Guid.CreateVersion7();
        return new TrackSummary(id, track.Title, track.Artist, track.Album,
            TimeSpan.FromMilliseconds(track.DurationMs), $"{PlayerViewModel.RoomScheme}{id}");
    }

    public void Play() => player.RoomPlay();

    public void Pause() => player.RoomPause();

    public void Seek(TimeSpan position) => player.RoomSeek(position);

    void IRoomControls.Play() => Ask(CommandKind.Play);

    void IRoomControls.Pause() => Ask(CommandKind.Pause);

    public void Resume()
    {
        if (_session is not { } session) return;
        player.RoomSeek(session.HostPosition);
        session.Resync();
    }

    public void Next() => Ask(CommandKind.Next);

    public void Previous() => Ask(CommandKind.Previous);

    void IRoomControls.Seek(TimeSpan position) => Ask(CommandKind.Seek, position: position);

    public void Jump(QueueItem item) => Ask(CommandKind.Jump, item);

    public void Remove(QueueItem item) => Ask(CommandKind.Remove, item);

    public void Move(QueueItem item, int index) => Ask(CommandKind.Move, item, index: index);

    public async Task AddAsync(IReadOnlyList<TrackSummary> tracks, bool asNext, bool playNow)
    {
        if (_session is not { } session) return;
        if (session.Permission == RoomPermission.Listen)
        {
            tell(Loc.Get("Room_NotAllowed"));
            return;
        }

        // Pressing Play with control of the room: the songs go next, and playback goes on to them.
        var now = playNow && CanControl;
        var wasPlaying = session.Queue.Current is not null;
        asNext |= now;
        var added = false;
        // One at a time. Each "next" goes in front of the one before, so from the last; but what is to play now goes
        // first, so that it does not wait for the others to be sent.
        var order = !asNext ? tracks : now ? tracks.Take(1).Concat(tracks.Skip(1).Reverse()) : tracks.Reverse();
        foreach (var track in order)
        {
            var tags = SongIndex.Tags(track);
            var error = await session.SendAsync(CommandKind.Add, track: tags, playNext: asNext);
            if (error is CommandError.SongMissing && session.Settings is { Streaming: true } &&
                RoomHostPlayer.FileOf(track.MediaUri) is { Length: > 0 and <= RoomLimits.MaxSongBytes } file)
            {
                tell(Loc.Get("Room_Sending", track.Title));
                error = await session.UploadAsync(tags, asNext, file, RoomSongs.CanShrink(file, tags.DurationMs)
                    ? () => RoomSongs.SmallerAsync(file, tags.DurationMs, compress ?? OpusCompressor.Compress)
                    : null, details is null ? null : await details(track));
            }

            if (_session != session) return; // left meanwhile
            if (error is null && !added && now && wasPlaying) Ask(CommandKind.Next);
            added |= error is null;
            if (error is CommandError.SongMissing) tell(Loc.Get("Room_HostLacks", track.Title));
            else if (error is not null)
            {
                Tell(error.Value);
                break;
            }
        }
    }

    private async void Ask(CommandKind kind, QueueItem? item = null, TimeSpan position = default, int index = 0)
    {
        if (_session is not { } session) return;

        var entry = _shown.FirstOrDefault(s => s.Item == item).Id;
        if (item is not null && entry == Guid.Empty) return;
        if (await session.SendAsync(kind, item is null ? null : entry,
                positionMs: Math.Max(0, (long)position.TotalMilliseconds), index: index) is { } error)
            Tell(error);
    }

    private void Tell(CommandError error)
    {
        // An entry that went meanwhile needs no words.
        if (error == CommandError.NotAllowed) tell(Loc.Get("Room_NotAllowed"));
        else if (error == CommandError.QueueFull) tell(Loc.Get("Room_QueueFull"));
        else if (error == CommandError.NoRoom) tell(Loc.Get("Room_HostFull"));
    }

    private void OnAdvanced() => Advanced?.Invoke();

    private async void OnChanged()
    {
        if (_session is not { } session) return;

        if (_permission != session.Permission)
        {
            _permission = session.Permission;
            player.RefreshRoomState();
        }

        player.RoomDetails = session.Details;

        var queue = session.Queue;
        if (_showing == (queue.Revision, queue.Current)) return;
        _showing = (queue.Revision, queue.Current);

        var tracks = new List<TrackSummary>(queue.Entries.Count);
        foreach (var entry in queue.Entries)
            tracks.Add(await songs.FindAsync(SongIndex.Tags(Placeholder(entry))) ?? Placeholder(entry));
        if (_session != session || _showing != (queue.Revision, queue.Current)) return; // a newer one is on its way

        var current = queue.Entries.Select(e => e.Id).ToList().IndexOf(queue.Current ?? Guid.Empty);
        player.ShowRoomQueue(tracks, current);
        _shown = player.QueueItems.Zip(queue.Entries, (item, entry) => (item, entry.Id)).ToList();
    }

    // A song as its tags say, with no file.
    private static TrackSummary Placeholder(QueueEntry entry) => new(entry.Id, entry.Track.Title, entry.Track.Artist,
        entry.Track.Album, TimeSpan.FromMilliseconds(entry.Track.DurationMs), "");
}