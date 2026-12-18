using Shirabe.Audio;
using Shirabe.Client.Immersive;
using Shirabe.Client.Services;
using Shirabe.Client.ViewModels;
using Shirabe.Core.Playback;

using Xunit;

namespace Shirabe.Tests;

public class CodecsSettingsViewModelTests
{
    private readonly AppSettings _settings = new();

    [Fact]
    public void Each_codec_says_where_its_decoder_comes_from()
    {
        var page = new CodecsSettingsViewModel(_settings, new Support(codec => codec switch
        {
            "h264" => CodecSupport.System,
            "vp9" => CodecSupport.Bundled,
            _ => CodecSupport.None,
        }));

        Assert.Equal("From the system", Status(page.Video, "H.264 (AVC)"));
        Assert.Equal("Included", Status(page.Video, "VP9"));
        Assert.Equal("Not available", Status(page.Video, "AV1"));
        Assert.Empty(page.Audio);
        Assert.False(page.HasAudio);
    }

    [Fact]
    public void Turning_the_systems_codecs_off_is_said_in_the_list()
    {
        var page = new CodecsSettingsViewModel(_settings, new Support(_ => CodecSupport.System));
        var changed = new List<string?>();
        page.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        page.VideoCodecsIndex = 1;

        Assert.Equal(VideoCodecSource.Bundled, _settings.VideoCodecs);
        Assert.Contains(nameof(page.Video), changed);
        Assert.Equal("Turned off", Status(page.Video, "H.265 (HEVC)"));
    }

    [Fact]
    public void Only_a_missing_H264_or_HEVC_comes_with_advice()
    {
        var page = new CodecsSettingsViewModel(_settings, new Support(_ => CodecSupport.None));

        var advised = page.Video.Where(row => row.Hint is not null).Select(row => row.Name);

        string[] expected = OperatingSystem.IsMacOS() ? [] : ["H.264 (AVC)", "H.265 (HEVC)"];
        Assert.Equal(expected, advised);
    }

    // The real players, asked by the page's own names: a name FFmpeg does not know would only show as not available.
    [Fact]
    public void The_shipped_decoders_are_the_ones_listed_as_included()
    {
        using var audio = new HibikiAudioPlayer(() => new SilentOutput());
        using var video = new HibikiVideoPlayer(audio);
        var page = new CodecsSettingsViewModel(_settings, video, audio);

        Assert.Equal(["AV1", "VP9", "VP8", "Theora"], Included(page.Video));
        Assert.Equal(["AC-3", "E-AC-3", "DTS", "Dolby TrueHD"],
            page.Audio.Where(row => row.Status == "Not available").Select(row => row.Name));
        Assert.Equal(13, Included(page.Audio).Count());
    }

    [Fact]
    public async Task A_picked_folder_is_tried_and_the_result_is_said()
    {
        var folders = new FakeFolderPicker { Choice = Path.GetFullPath("ffmpeg") };
        var ffmpeg = new FakeCheck(new FFmpegCheck(FFmpegState.Loaded, "7.1.1"));
        var page = new CodecsSettingsViewModel(_settings, new Support(_ => CodecSupport.Custom), null, folders, ffmpeg);
        Assert.Null(page.FFmpegStatus); // not the source yet
        Assert.Empty(ffmpeg.Tried);

        page.VideoCodecsIndex = (int)VideoCodecSource.Custom;
        Assert.Equal("Choose the folder with the libraries of FFmpeg 6.1 or newer. Until then these videos do not play.",
            page.FFmpegStatus);

        await page.ChooseFolderCommand.ExecuteAsync(null);

        Assert.Equal(folders.Choice, _settings.FFmpegFolder);
        Assert.Equal([folders.Choice], ffmpeg.Tried);
        Assert.Equal("Ready: 7.1.1", page.FFmpegStatus);
        Assert.Equal("From your FFmpeg", Status(page.Video, "H.264 (AVC)"));
    }

    [Theory]
    [InlineData(FFmpegState.NotFound, "no FFmpeg libraries")]
    [InlineData(FFmpegState.UnsupportedVersion, "older than 6.1")]
    [InlineData(FFmpegState.NoDecoder, "without H.264")]
    [InlineData(FFmpegState.RestartNeeded, "Restart Shirabe")]
    [InlineData(FFmpegState.LoadFailed, "could not be loaded")]
    public void A_folder_that_does_not_work_says_why(FFmpegState state, string text)
    {
        _settings.VideoCodecs = VideoCodecSource.Custom;
        _settings.FFmpegFolder = Path.GetFullPath("ffmpeg");

        var page = new CodecsSettingsViewModel(_settings, null, null, null, new FakeCheck(new FFmpegCheck(state)));

        Assert.Contains(text, page.FFmpegStatus);
    }

    [Fact]
    public void A_folder_is_not_loaded_while_it_is_not_the_source()
    {
        _settings.FFmpegFolder = Path.GetFullPath("ffmpeg");
        var ffmpeg = new FakeCheck(new FFmpegCheck(FFmpegState.Loaded, "7.1.1"));

        _ = new CodecsSettingsViewModel(_settings, null, null, null, ffmpeg);

        Assert.Empty(ffmpeg.Tried);
    }

    private static IEnumerable<string> Included(IEnumerable<CodecRow> rows) =>
        rows.Where(row => row.Status == "Included").Select(row => row.Name);

    private static string Status(IEnumerable<CodecRow> rows, string name) => rows.Single(row => row.Name == name).Status;

    private sealed class FakeCheck(FFmpegCheck result) : IFFmpegCheck
    {
        public List<string> Tried { get; } = [];

        public FFmpegCheck Check(string folder)
        {
            Tried.Add(folder);
            return result;
        }
    }

    private sealed class Support(Func<string, CodecSupport> of) : ICodecSupport
    {
        public CodecSupport Supports(string codec) => of(codec);
    }
}