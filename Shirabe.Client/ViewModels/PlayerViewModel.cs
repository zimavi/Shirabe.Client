using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

using Shirabe.Client.Localization;
using Shirabe.Client.Services;
using Shirabe.Core.Library;
using Shirabe.Core.Media;
using Shirabe.Core.Playback;

namespace Shirabe.Client.ViewModels;

/// <summary>
/// Drives a single <see cref="IAudioPlayer"/> through a <see cref="PlaybackQueue"/>. Free of Avalonia types:
/// the view calls <see cref="RefreshPosition"/> from its own timer, and player events are marshalled back to
/// the UI thread.
/// </summary>
public partial class PlayerViewModel : ViewModelBase
{
    /// <summary>"Previous" restarts the song instead of going back when it has been playing longer than this.</summary>
    private static readonly TimeSpan RestartThreshold = TimeSpan.FromSeconds(3);

    /// <summary>What stands in for the artist of a dropped file, whose tags are not read.</summary>
    public const string DroppedFileArtist = "Local file";

    /// <summary>The address of a song a room holds in memory: no file, and not in the library.</summary>
    internal const string RoomScheme = "room:";

    /// <summary>Finds the audio behind such an address.</summary>
    internal Func<string, IMediaSource?>? MemorySources { get; set; }

    private IMediaSource SourceOf(TrackSummary track) =>
        MemorySources?.Invoke(track.MediaUri) ?? MediaSources.FromUri(track.MediaUri);

    private readonly IAudioPlayer _player;

    /// <summary>How loud what plays is, or null from a player that cannot say.</summary>
    public IAudioLevels? Levels => _player as IAudioLevels;

    private readonly AppSettings _settings;
    private readonly IReplayGainSource? _replayGain;
    private readonly PlaybackQueue _queue = new();
    private readonly IPreloadingPlayer? _preloader;
    private readonly IVideoPlayer? _video;

    /// <summary>The pictures of what plays, for a view that shows them; null without video.</summary>
    public IVideoPlayer? Video => _video;
    private readonly ConditionalWeakTable<IMediaSource, QueueItem> _preloaded = [];
    private (QueueItem Item, int Seconds, NormalizationMode Normalization)? _planned; // what the player was told follows
    private Guid? _beingWritten;
    private bool _updatingPosition;
    private bool _failed; // the player stopped on its own because of a failure: only loading again gets it going
    private double _lastAudibleVolume = 1;

    /// <param name="settings">The sound settings to follow. Null (tests): the defaults.</param>
    /// <param name="replayGain">Where normalisation gets its values. Null: songs play as they are.</param>
    /// <param name="video">Kept loaded with whatever the audio has. Null: no video.</param>
    public PlayerViewModel(IAudioPlayer player, AppSettings? settings = null, IReplayGainSource? replayGain = null,
        IVideoPlayer? video = null)
    {
        _player = player;
        _video = video;
        _settings = settings ?? new AppSettings();
        _replayGain = replayGain;
        Volume = player.Volume;
        player.KeepPitch = _settings.KeepPitch;
        player.Reverb = _settings.Reverb;
        ApplySpeed();
        ApplyPitch();
        ApplyEqualizer();
        _settings.PropertyChanged += OnSettingsChanged;
        _player.StateChanged += (_, _) => OnUiThread(() => IsPlaying = _player.State == PlaybackState.Playing);
        _player.Ended += (_, _) => OnUiThread(OnEnded);
        _player.Failed += (_, reason) => OnUiThread(() =>
        {
            _failed = true;
            ErrorMessage = Loc.Get("Player_EngineFailed", reason);
        });
        _player.Degraded += (_, reason) => OnUiThread(() => ErrorMessage = Loc.Get("Player_EngineProblem", reason));
        _preloader = player as IPreloadingPlayer;
        if (_preloader is not null) _preloader.Advanced += (_, source) => OnUiThread(() => OnAdvanced(source));
        _queue.Changed += (_, _) =>
        {
            if (_room is null) QueueItems = [.. _queue.Items]; // in a room, its queue is shown
            _ = PreloadNextAsync();
        };
        RefreshOnLanguageChange(nameof(PlayPauseText), nameof(RepeatText));
    }

    [ObservableProperty]
    public partial string Title { get; set; } =
        Loc.Get("Player_NothingPlaying"); // shortcut: stays in the startup language until a song is loaded

    /// <summary>Second line of the now-playing area: the artist, or "Local file" for a dropped file.</summary>
    [ObservableProperty]
    public partial string? Subtitle { get; set; }

    [ObservableProperty] public partial string? Album { get; set; }

