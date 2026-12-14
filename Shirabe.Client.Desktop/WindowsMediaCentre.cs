#if WINDOWS
using System;
using System.Diagnostics;
using System.IO;
using System.Threading;

using Shirabe.Client.Services;

using Windows.Media;
using Windows.Storage.Streams;

namespace Shirabe.Client.Desktop;

/// <summary>
/// The media controls of Windows (<c>SystemMediaTransportControls</c>): the media keys, headset buttons and the panel
/// that shows the song. They belong to a window.
/// </summary>
internal sealed class WindowsMediaCentre : IMediaCentre
{
    // Windows does not count the position on by itself; Microsoft asks for it about this often.
    private static readonly TimeSpan TimelineEvery = TimeSpan.FromSeconds(5);

    private readonly SystemMediaTransportControls _controls;
    private readonly Timer _timer;
    private readonly Lock _gate = new();
    private NowPlaying? _song;
    private long _shownAt;
    private string? _coverPath;
    private RandomAccessStreamReference? _cover;

    public WindowsMediaCentre(IntPtr window)
    {
        _controls = SystemMediaTransportControlsInterop.GetForWindow(window);
        _controls.IsEnabled = false;
        _controls.IsPlayEnabled = true;
        _controls.IsPauseEnabled = true;
        _controls.IsNextEnabled = true;
        _controls.IsPreviousEnabled = true;
        _timer = new Timer(_ => UpdateTimeline());
    }

    public void Listen(Action<MediaCommand, double> handler)
    {
        _controls.ButtonPressed += (_, e) =>
        {
            MediaCommand? command = e.Button switch
            {
                SystemMediaTransportControlsButton.Play => MediaCommand.Play,
                SystemMediaTransportControlsButton.Pause => MediaCommand.Pause,
                SystemMediaTransportControlsButton.Next => MediaCommand.Next,
                SystemMediaTransportControlsButton.Previous => MediaCommand.Previous,
                _ => null,
            };
            if (command is { } pressed) handler(pressed, 0);
        };
        _controls.PlaybackPositionChangeRequested += (_, e) =>
            handler(MediaCommand.Seek, e.RequestedPlaybackPosition.TotalSeconds);
    }

    public void Show(NowPlaying? song)
    {
        try
        {
            lock (_gate)
            {
                _song = song;
                _shownAt = Stopwatch.GetTimestamp();
            }

            var display = _controls.DisplayUpdater;
            display.ClearAll();
            if (song is null)
            {
                display.Update();
                _controls.PlaybackStatus = MediaPlaybackStatus.Closed;
                _controls.IsEnabled = false;
                _timer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
                return;
            }

            _controls.IsEnabled = true;
            display.Type = MediaPlaybackType.Music;
            display.MusicProperties.Title = song.Title;
            display.MusicProperties.Artist = string.Join(", ", song.Artists);
            display.MusicProperties.AlbumTitle = song.Album ?? "";
            if (Cover(song.ArtworkPath) is { } cover) display.Thumbnail = cover;
            display.Update();

            _controls.PlaybackStatus = song.IsPlaying ? MediaPlaybackStatus.Playing : MediaPlaybackStatus.Paused;
            _controls.PlaybackRate = song.Speed;
            UpdateTimeline();
            var every = song.IsPlaying ? TimelineEvery : Timeout.InfiniteTimeSpan;
            _timer.Change(every, every);
        }
        catch (Exception ex) // an extra: whatever Windows objects to, the player has to keep working
        {
            Trace.WriteLine($"The Windows media controls could not be updated: {ex.Message}");
        }
    }

    // Also on the timer's thread; the controls take calls from any.
    private void UpdateTimeline()
    {
        try
        {
            lock (_gate)
            {
                if (_song is not { Duration: > 0 } song) return;

                var played = song.IsPlaying ? Stopwatch.GetElapsedTime(_shownAt).TotalSeconds * song.Speed : 0;
                var end = TimeSpan.FromSeconds(song.Duration);
                _controls.UpdateTimelineProperties(new SystemMediaTransportControlsTimelineProperties
                {
                    StartTime = TimeSpan.Zero,
                    MinSeekTime = TimeSpan.Zero,
                    Position = TimeSpan.FromSeconds(Math.Min(song.Position + played, song.Duration)),
                    MaxSeekTime = end,
                    EndTime = end,
                });
            }
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"The Windows media controls could not be updated: {ex.Message}");
        }
    }

    // Read into memory once per picture, so that no file is held open.
    private RandomAccessStreamReference? Cover(string? path)
    {
        if (path == _coverPath) return _cover;

        _cover = null;
        _coverPath = path;
        if (path is null || !File.Exists(path)) return null; // the rest of the song is still worth showing

        // Windows' own stream: a wrapped MemoryStream cannot be cloned, which reading the picture needs.
        var picture = new InMemoryRandomAccessStream();
        var writer = picture.AsStreamForWrite();
        writer.Write(File.ReadAllBytes(path));
        writer.Flush();
        picture.Seek(0);
        return _cover = RandomAccessStreamReference.CreateFromStream(picture);
    }
}
#endif