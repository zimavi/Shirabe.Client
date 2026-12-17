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

    private static IEnumerable<string> Included(IEnumerable<CodecRow> rows) =>
        rows.Where(row => row.Status == "Included").Select(row => row.Name);

    private static string Status(IEnumerable<CodecRow> rows, string name) => rows.Single(row => row.Name == name).Status;

    private sealed class Support(Func<string, CodecSupport> of) : ICodecSupport
    {
        public CodecSupport Supports(string codec) => of(codec);
    }
}