    /// <summary>The song that is loaded, playing or not; null until the first one.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanAddToPlaylist))]
    public partial TrackSummary? CurrentTrack { get; set; }

    /// <summary>Playlists hold songs of the library only; a dropped or removed file is not one.</summary>
    public bool CanAddToPlaylist => CurrentTrack is { } track && IsInLibrary(track);

    private readonly HashSet<Guid> _removed = [];

    /// <summary>Songs that were removed from the library leave the queue. The one playing carries on.</summary>
    public void Forget(IReadOnlyCollection<Guid> recordingIds)
    {
        _removed.UnionWith(recordingIds);
        _queue.RemoveAll(item => _removed.Contains(item.Track.RecordingId));
        OnPropertyChanged(nameof(CanAddToPlaylist));
        if (CurrentTrack is { } playing && !IsInLibrary(playing)) ApplySection(playing, null); // its row went with it
    }

    /// <summary>Songs were put into a queue that already had one; starting playback is not this.</summary>
    public event EventHandler? Queued;

    /// <summary>Raised when the user (not the playback clock) moves the position.</summary>
    public event EventHandler? Seeked;

    /// <summary>
    /// Raised after a song was loaded (and started, if it was meant to), with the title, position and length already
    /// those of the new song. Needed because switching songs while one plays does not change <see cref="IsPlaying"/>.
    /// </summary>
    public event EventHandler? TrackLoaded;

    /// <summary>Full path of the cover of the song that is playing, if its file has one.</summary>
    [ObservableProperty]
    public partial string? ArtworkPath { get; set; }

