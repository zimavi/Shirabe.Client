using Shirabe.Client.ViewModels;
using Shirabe.Core.Library;
using Shirabe.Core.Playback;

namespace Shirabe.Client.Services;

/// <summary>
/// Connects the player to the system's media controls (media keys, headphone buttons, "Now Playing"). Linux has
/// <see cref="Mpris"/> instead. Everything here runs on the UI thread.
/// </summary>
public sealed class MediaSession
{
    private readonly PlayerViewModel _player;
    private readonly IMediaCentre _centre;
    private readonly Action<Action> _later;
    private bool _pending;

    /// <param name="later">
    /// Runs an action on the UI thread, after what it is doing now: the player changes its properties one by one, and
    /// only the finished state may be shown.
    /// </param>
    public MediaSession(PlayerViewModel player, AppSettings settings, IMediaCentre centre, Action<Action> later)
    {
        _player = player;
        _centre = centre;
        _later = later;

        player.PropertyChanged += (_, e) =>
        {
            // Not the position, which changes all the time: the system counts it itself, and is told when it jumps.
            if (e.PropertyName is nameof(PlayerViewModel.IsPlaying) or nameof(PlayerViewModel.HasMedia)
                or nameof(PlayerViewModel.CurrentTrack) or nameof(PlayerViewModel.ArtworkPath)
                or nameof(PlayerViewModel.DurationSeconds))
                Changed();
        };
        player.Seeked += (_, _) => Changed();
        player.TrackLoaded += (_, _) => Changed();
        settings.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(AppSettings.PlaybackSpeed) or nameof(AppSettings.PlaybackSpeedControl))
                Changed();
        };
        centre.Listen((command, seconds) => later(() => Run(command, seconds)));
        Changed();
    }

    /// <summary>The names to show for a song: its credits, else the tag; none for a file that was only dropped.</summary>
    public static string[] ArtistNames(TrackSummary track) =>
        track.Artists.Count > 0
            ? [.. track.Artists.Select(artist => artist.Name)]
            : track.Artist is { } name && name != PlayerViewModel.DroppedFileArtist
                ? [name]
                : [];

    private void Run(MediaCommand command, double seconds)
    {
        switch (command)
        {
            case MediaCommand.Play:
                _player.Play();
                break;
            case MediaCommand.Pause:
                _player.Pause();
                break;
            case MediaCommand.Toggle:
                if (_player.TogglePlayPauseCommand.CanExecute(null)) _player.TogglePlayPauseCommand.Execute(null);
                break;
            case MediaCommand.Next:
                if (_player.NextCommand.CanExecute(null)) _ = _player.NextCommand.ExecuteAsync(null);
                break;
            case MediaCommand.Previous:
                if (_player.PreviousCommand.CanExecute(null)) _ = _player.PreviousCommand.ExecuteAsync(null);
                break;
            case MediaCommand.Seek when double.IsFinite(seconds) && _player.DurationSeconds > 0:
                _player.SeekTo(TimeSpan.FromSeconds(Math.Clamp(seconds, 0, _player.DurationSeconds)));
                break;
        }
    }

    private void Changed()
    {
        if (_pending) return;
        _pending = true;
        _later(Show);
    }

    private void Show()
    {
        _pending = false;
        if (!_player.HasMedia || _player.CurrentTrack is not { } track)
        {
            _centre.Show(null);
            return;
        }

        _centre.Show(new NowPlaying(track.Title, ArtistNames(track), track.Album, _player.DurationSeconds,
            _player.EnginePosition.TotalSeconds, _player.EffectiveSpeed, _player.State == PlaybackState.Playing,
            _player.ArtworkPath));
    }
}