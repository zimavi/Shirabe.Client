using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

using Shirabe.Client.ViewModels;
using Shirabe.Core.Library;
using Shirabe.Core.Playback;

namespace Shirabe.Client.Services;

/// <summary>
/// Writes what was listened to into the local history, while <see cref="AppSettings.KeepPlayHistory"/> is on: a play is
/// added once it counts (see <see cref="ScrobbleTracker"/>), and its times are brought up to date every half minute of
/// listening, on pause and when another song comes. Call <see cref="TickAsync"/> about once a second, on the UI thread.
/// </summary>
// shortcut: quitting loses the listening time since the last write (30 s at most); write on exit if that matters
public sealed class PlayRecorder
{
    private static readonly TimeSpan WriteEvery = TimeSpan.FromSeconds(30);

    private readonly PlayerViewModel _player;
    private readonly AppSettings _settings;
    private readonly IPlayHistory _history;
    private readonly TimeProvider _time;
    private Task _writing = Task.CompletedTask;

    private TrackSummary? _track;
    private TimeSpan? _duration;
    private ScrobbleTracker? _tracker;

    // Of the play going on. The id is set once it has been added.
    private Guid? _playId;
    private TimeSpan _heard;
    private TimeSpan _listened;
    private TimeSpan _written;

    public PlayRecorder(PlayerViewModel player, AppSettings settings, IPlayHistory history, TimeProvider? time = null)
    {
        _player = player;
        _settings = settings;
        _history = history;
        _time = time ?? TimeProvider.System;
        player.TrackLoaded += OnTrackLoaded;
        player.Seeked += (_, _) => _tracker?.Seek(player.EnginePosition);
    }

    private void OnTrackLoaded(object? sender, EventArgs e)
    {
        _ = SaveTimesAsync(); // of the song before
        NewPlay();
        _track = _player.CurrentTrack;
        _duration = _player.DurationSeconds > 0 ? TimeSpan.FromSeconds(_player.DurationSeconds) : null;
        _tracker = new ScrobbleTracker(_duration);
    }

    private void NewPlay()
    {
        _playId = null;
        _heard = _listened = _written = TimeSpan.Zero;
    }

    /// <summary>The returned task ends when everything due so far has been written.</summary>
    public Task TickAsync()
    {
        if (_tracker is null || _track is null) return _writing;
        // A stopped or released player reads as being at the start, so the position is only fed while it plays.
        if (!_player.IsPlaying) return SaveTimesAsync();

        var step = _tracker.Advance(_player.EnginePosition, _time.GetUtcNow());
        if (step == ScrobbleStep.Started)
        {
            _ = SaveTimesAsync(); // a song started over is a new play
            NewPlay();
        }

        if (_tracker.Heard > _heard)
        {
            _listened += (_tracker.Heard - _heard) / _player.EffectiveSpeed;
            _heard = _tracker.Heard;
        }

        if (step == ScrobbleStep.Earned && _settings.KeepPlayHistory)
        {
            var startedAt = TimeZoneInfo.ConvertTime(_tracker.StartedAt!.Value, _time.LocalTimeZone);
            // A song sent into a room is heard like any other, and has no row in the library to point at.
            Guid? recording = _track.MediaUri.StartsWith(PlayerViewModel.RoomScheme, StringComparison.Ordinal)
                ? null
                : _track.RecordingId;
            var play = new Play(Guid.CreateVersion7(), recording, startedAt, _listened, _heard,
                _track.Title, _track.Artist, _track.Album, _duration);
            _playId = play.Id;
            _written = _listened;
            return Write(() => _history.AddAsync(play));
        }

        return _listened - _written >= WriteEvery ? SaveTimesAsync() : _writing;
    }

    private Task SaveTimesAsync()
    {
        if (_playId is not { } id || _listened == _written || !_settings.KeepPlayHistory) return _writing;

        var (listened, heard) = (_listened, _heard);
        _written = listened;
        return Write(() => _history.UpdateAsync(id, listened, heard));
    }

    // One after another (an update must not overtake its add), and off the UI thread: SQLite waits for a busy database.
    private Task Write(Func<Task> write) => _writing = WriteAfterAsync(_writing, write);

    private static async Task WriteAfterAsync(Task previous, Func<Task> write)
    {
        await previous;
        try
        {
            await Task.Run(write);
        }
        catch (Exception ex) when (ex is SqliteException or DbUpdateException or IOException)
        {
            // Playing goes on; a lost history row is not worth a message.
        }
    }
}