    /// <summary>Why the last attempt to play failed. Shown in the player bar, so it is visible on every page.</summary>
    [ObservableProperty]
    public partial string? ErrorMessage { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(TogglePlayPauseCommand), nameof(NextCommand), nameof(PreviousCommand))]
    public partial bool HasMedia { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PlayPauseText))]
    public partial bool IsPlaying { get; set; }

    /// <summary>What the play/pause command will do now, for menus that have text instead of an icon.</summary>
    public string PlayPauseText => Loc.Get(IsPlaying ? "Player_Pause" : "Player_Play");

    /// <summary>0.0 (silent) to 1.0 (full), bound two-way to the volume slider.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(VolumeText), nameof(IsVolumeMuted), nameof(IsVolumeLow), nameof(IsVolumeMedium),
        nameof(IsVolumeHigh))]
    public partial double Volume { get; set; }

    /// <summary>Shown in the volume slider's tooltip.</summary>
    public string VolumeText => $"{Math.Round(Volume * 100)}%";

    // Icon states: muted, then thirds of the range.
    public bool IsVolumeMuted => Volume <= 0;

    public bool IsVolumeLow => Volume > 0 && Volume < 1.0 / 3;

    public bool IsVolumeMedium => Volume >= 1.0 / 3 && Volume < 2.0 / 3;

    public bool IsVolumeHigh => Volume >= 2.0 / 3;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DurationText), nameof(SeekMaximum))]
    public partial double DurationSeconds { get; set; }

    // An empty slider range would put the thumb at the far end; with nothing loaded it belongs at the start.
    public double SeekMaximum => DurationSeconds > 0 ? DurationSeconds : 1;

    /// <summary>Bound two-way to the seek slider: a change made by the user seeks, see <see cref="RefreshPosition"/>.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PositionText))]
    public partial double PositionSeconds { get; set; }

    [ObservableProperty] public partial bool IsShuffleOn { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsRepeatActive), nameof(IsRepeatOne), nameof(RepeatText))]
    public partial RepeatMode Repeat { get; set; }

    /// <summary>The queue in play order, played songs included. A snapshot, replaced whenever the queue changes.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasQueue))]
    public partial IReadOnlyList<QueueItem> QueueItems { get; set; } = [];

    [ObservableProperty] public partial bool IsQueueOpen { get; set; }

    /// <summary>The lyrics panel. It takes the same place as the queue, so only one of the two is open at a time.</summary>
    [ObservableProperty]
    public partial bool IsLyricsOpen { get; set; }

    /// <summary>The compact player window, see <see cref="Services.CompactWindows"/>. Not kept between starts.</summary>
    [ObservableProperty]
    public partial bool IsMiniPlayerOpen { get; set; }

    [ObservableProperty] public partial bool IsDesktopLyricsOpen { get; set; }

    partial void OnIsQueueOpenChanged(bool value)
    {
        if (value) IsLyricsOpen = false;
    }

    partial void OnIsLyricsOpenChanged(bool value)
    {
        if (value) IsQueueOpen = false;
    }

    public bool HasQueue => QueueItems.Count > 0;

    public bool IsRepeatActive => Repeat != RepeatMode.Off;

    public bool IsRepeatOne => Repeat == RepeatMode.One;

    public string RepeatText => Repeat switch
    {
        RepeatMode.All => Loc.Get("Player_RepeatAll"),
        RepeatMode.One => Loc.Get("Player_RepeatOne"),
        _ => Loc.Get("Player_RepeatOff"),
    };

    public string PositionText => FormatTime(PositionSeconds);

    public string DurationText => FormatTime(DurationSeconds);

    /// <summary>The person pressed an artist's name in the player bar.</summary>
    public event EventHandler<string>? ArtistRequested;

    [RelayCommand]
    private void ShowArtist(string? name)
    {
        if (name is not null) ArtistRequested?.Invoke(this, name);
    }

    /// <summary>Plays a file that was not picked from the library (dropped, or passed on the command line).</summary>
    public Task OpenAsync(string path)
    {
        var track = new TrackSummary(
            Guid.NewGuid(), Path.GetFileNameWithoutExtension(path), DroppedFileArtist, null, null,
            new Uri(Path.GetFullPath(path)).AbsoluteUri);
        return PlayTracksAsync([track], 0);
    }

    public Task PlayAsync(TrackSummary track) => PlayTracksAsync([track], 0);

    /// <summary>
    /// What a page's Play and Shuffle buttons do: plays the songs from the first one in order, or in random order. The
    /// shuffle switch is set to match, so that it says what is happening.
    /// </summary>
    public Task PlayAllAsync(IReadOnlyList<TrackSummary> tracks, bool shuffle)
    {
        if (tracks.Count == 0) return Task.CompletedTask;

        if (_room is not null)
            return _room.AddAsync(shuffle ? Shuffled(tracks) : tracks,
                asNext: false, playNow: true);

        if (IsShuffleOn != shuffle) ToggleShuffleCommand.Execute(null);
        return PlayTracksAsync(tracks, shuffle ? Random.Shared.Next(tracks.Count) : 0);
    }

    private static TrackSummary[] Shuffled(IReadOnlyList<TrackSummary> tracks)
    {
        var shuffled = tracks.ToArray();
        Random.Shared.Shuffle(shuffled);
        return shuffled;
    }

    /// <summary>Replaces the queue with <paramref name="tracks"/> and plays the one at <paramref name="startIndex"/>.</summary>
    public async Task PlayTracksAsync(IReadOnlyList<TrackSummary> tracks, int startIndex)
    {
        if (_room is not null) // the song pressed, not the list it was pressed in
        {
            await _room.AddAsync([tracks[startIndex]], asNext: false, playNow: true);
            return;
        }

        _queue.SetQueue(tracks, startIndex);
        await PlayCurrentAsync(
            skipFailures: false); // the user picked this song: if it fails, say so instead of moving on
    }

    /// <summary>Puts a song at the end of the queue; starts it if nothing is playing.</summary>
    public async Task EnqueueAsync(TrackSummary track)
    {
        if (_room is not null)
        {
            await _room.AddAsync([track], asNext: false, playNow: false);
            return;
        }

        if (_queue.Current is null)
        {
            await PlayTracksAsync([track], 0);
            return;
        }

        _queue.Enqueue(track);
        Queued?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Puts a song right after the current one; starts it if nothing is playing.</summary>
    public async Task PlayNextAsync(TrackSummary track)
    {
        if (_room is not null)
        {
            await _room.AddAsync([track], asNext: true, playNow: false);
            return;
        }

        if (_queue.Current is null)
        {
            await PlayTracksAsync([track], 0);
            return;
        }

        _queue.PlayNext(track);
        Queued?.Invoke(this, EventArgs.Empty);
    }

    /// <summary><see cref="EnqueueAsync(TrackSummary)"/> for several songs, kept in their order.</summary>
    public async Task EnqueueAsync(IReadOnlyList<TrackSummary> tracks)
    {
        if (tracks.Count == 0) return;
        if (_room is not null)
        {
            await _room.AddAsync(tracks, asNext: false, playNow: false);
            return;
        }

        if (_queue.Current is null)
        {
            await PlayTracksAsync(tracks, 0);
            return;
        }

        foreach (var track in tracks)
            _queue.Enqueue(track);
        Queued?.Invoke(this, EventArgs.Empty);
    }

    /// <summary><see cref="PlayNextAsync(TrackSummary)"/> for several songs, kept in their order.</summary>
    public async Task PlayNextAsync(IReadOnlyList<TrackSummary> tracks)
    {
        if (tracks.Count == 0) return;
        if (_room is not null)
        {
            await _room.AddAsync(tracks, asNext: true, playNow: false);
            return;
        }

        if (_queue.Current is null)
        {
            await PlayTracksAsync(tracks, 0);
            return;
        }

        foreach (var track in tracks.Reverse())
            _queue.PlayNext(track); // each goes in front of the one before
        Queued?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>What <see cref="RestoreAsync"/> needs to bring the player back after a restart.</summary>
    public PlayerSession Capture() =>
        // In a room, what comes back after a restart is what was playing before it.
        _room is not null && _beforeRoom is not null ? _beforeRoom with { Volume = Volume } : new(Volume, _lastAudibleVolume, IsShuffleOn, Repeat,
            // A removed song does not come back with the next start.
            CurrentTrack is { } track && _removed.Contains(track.RecordingId) ? null : CurrentTrack, PositionSeconds);

    /// <summary>
    /// Brings back volume, shuffle, repeat and the last song, loaded but paused at the position it was left at.
    /// A song that can no longer be loaded (file moved) is skipped without a message: the user did not ask for it.
    /// </summary>
    public async Task RestoreAsync(PlayerSession session)
    {
        Volume = Math.Clamp(session.Volume, 0, 1);
        _lastAudibleVolume = session.LastAudibleVolume is > 0 and <= 1 ? session.LastAudibleVolume : 1;
        _queue.Shuffle = IsShuffleOn = session.Shuffle;
        _queue.Repeat = Repeat = session.Repeat;

        if (session.Track is not { } track) return;

        // Load before queueing, so a song that is gone leaves the queue empty instead of stuck on it.
        if (!await TryLoadAsync(track, play: false))
        {
            ErrorMessage = null;
            return;
        }

        _queue.SetQueue([track], 0);
        var position = Math.Clamp(session.PositionSeconds, 0, DurationSeconds);
        _player.Seek(TimeSpan.FromSeconds(position));
        SetPosition(position);
    }

    /// <summary>
    /// Runs <paramref name="action"/> with the song's file closed, if that song is the one loaded: while it is open for
    /// playing, nothing else can write to it (Windows refuses). Afterwards the song is loaded again at the same position,
    /// and plays on if it was playing.
    /// </summary>
    // shortcut: a song that is still fading out stays open, so writing to it in those seconds fails with an error
    public async Task<T> WithFileReleasedAsync<T>(Guid recordingId, Func<Task<T>> action)
    {
        _beingWritten = recordingId;
        try
        {
            await PreloadNextAsync(); // lets go of the file if it is the one lined up
            return await WithSongReleasedAsync(recordingId, action);
        }
        finally
        {
            _beingWritten = null;
            await PreloadNextAsync();
        }
    }

    private async Task<T> WithSongReleasedAsync<T>(Guid recordingId, Func<Task<T>> action)
    {
        if (CurrentTrack is not { } track || track.RecordingId != recordingId || !HasMedia) return await action();

        var position = _player.Position;
        var wasPlaying = _player.State == PlaybackState.Playing;
        _player.Release();
        if (_video is not null) await _video.LoadAsync(null); // its file handle, too
        try
        {
            return await action();
        }
        finally
        {
            try
            {
                var source = SourceOf(track);
                await _player.LoadAsync(source);
                _planned = null; // releasing dropped it
                _player.Seek(position);
                LoadVideo(source, track);
                SetPosition(position.TotalSeconds);
                if (wasPlaying) _player.Play();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                ErrorMessage = Loc.Get("Player_CannotPlayAgain", track.Title, ex.Message);
            }
        }
    }

    /// <summary>The engine's own clock, read right now. <see cref="PositionSeconds"/> is only refreshed every 100 ms, which is too coarse for lyrics.</summary>
    public TimeSpan EnginePosition => _player.Position;

    /// <summary>What the engine is doing; <see cref="IsPlaying"/> cannot tell paused from stopped.</summary>
    public PlaybackState State => _player.State;

    /// <summary>Unlike <see cref="TogglePlayPauseCommand"/>, for callers that say which of the two they want.</summary>
    public void Play()
    {
        if (_room is not null) PlayInRoom();
        else if (HasMedia) _player.Play();
    }

    public void Pause()
    {
        if (_room is not null) PauseInRoom();
        else if (HasMedia) _player.Pause();
    }

    /// <summary>Stops and goes back to the start of the song.</summary>
    public void Stop()
    {
        if (_room is not null)
        {
            PauseInRoom();
            return;
        }

        if (!HasMedia) return;
        _player.Stop();
        RefreshPosition();
    }

    /// <summary>Moves to <paramref name="position"/> and says so with <see cref="Seeked"/>.</summary>
    public void SeekTo(TimeSpan position)
    {
        if (_room is not null)
        {
            if (_room.CanControl) _room.Seek(position);
            return;
        }

        if (!HasMedia) return;
        _player.Seek(position);
        RefreshPosition();
        Seeked?.Invoke(this, EventArgs.Empty);
    }

    public void SetRepeat(RepeatMode mode)
    {
        if (_room is not null) return;
        Repeat = _queue.Repeat = mode;
        _ = PreloadNextAsync();
    }

    /// <summary>Copies the player's position to <see cref="PositionSeconds"/> without seeking.</summary>
    public void RefreshPosition() => SetPosition(_player.Position.TotalSeconds);

    /// <summary>Moves the position by <paramref name="seconds"/> (negative goes back), staying inside the song.</summary>
    public void SeekBy(double seconds)
    {
        if (!HasMedia || DurationSeconds <= 0) return;
        PositionSeconds = Math.Clamp(_player.Position.TotalSeconds + seconds, 0, DurationSeconds);
    }

    public void ChangeVolume(double delta) => Volume = Math.Clamp(Volume + delta, 0, 1);

    /// <summary>One notch of the mouse wheel over the volume. Rounding first keeps it on whole percents after a drag.</summary>
    public void ScrollVolume(int direction)
    {
        var percent = Math.Round(Volume * 100) + Math.Sign(direction) * _settings.VolumeScrollStep;
        Volume = Math.Clamp(percent, 0, 100) / 100;
    }

    private void OnSettingsChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(AppSettings.PlaybackSpeed) or nameof(AppSettings.PlaybackSpeedControl):
                ApplySpeed();
                ApplyPitch();
                foreach (var property in (string[])
                         [
                             nameof(SpeedText), nameof(IsSpeedChanged), nameof(IsSlowed), nameof(IsNormalSpeed),
                             nameof(IsSpedUp), nameof(IsSpeedOrPitchChanged)
                         ])
                    OnPropertyChanged(property);
                break;
            case nameof(AppSettings.PitchSemitones):
                ApplyPitch();
                foreach (var property in (string[])
                         [nameof(PitchText), nameof(IsPitchChanged), nameof(IsSpeedOrPitchChanged)])
                    OnPropertyChanged(property);
                break;
            case nameof(AppSettings.KeepPitch): _player.KeepPitch = _settings.KeepPitch; break;
            case nameof(AppSettings.Reverb): _player.Reverb = _settings.Reverb; break;
            case nameof(AppSettings.EqualizerEnabled) or nameof(AppSettings.ParametricBands)
                or nameof(AppSettings.EqualizerPreamp):
                ApplyEqualizer();
                break;
            case nameof(AppSettings.ExponentialVolume): ApplyVolume(); break;
            case nameof(AppSettings.Normalization):
                ReapplyGain();
                _ = PreloadNextAsync();
                break;
            case nameof(AppSettings.CrossfadeSeconds) or nameof(AppSettings.Gapless): _ = PreloadNextAsync(); break;
        }
    }

    private const double SlowedSpeed = 0.8;
    private const double SpedUpSpeed = 1.25;

    /// <summary>The sound settings, for the speed menu to edit.</summary>
    public AppSettings Settings => _settings;

    public bool SupportsCrossfade => _preloader is not null;

    /// <summary>The speed songs actually play at: normal unless the speed control is switched on.</summary>
    public double EffectiveSpeed => _roomSpeed ?? (_settings.PlaybackSpeedControl ? _settings.PlaybackSpeed : 1);

    public string SpeedText => string.Create(CultureInfo.InvariantCulture, $"{_settings.PlaybackSpeed:0.##}×");

    /// <summary>Not 1×: the player bar then shows the number instead of the icon.</summary>
    public bool IsSpeedChanged => _settings.PlaybackSpeed != 1;

    /// <summary>The pitch songs actually play at: unmoved unless the speed control is switched on.</summary>
    public double EffectivePitch => _settings.PlaybackSpeedControl ? _settings.PitchSemitones : 0;

    /// <summary>The shift with its sign, e.g. "+3", "-2" or "0".</summary>
    public string PitchText => string.Create(CultureInfo.InvariantCulture, $"{_settings.PitchSemitones:+0;-0;0}");

    public bool IsPitchChanged => _settings.PitchSemitones != 0;

    /// <summary>The speed button in the player bar is marked while either is away from normal.</summary>
    public bool IsSpeedOrPitchChanged => IsSpeedChanged || IsPitchChanged;

    public bool IsSlowed => _settings.PlaybackSpeed == SlowedSpeed;

    public bool IsNormalSpeed => _settings.PlaybackSpeed == 1;

    public bool IsSpedUp => _settings.PlaybackSpeed == SpedUpSpeed;

    [RelayCommand]
    private void UseSlowedSpeed() => _settings.PlaybackSpeed = SlowedSpeed;

    [RelayCommand]
    private void UseNormalSpeed() => _settings.PlaybackSpeed = 1;

    [RelayCommand]
    private void ResetPitch() => _settings.PitchSemitones = 0;

    [RelayCommand]
    private void UseSpedUpSpeed() => _settings.PlaybackSpeed = SpedUpSpeed;

    /// <summary>The shell opens Settings &gt; Audio.</summary>
    public event EventHandler? AudioSettingsRequested;

    [RelayCommand]
    private void OpenAudioSettings() => AudioSettingsRequested?.Invoke(this, EventArgs.Empty);

    private void ApplySpeed() => _player.Speed = EffectiveSpeed;

    private void ApplyPitch() => _player.PitchShift = EffectivePitch;

    private void ApplyEqualizer()
    {
        var on = _settings.EqualizerEnabled;
        _player.Equalizer = on ? _settings.ParametricBands : [];
        _player.EqualizerPreamp = on ? _settings.EqualizerPreamp : 0;
    }

    private void ApplyVolume() =>
        _player.Volume = (float)(_settings.ExponentialVolume ? Math.Pow(Volume, 3) : Volume);

    private async Task<float> GainOfAsync(TrackSummary track)
    {
        if (_settings.Normalization == NormalizationMode.Off || _replayGain is null ||
            track.MediaUri.StartsWith(RoomScheme, StringComparison.Ordinal)) return 1;

        var values = await _replayGain.ReadAsync(track.MediaUri);
        return values?.Factor(_settings.Normalization) ?? 1;
    }

    // Event handler: runs on the UI thread, and an unexpected exception should be loud, hence async void.
    private async void ReapplyGain()
    {
        if (CurrentTrack is not { } track) return;

        var gain = await GainOfAsync(track);
        if (CurrentTrack == track) _player.Gain = gain;
    }

    [RelayCommand(CanExecute = nameof(CanToggle))]
    private void TogglePlayPause()
    {
        if (_room is not null)
        {
            if (_player.State == PlaybackState.Playing) PauseInRoom();
            else PlayInRoom();
            return;
        }

        if (_failed)
        {
            // A failed engine refuses Play, so load the song again (from its start); a failure shows its own message.
            _ = PlayCurrentAsync(skipFailures: false);
            return;
        }

        if (_player.State == PlaybackState.Playing) _player.Pause();
        else _player.Play();
    }

    [RelayCommand(CanExecute = nameof(CanSkip))]
    private async Task NextAsync()
    {
        if (_room is not null)
        {
            _room.Next();
            return;
        }

        if (_queue.MoveNext(autoAdvance: false) is not null)
            await PlayCurrentAsync(skipFailures: true);
    }

    [RelayCommand(CanExecute = nameof(CanSkip))]
    private async Task PreviousAsync()
    {
        if (_room is not null)
        {
            _room.Previous();
            return;
        }

        var before = _queue.Current;
        var previous = _player.Position - SectionOrigin > RestartThreshold ? before : _queue.MovePrevious();

        if (previous is null) return;
        if (previous == before) // far into the song, or nothing before it: start it over
        {
            SeekTo(SectionOrigin);
            return;
        }

        await PlayCurrentAsync(skipFailures: true);
    }

    [RelayCommand(CanExecute = nameof(CanChangeQueueModes))]
    private void ToggleShuffle()
    {
        _queue.Shuffle = !_queue.Shuffle;
        IsShuffleOn = _queue.Shuffle;
    }

    /// <summary>Off, then repeat all, then repeat one.</summary>
    [RelayCommand(CanExecute = nameof(CanChangeQueueModes))]
    private void CycleRepeat() => SetRepeat(_queue.Repeat switch
    {
        RepeatMode.Off => RepeatMode.All,
        RepeatMode.All => RepeatMode.One,
        _ => RepeatMode.Off,
    });

    [RelayCommand]
    private void ToggleMiniPlayer() => IsMiniPlayerOpen = !IsMiniPlayerOpen;

    [RelayCommand]
    private void ToggleDesktopLyrics() => IsDesktopLyricsOpen = !IsDesktopLyricsOpen;

    [RelayCommand]
    private void ToggleQueue() => IsQueueOpen = !IsQueueOpen;

    [RelayCommand]
    private void ToggleLyrics() => IsLyricsOpen = !IsLyricsOpen;

    [RelayCommand]
    private async Task PlayQueueItemAsync(QueueItem? item)
    {
        if (_room is not null)
        {
            if (item is not null && _room.CanControl) _room.Jump(item);
        }
        else if (item is not null && _queue.JumpTo(item))
            await PlayCurrentAsync(skipFailures: false);
    }

    [RelayCommand]
    private void RemoveQueueItem(QueueItem? item)
    {
        if (item is null) return;
        if (_room is not null) _room.Remove(item); // the host says whether this member may
        else _queue.Remove(item);
    }

    /// <summary>Like <see cref="RemoveQueueItemCommand"/>, for callers that need to know whether it worked.</summary>
    public bool RemoveFromQueue(QueueItem item) => _room is null && _queue.Remove(item);

    /// <summary>Moves a queue entry to <paramref name="newIndex"/> (see <see cref="PlaybackQueue.MoveItem"/>); the song that plays keeps playing.</summary>
    public bool MoveInQueue(QueueItem item, int newIndex)
    {
        if (_room is null) return _queue.MoveItem(item, newIndex);
        if (!_room.CanControl) return false;

        _room.Move(item, newIndex);
        return true;
    }

    [RelayCommand(CanExecute = nameof(CanChangeQueueModes))]
    private void ClearQueue() => _queue.ClearUpcoming();

    // Event handler of the player: runs on the UI thread, and an unexpected exception should be loud, hence async void.
    private async void OnEnded()
    {
        if (_room is not null) return; // the host says what comes next

        try
        {
            // A section that runs to the song's end loops here, not by loading the song again from the start.
            if (_queue.Repeat == RepeatMode.One && Section is { Enabled: true } section)
            {
                LoopSection(section);
                return;
            }

            if (_queue.MoveNext(autoAdvance: true) is not null && await PlayCurrentAsync(skipFailures: true)) return;

            _player.Stop(); // end of the queue, or nothing left that can be played; rewinds for the next Play
            if (Section is { Enabled: true } stopped) _player.Seek(stopped.Start); // so that Play begins the section
            RefreshPosition();
        }
        finally
        {
            _sectionEnding = false;
        }
    }

    /// <summary>
    /// With gapless or crossfade on, tells the player what comes after the current song. Called after anything that can change that;
    /// does nothing when it has not changed.
    /// </summary>
    private async Task PreloadNextAsync()
    {
        if (_preloader is null || _room is not null) return;

        var joined = _settings.Gapless || _settings.CrossfadeSeconds > 0;
        var next = joined && _queue.Current?.Track == CurrentTrack ? _queue.PeekNext() : null;
        if (next is not null && next.Track.RecordingId == _beingWritten) next = null;
        (QueueItem Item, int Seconds, NormalizationMode Normalization)? plan =
            next is null ? null : (next, _settings.CrossfadeSeconds, _settings.Normalization);
        if (plan == _planned) return;
        _planned = plan;

        try
        {
            if (next is null)
            {
                await _preloader.SetNextAsync(null);
                return;
            }

            // A song that starts inside itself cannot be joined on: it would be heard from its beginning first.
            if (await SectionOfAsync(next.Track) is { Enabled: true } later && later.Start > TimeSpan.Zero)
            {
                await _preloader.SetNextAsync(null);
                return;
            }

            var gain = await GainOfAsync(next.Track);
            if (_planned != plan || CurrentTrack is not { } current) return; // overtaken

            var source = SourceOf(next.Track);
            _preloaded.Add(source, next);
            var seconds = FollowsOnAlbum(current, next.Track) ? 0 : _settings.CrossfadeSeconds;
            await _preloader.SetNextAsync(source, TimeSpan.FromSeconds(seconds), gain);
        }
        catch (OperationCanceledException)
        {
            // A later call or a load took its place.
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException
                                       or UriFormatException or NotSupportedException)
        {
            // Nothing is said now: the song gets its turn when this one ends, and that says what is wrong with it.
            await _preloader.SetNextAsync(null);
        }
    }

    // Songs that run on into each other on the album are joined as recorded, not faded.
    private static bool FollowsOnAlbum(TrackSummary current, TrackSummary next)
    {
        if (current.Album is null || current.Album != next.Album || current.TrackNumber is not { } number) return false;

        var (disc, nextDisc) = (current.DiscNumber ?? 1, next.DiscNumber ?? 1);
        return nextDisc == disc
            ? next.TrackNumber == number + 1
            : nextDisc == disc + 1 && next.TrackNumber == 1;
    }

    // The player has moved on by itself to what it was told follows.
    private void OnAdvanced(IMediaSource source)
    {
        if (!_preloaded.TryGetValue(source, out var item)) return; // from before a load
        _preloaded.Remove(source);
        _planned = null;
        if (_room is not null)
        {
            Show(item.Track);
            LoadVideo(source, item.Track);
            TrackLoaded?.Invoke(this, EventArgs.Empty);
            RoomAdvanced?.Invoke();
            return;
        }

        if (!_queue.JumpTo(item))
        {
            OnEnded(); // taken out of the queue too late to stop it: go to what follows now
            return;
        }

        Show(item.Track);
        _ = LoadSectionAsync(item.Track);
        LoadVideo(source, item.Track);
        TrackLoaded?.Invoke(this, EventArgs.Empty);
        _ = PreloadNextAsync();
    }

    private void Show(TrackSummary track)
    {
        ErrorMessage = null;
        _failed = false;
        Title = track.Title;
        Subtitle = track.Artist ?? Loc.Get("Common_UnknownArtist");
        Album = track.Album;
        ArtworkPath = track.ArtworkPath;
        CurrentTrack = track;
        HasMedia = true;
        SetPosition(0); // before the duration changes, so the slider cannot coerce an old position into a seek
        DurationSeconds = _player.Duration?.TotalSeconds ?? 0;
    }

    /// <param name="skipFailures">Move on to the next song when this one cannot be loaded, at most once around the queue.</param>
    private async Task<bool> PlayCurrentAsync(bool skipFailures)
    {
        for (var attempt = 0; attempt < _queue.Items.Count; attempt++)
        {
            if (_queue.Current is not { } item) return false;
            if (await TryLoadAsync(item.Track, play: true)) return true;
            if (!skipFailures || _queue.MoveNext(autoAdvance: false) is null) return false;
        }

        return false;
    }

    private async Task<bool> TryLoadAsync(TrackSummary track, bool play, IMediaSource? from = null)
    {
        // Take back what was to follow the old song, so that it cannot start while this one loads.
        _preloaded.Clear();
        _planned = null;
        if (_preloader is not null) await _preloader.SetNextAsync(null);
        if (_video is not null) await _video.LoadAsync(null); // the old picture must not follow the new song

        float gain;
        IMediaSource source;
        var section = _room is null ? await SectionOfAsync(track) : null; // in a room, the host's count
        try
        {
            // A song sent into a room has no file to read a level from.
            gain = from is null ? await GainOfAsync(track) : 1;
            // Before loading: a player that changes the gain after it has started decoding ramps to it from the
            // previous song's, so the start of the song would be at the wrong level for a moment.
            _player.Gain = gain;
            source = from ?? SourceOf(track);
            await _player.LoadAsync(source);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            ErrorMessage = Loc.Get("Player_FileGone", track.Title);
            return false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException
                                       or UriFormatException or NotSupportedException)
        {
            ErrorMessage = Loc.Get("Player_CannotPlay", track.Title, ex.Message);
            return false;
        }

        Show(track);
        ApplySection(track, section);
        if (section is { Enabled: true }) // before Play: the song must not be heard from its beginning first
        {
            _player.Seek(section.Start);
            RefreshPosition();
        }

        if (from is null) LoadVideo(source, track);
        if (play) _player.Play();
        TrackLoaded?.Invoke(this, EventArgs.Empty);
        _ = PreloadNextAsync();
        return true;
    }

    // Not waited for: the song starts without it, and the video player says itself what goes wrong.
    private void LoadVideo(IMediaSource source, TrackSummary track) => _ = _video?.LoadAsync(source, track.Videos);

    partial void OnVolumeChanged(double value)
    {
        ApplyVolume();
        if (value > 0) _lastAudibleVolume = value;
    }

    /// <summary>Mutes by moving the volume to 0; the next call restores the last non-zero volume.</summary>
    [RelayCommand]
    private void ToggleMute() => Volume = Volume > 0 ? 0 : _lastAudibleVolume;

    partial void OnPositionSecondsChanged(double value)
    {
        if (_updatingPosition) return;
        if (_room is not null)
        {
            // The slider goes back; the host's answer moves it, if this member may.
            if (_room.CanControl) _room.Seek(TimeSpan.FromSeconds(value));
            RefreshPosition();
            return;
        }

        _player.Seek(TimeSpan.FromSeconds(value));
        Seeked?.Invoke(this, EventArgs.Empty);
    }

    private void SetPosition(double seconds)
    {
        _updatingPosition = true;
        try
        {
            PositionSeconds = seconds;
        }
        finally
        {
            _updatingPosition = false;
        }
    }

    private static string FormatTime(double seconds)
    {
        var time = TimeSpan.FromSeconds(Math.Max(0, seconds));
        return time.TotalHours >= 1 ? time.ToString(@"h\:mm\:ss") : time.ToString(@"m\:ss");
    }
}