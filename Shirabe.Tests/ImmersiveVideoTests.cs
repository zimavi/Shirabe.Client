using Avalonia;

using Shirabe.Client.Immersive;
using Shirabe.Client.Services;
using Shirabe.Client.ViewModels;
using Shirabe.Client.Views;
using Shirabe.Core.Library;
using Shirabe.Core.Lyrics;
using Shirabe.Core.Playback;

using Xunit;

namespace Shirabe.Tests;

/// <summary>The Song | Video choice of immersive mode.</summary>
public class ImmersiveVideoTests
{
    private readonly FakeAudioPlayer _audio = new();
    private readonly FakeVideoPlayer _video = new();
    private readonly AppSettings _settings = new();
    private readonly PlayerViewModel _player;
    private readonly ImmersiveViewModel _immersive;

    public ImmersiveVideoTests()
    {
        SynchronizationContext.SetSynchronizationContext(null); // run UI-thread hops inline
        _player = new PlayerViewModel(_audio, _settings, video: _video);
        _immersive = new ImmersiveViewModel(_player, new TimedLyrics(), _settings);
    }

    private async Task OpenASongAsync(bool withVideo = true)
    {
        var path = Path.Combine(Path.GetTempPath(), "A.mp3");
        await _player.PlayAsync(new TrackSummary(Guid.NewGuid(), "A", "Someone", null, null,
            new Uri(path).AbsoluteUri));
        _immersive.ToggleCommand.Execute(null);
        if (withVideo) _video.Show(new VideoDetails(640, 360, 1));
    }

    [Fact]
    public async Task A_song_without_video_offers_no_choice_and_keeps_its_cover()
    {
        _settings.ImmersiveVideo = true;

        await OpenASongAsync(withVideo: false);

        Assert.False(_immersive.HasVideo);
        Assert.False(_immersive.IsVideoShown);
        Assert.True(_immersive.IsLyricsShown);
        Assert.Null(_immersive.Caption);
    }

    [Fact]
    public async Task A_linked_video_keeps_the_cover_until_it_has_arrived()
    {
        _settings.ImmersiveVideo = true;
        await OpenASongAsync(withVideo: false);
        Assert.True(_video.DownloadLinks);

        _video.Show(null, downloadable: true);
        _video.Download(0);
        Assert.True(_immersive.HasVideo);
        Assert.True(_immersive.IsVideoChosen);
        Assert.False(_immersive.IsVideoShown);
        Assert.True(_immersive.IsBackdropShown);
        Assert.Equal("Downloading video…", _immersive.DownloadText);

        _video.Download(0.42);
        Assert.Equal("Downloading video… 42%", _immersive.DownloadText);

        // On Song nothing is said; the download is left to finish.
        _immersive.ShowSongCommand.Execute(null);
        Assert.False(_immersive.IsDownloadShown);
        _immersive.ShowVideoCommand.Execute(null);

        _video.Download(null);
        _video.Show(new VideoDetails(640, 360, 1));
        Assert.True(_immersive.IsVideoShown);
        Assert.False(_immersive.IsDownloadShown);

        _settings.DownloadVideosEnabled = false;
        Assert.False(_video.DownloadLinks);
    }

    [Fact]
    public async Task The_choice_is_kept_in_the_settings_and_decides_what_is_decoded()
    {
        await OpenASongAsync();
        Assert.True(_immersive.HasVideo);
        Assert.False(_immersive.IsVideoShown);
        Assert.False(_video.Active);

        _immersive.ShowVideoCommand.Execute(null);
        Assert.True(_settings.ImmersiveVideo);
        Assert.True(_immersive.IsVideoRunning);
        Assert.False(_immersive.IsBackdropShown);
        Assert.True(_video.Active);

        _immersive.Close();
        Assert.False(_immersive.IsVideoRunning);
        Assert.False(_video.Active);

        _immersive.ToggleCommand.Execute(null);
        Assert.True(_video.Active);

        _immersive.ShowSongCommand.Execute(null);
        Assert.False(_settings.ImmersiveVideo);
        Assert.False(_video.Active);
    }

    [Fact]
    public async Task Over_a_video_the_lyrics_are_a_caption_of_the_line_being_sung()
    {
        await OpenASongAsync();
        _immersive.ShowVideoCommand.Execute(null);
        Assert.True(_immersive.IsLyricsChosen);
        Assert.Equal(ImmersivePanel.None, _immersive.EffectivePanel);
        Assert.True(_immersive.Caption!.IsBreak); // before the first line

        _player.PositionSeconds = 4.5; // half of the 9 s until the first line is put up
        _immersive.Lyrics.Tick();
        Assert.Equal(0.5, _immersive.Caption!.Lines[0].PauseProgress, 2);

        _player.PositionSeconds = 15;
        _immersive.Lyrics.Tick();
        Assert.Equal(["second"], _immersive.Caption!.Lines.Select(line => line.Text));

        _immersive.ToggleQueueCommand.Execute(null);
        Assert.Equal(ImmersivePanel.Queue, _immersive.EffectivePanel);
        Assert.Null(_immersive.Caption);

        _immersive.ToggleLyricsCommand.Execute(null);
        _immersive.ShowSongCommand.Execute(null);
        Assert.Equal(ImmersivePanel.Lyrics, _immersive.EffectivePanel);
        Assert.Null(_immersive.Caption);
    }

