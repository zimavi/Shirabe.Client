using Shirabe.Client.Services;
using Shirabe.Client.ViewModels;
using Shirabe.Core.Library;
using Shirabe.Core.Media;
using Shirabe.Core.Playback;

using Xunit;

namespace Shirabe.Tests;

/// <summary>The player keeps the video player loaded with what the audio has, through every way of changing it.</summary>
public class PlayerVideoTests
{
    private static TrackSummary Track(string title) =>
        new(Guid.NewGuid(), title, "Artist", null, null,
            new Uri(Path.Combine(Path.GetTempPath(), title + ".mp3")).AbsoluteUri);

    private static string? Name(IMediaSource? source) =>
        source is LocalFileSource file ? Path.GetFileNameWithoutExtension(file.Path) : null;

    [Fact]
    public async Task A_song_is_loaded_into_the_video_after_the_one_before_is_let_go()
    {
        SynchronizationContext.SetSynchronizationContext(null);
        var video = new FakeVideoPlayer();
        var player = new PlayerViewModel(new FakeAudioPlayer(), video: video);

        await player.PlayAsync(Track("A"));
        await player.PlayAsync(Track("B"));

        Assert.Equal([null, "A", null, "B"], video.Loads.Select(Name));
    }

    [Fact]
    public async Task A_song_that_cannot_be_loaded_leaves_the_video_empty()
    {
        SynchronizationContext.SetSynchronizationContext(null);
        var video = new FakeVideoPlayer();
        var audio = new FakeAudioPlayer();
        var player = new PlayerViewModel(audio, video: video);
        await player.PlayAsync(Track("A"));
        audio.LoadException = new IOException("damaged");

        await player.PlayAsync(Track("B"));

        Assert.Null(video.Loads[^1]);
    }

    [Fact]
    public async Task The_video_moves_on_with_a_song_the_engine_joined()
    {
        SynchronizationContext.SetSynchronizationContext(null);
        var video = new FakeVideoPlayer();
        var audio = new PreloadingAudio();
        var player = new PlayerViewModel(audio, new AppSettings { Gapless = true }, video: video);
        await player.PlayTracksAsync([Track("A"), Track("C")], 0);
        var next = audio.Next;
        Assert.NotNull(next);

        audio.Advance();

        Assert.Same(next, video.Loads[^1]);
        Assert.Equal("C", Name(video.Loads[^1]));
    }

    [Fact]
    public async Task A_file_being_written_is_let_go_by_the_video_too_and_comes_back()
    {
        SynchronizationContext.SetSynchronizationContext(null);
        var video = new FakeVideoPlayer();
        var player = new PlayerViewModel(new FakeAudioPlayer(), video: video);
        var track = Track("A");
        await player.PlayAsync(track);
        IMediaSource? during = new LocalFileSource("unset");

        await player.WithFileReleasedAsync(track.RecordingId, () =>
        {
            during = video.Loads[^1];
            return Task.FromResult(0);
        });

        Assert.Null(during);
        Assert.Equal("A", Name(video.Loads[^1]));
    }

    private sealed class PreloadingAudio : FakeAudioPlayer, IPreloadingPlayer
    {
        public IMediaSource? Next { get; private set; }

        public event EventHandler<IMediaSource>? Advanced;

        public Task SetNextAsync(IMediaSource? source, TimeSpan crossfade = default, float gain = 1,
            CancellationToken cancellationToken = default)
        {
            Next = source;
            return Task.CompletedTask;
        }

        public void Advance() => Advanced?.Invoke(this, Next!);
    }

    private sealed class FakeVideoPlayer : IVideoPlayer
    {
        public List<IMediaSource?> Loads { get; } = [];

        public VideoDetails? Video => null;

        public bool Active => false;

        public int MaxWidth { get; set; }

        public int MaxHeight { get; set; }

        public TimeSpan Offset { get; set; }

        public bool HardwareDecoding { get; set; }

        public event EventHandler? VideoChanged
        {
            add { }
            remove { }
        }

        public event EventHandler<string>? Failed
        {
            add { }
            remove { }
        }

        public Task LoadAsync(IMediaSource? source, CancellationToken cancellationToken = default)
        {
            Loads.Add(source);
            return Task.CompletedTask;
        }

        public Task SetActiveAsync(bool active) => Task.CompletedTask;

        public IVideoFrame? TryGetFrame() => null;

        public void Dispose()
        {
        }
    }
}