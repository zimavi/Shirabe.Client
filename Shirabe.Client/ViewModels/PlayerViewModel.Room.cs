using CommunityToolkit.Mvvm.ComponentModel;

using Shirabe.Client.Localization;
using Shirabe.Core.Library;
using Shirabe.Core.Media;
using Shirabe.Core.Playback;
using Shirabe.Rooms;

namespace Shirabe.Client.ViewModels;

/// <summary>What the player's controls do while this user is a member of someone's room: they ask the host.</summary>
public interface IRoomControls
{
    bool CanControl { get; }
    void Play();
    void Pause();

    /// <summary>This member, who had paused only for themselves, listens again.</summary>
    void Resume();

    void Next();
    void Previous();
    void Seek(TimeSpan position);
    void Jump(QueueItem item);
    void Remove(QueueItem item);
    void Move(QueueItem item, int index);

    /// <summary>Puts songs into the room's queue.</summary>
    /// <param name="playNow">The user pressed Play on them: they start at once, if the host allows that.</param>
    Task AddAsync(IReadOnlyList<TrackSummary> tracks, bool asNext, bool playNow);
}

// The player while in someone else's room: the room decides what plays; this user's own queue waits untouched.
public partial class PlayerViewModel
{
    private readonly PlaybackQueue _roomQueue = new(); // only what the queue panel shows
    private IRoomControls? _room;
    private PlayerSession? _beforeRoom;
    private double? _roomSpeed;
    private bool _pausedForMe;

    public bool IsRoomMember => _room is not null;

    /// <summary>Play, pause, seek and skip reach what plays, not only this user's own sound.</summary>
    public bool CanControlPlayback => _room?.CanControl ?? true;

    /// <summary>Why some controls are greyed out in someone else's room; null outside one.</summary>
    public string? RoomLockTip => _room is null
        ? null
        : Loc.Get(_room.CanControl ? "Room_HostSets" : "Room_NoControl");

    /// <summary>The loaded song went on by itself to what the room said follows.</summary>
    public event Action? RoomAdvanced;

    private bool CanToggle => _room is not null || HasMedia;

    private bool CanSkip => _room?.CanControl ?? HasMedia;

    private bool CanChangeQueueModes => _room is null;

    /// <summary>What a room told of the current song, for one this user has no copy of.</summary>
    [ObservableProperty]
    public partial SongDetails? RoomDetails { get; set; }

    public void EnterRoom(IRoomControls room)
    {
        _beforeRoom = Capture();
        _room = room;
        _pausedForMe = false;
        RoomUnload(null);
        ApplySection(new TrackSummary(Guid.Empty, "", DroppedFileArtist, null, null, ""), null);
        QueueItems = [];
        RefreshRoomState();
    }

    /// <summary>Back to this user's own queue, paused where it was left.</summary>
    public async Task LeaveRoomAsync()
    {
        if (_room is null) return;

        RoomUnload(null);
        RoomDetails = null;
        _room = null;
        _roomSpeed = null;
        ApplySpeed();
        QueueItems = [.. _queue.Items];
        RefreshRoomState();

        if (_beforeRoom?.Track is not { } track) return;
        if (!await TryLoadAsync(track, play: false))
        {
            ErrorMessage = null; // gone meanwhile; the user did not ask for it now
            return;
        }

        var position = Math.Clamp(_beforeRoom.PositionSeconds, 0, DurationSeconds);
        _player.Seek(TimeSpan.FromSeconds(position));
        SetPosition(position);
    }

    /// <summary>The permission changed.</summary>
    public void RefreshRoomState()
    {
        OnPropertyChanged(nameof(IsRoomMember));
        OnPropertyChanged(nameof(CanControlPlayback));
        OnPropertyChanged(nameof(RoomLockTip));
        TogglePlayPauseCommand.NotifyCanExecuteChanged();
        NextCommand.NotifyCanExecuteChanged();
        PreviousCommand.NotifyCanExecuteChanged();
        ToggleShuffleCommand.NotifyCanExecuteChanged();
        CycleRepeatCommand.NotifyCanExecuteChanged();
        ClearQueueCommand.NotifyCanExecuteChanged();
    }

    /// <summary>The room's queue, for the queue panel. A song this user lacks is there by its tags only.</summary>
    public void ShowRoomQueue(IReadOnlyList<TrackSummary> tracks, int current)
    {
        if (_room is null) return;
        if (tracks.Count > 0) _roomQueue.SetQueue(tracks, Math.Clamp(current, 0, tracks.Count - 1));
        QueueItems = tracks.Count > 0 ? [.. _roomQueue.Items] : [];
    }

    /// <param name="from">Where the audio comes from, for a song that is not a file of this user's.</param>
    public Task<bool> RoomLoadAsync(TrackSummary track, IMediaSource? from = null) =>
        TryLoadAsync(track, play: false, from);

    /// <summary>Nothing sounds; <paramref name="shown"/> names what the room plays all the same.</summary>
    public void RoomUnload(TrackSummary? shown)
    {
        _preloaded.Clear();
        _planned = null;
        _ = _preloader?.SetNextAsync(null);
        _ = _video?.LoadAsync(null);
        _player.Release();
        HasMedia = false;
        CurrentTrack = null;
        ArtworkPath = null;
        SetPosition(0);
        DurationSeconds = 0;
        Title = shown?.Title ?? Loc.Get("Player_NothingPlaying");
        Subtitle = shown?.Artist;
        Album = shown?.Album;
    }

    public void RoomPlay()
    {
        if (HasMedia && !_pausedForMe) _player.Play();
    }

    public void RoomPause() => _player.Pause();

    public void RoomSeek(TimeSpan position)
    {
        if (!HasMedia) return;
        _player.Seek(position);
        RefreshPosition();
        Seeked?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>The host's speed, which everyone follows.</summary>
    public void SetRoomSpeed(double speed)
    {
        if (_room is null || _roomSpeed == speed) return;
        _roomSpeed = speed;
        ApplySpeed();
    }

    public async Task RoomPrepareAsync(TrackSummary? next, TimeSpan crossfade, IMediaSource? from = null)
    {
        if (_preloader is null || _room is null) return;

        try
        {
            if (next is null || CurrentTrack is not { } current)
            {
                await _preloader.SetNextAsync(null);
                return;
            }

            var gain = from is null ? await GainOfAsync(next) : 1;
            var source = from ?? MediaSources.FromUri(next.MediaUri);
            _preloaded.Add(source, new QueueItem(next));
            await _preloader.SetNextAsync(source, FollowsOnAlbum(current, next) ? TimeSpan.Zero : crossfade, gain);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException
                                       or UriFormatException or NotSupportedException or OperationCanceledException)
        {
            // The song gets its turn when the host reaches it, and that says what is wrong with it.
        }
    }

    // Pauses the room when the member may, their own sound when not.
    private void PauseInRoom()
    {
        if (_room!.CanControl) _room.Pause();
        else if (_player.State == PlaybackState.Playing)
        {
            _pausedForMe = true;
            _player.Pause();
        }
    }

    private void PlayInRoom()
    {
        if (_pausedForMe)
        {
            _pausedForMe = false;
            _room!.Resume();
        }
        else if (_room!.CanControl) _room.Play();
    }
}