    // Lines from 10 to 14 s and from 20 to 22 s, with a second voice over the end of the first.
    [Theory]
    [InlineData(5, "")] // instrumental
    [InlineData(9.5, "first")] // about to start
    [InlineData(11, "first")]
    [InlineData(13.5, "first,echo")] // two voices at once
    [InlineData(16, "echo")] // just ended
    [InlineData(18, "")]
    [InlineData(19.5, "last")]
    [InlineData(40, "")]
    public void A_caption_shows_what_is_sung_about_to_be_or_just_was(double seconds, string shown)
    {
        static LyricLine Line(double start, double end, string text) =>
            new(TimeSpan.FromSeconds(start), TimeSpan.FromSeconds(end), text);
        LyricLine[] lines = [Line(10, 14, "first"), Line(13, 15, "echo"), Line(20, 22, "last")];
        var position = TimeSpan.FromSeconds(seconds);
        List<int> active = [], captioned = [];

        LyricsTimeline.Active(lines, position, active);
        LyricsTimeline.Captioned(lines, active, position, captioned);

        Assert.Equal(shown, string.Join(',', captioned.Select(row => lines[row].Text)));
    }

    [Fact]
    public async Task A_video_file_that_cannot_be_played_is_named_in_the_details()
    {
        await OpenASongAsync(withVideo: false);
        _immersive.ToggleDetailsCommand.Execute(null);
        Assert.DoesNotContain(_immersive.Details.Rows, row => row.Label == "Video");

        _video.Show(null, "A.mp4");

        var row = Assert.Single(_immersive.Details.Rows, row => row.Label == "Video");
        Assert.Contains("A.mp4", row.Values[0].Text);

        _video.Show(null);
        Assert.DoesNotContain(_immersive.Details.Rows, row => row.Label == "Video");
    }

    [Fact]
    public async Task A_video_that_cannot_be_read_gives_way_to_the_cover_until_the_next_one()
    {
        _settings.ImmersiveVideo = true;
        await OpenASongAsync();

        _video.Fail("damaged");
        Assert.False(_immersive.HasVideo);
        Assert.False(_immersive.IsVideoShown);

        _video.Show(new VideoDetails(320, 240, 1));
        Assert.True(_immersive.IsVideoShown);
    }

    [Fact]
    public void Hardware_decoding_follows_its_setting()
    {
        Assert.True(_video.HardwareDecoding);

        _settings.VideoHardwareDecoding = false;

        Assert.False(_video.HardwareDecoding);
    }

    [Fact]
    public void The_systems_codecs_are_used_unless_only_the_bundled_ones_are_asked_for()
    {
        Assert.True(_video.SystemCodecs);

        _settings.VideoCodecs = VideoCodecSource.Bundled;

        Assert.False(_video.SystemCodecs);
    }

    [Fact]
    public void The_chosen_folder_of_FFmpeg_is_used_only_while_it_is_the_source()
    {
        _settings.FFmpegFolder = "/ffmpeg";
        Assert.Null(_video.FFmpegFolder);

        _settings.VideoCodecs = VideoCodecSource.Custom;
        Assert.Equal("/ffmpeg", _video.FFmpegFolder);
        Assert.False(_video.SystemCodecs);

        _settings.FFmpegFolder = "/other";
        Assert.Equal("/other", _video.FFmpegFolder);

        _settings.VideoCodecs = VideoCodecSource.System;
        Assert.Null(_video.FFmpegFolder);
        Assert.True(_video.SystemCodecs);
    }

    [Theory]
    [InlineData(1600, 900, 0, 0, 1600, 900)] // the same shape
    [InlineData(1000, 900, 0, 168.75, 1000, 562.5)] // bars above and below
    [InlineData(2000, 900, 200, 0, 1600, 900)] // bars at the sides
    public void The_picture_is_shown_whole_in_the_middle(double width, double height, double x, double y,
        double shownWidth, double shownHeight) =>
        Assert.Equal(new Rect(x, y, shownWidth, shownHeight),
            VideoView.Fit(new Size(640, 360), new Size(width, height)));

    private sealed class TimedLyrics : ILyricsSource
    {
        public Task<SongLyrics?> FindAsync(TrackSummary track, CancellationToken cancellationToken = default) =>
            Task.FromResult<SongLyrics?>(SongLyrics.Of(
            [
                new LyricLine(TimeSpan.FromSeconds(10), null, "first"),
                new LyricLine(TimeSpan.FromSeconds(14), null, "second")
            ], "in a test"));
    }
}