using System.Diagnostics;

using Hibiki.Audio.Video;

using Shirabe.Audio;
using Shirabe.Core.Library;
using Shirabe.Core.Media;
using Shirabe.Core.Playback;
using Shirabe.Library;
using Shirabe.Metadata;

using Xunit;

namespace Shirabe.Tests;

/// <summary>
/// The real video decoder, on a fake audio player whose position the test moves. The clip is 96x64, six seconds, red for
/// the first three and blue for the rest.
/// </summary>
public class HibikiVideoPlayerTests : IDisposable
{
    private readonly List<string> _files = [];
    private readonly List<string> _folders = [];
    private readonly FakeAudioPlayer _audio = new();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static string Fixture(string name) => Path.Combine(AppContext.BaseDirectory, "Fixtures", name);

    private static LocalFileSource Clip => new(Fixture("video.webm"));

    public void Dispose()
    {
        foreach (var file in _files) File.Delete(file);
        foreach (var folder in _folders) Directory.Delete(folder, recursive: true);
    }

    [Fact]
    public async Task A_loaded_video_is_described_but_not_decoded_until_it_is_wanted()
    {
        using var video = new HibikiVideoPlayer(_audio);
        var changes = 0;
        video.VideoChanged += (_, _) => changes++;

        await video.LoadAsync(Clip, cancellationToken: Token);

        Assert.Equal(new VideoDetails(96, 64, 1), video.Video);
        Assert.Equal(1, changes);
        await Task.Delay(100, Token);
        Assert.Null(video.TryGetFrame());

        await video.SetActiveAsync(true);
        using var frame = await NextAsync(video, TimeSpan.Zero);
        Assert.True(IsRed(frame));
    }

    // Runs where the operating system has the decoder: Windows and macOS, not Linux.
    [Theory]
    [InlineData("h264", "h264.mp4", "avc1.64001f")]
    [InlineData("hevc", "hevc.mp4", "hvc1")]
    public async Task H264_and_HEVC_are_shown_only_with_the_systems_codecs(string decoder, string clip, string named)
    {
        // Linux has none, and asking VideoSupport.DecoderFor there would settle FFmpeg for the whole
        // process before An_empty_folder_is_no_FFmpeg... can choose a folder.
        if (!OperatingSystem.IsWindows() && !OperatingSystem.IsMacOS())
            Assert.Skip($"This system has no {decoder} decoder.");
        if (VideoSupport.DecoderFor(decoder) != VideoDecoderKind.System)
            Assert.Skip($"This system has no {decoder} decoder.");

        var source = new LocalFileSource(Fixture(clip));
        using var video = new HibikiVideoPlayer(_audio);
        await video.LoadAsync(source, cancellationToken: Token);
        Assert.Null(video.Video);

        video.SystemCodecs = true;
        await video.SetActiveAsync(true);
        await video.LoadAsync(source, cancellationToken: Token);
        Assert.Equal((320, 180), (video.Video!.Width, video.Video.Height));
        using var frame = await NextAsync(video, TimeSpan.Zero);

        // A link that names the codec is now worth downloading.
        var links = new FakeLinks();
        using var linked = new HibikiVideoPlayer(_audio, videoLinks: links) { DownloadLinks = true, SystemCodecs = true };
        await linked.LoadAsync(Silent, [Link("a", $"video/mp4; codecs=\"{named}\"")], Token);
        Assert.True(linked.Downloadable);
    }

    [Fact]
    public void An_empty_folder_is_no_FFmpeg_and_its_codecs_are_not_available()
    {
        var folder = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
        Directory.CreateDirectory(folder);
        try
        {
            using var video = new HibikiVideoPlayer(_audio) { FFmpegFolder = folder };

            var state = video.Check(folder).State;
            // The library takes one FFmpeg per process; a test that decoded before this one has settled it.
            if (state == FFmpegState.RestartNeeded)
                Assert.Skip("FFmpeg was already settled by an earlier test in this process.");
            Assert.Equal(FFmpegState.NotFound, state);
            Assert.Equal(CodecSupport.None, video.Supports("hevc"));
            Assert.Equal(CodecSupport.Bundled, video.Supports("vp9"));
        }
        finally
        {
            Directory.Delete(folder);
        }
    }

    [Fact]
    public async Task The_pictures_follow_the_audio_position_through_jumps()
    {
        using var video = new HibikiVideoPlayer(_audio);
        await video.SetActiveAsync(true);
        await video.LoadAsync(Clip, cancellationToken: Token);

        _audio.Position = TimeSpan.FromSeconds(4.55);
        using (var later = await NextAsync(video, TimeSpan.FromSeconds(4.5)))
            Assert.True(IsBlue(later));

        _audio.Position = TimeSpan.FromSeconds(1.05);
        using var earlier = await NextAsync(video, TimeSpan.FromSeconds(1));
        Assert.True(IsRed(earlier));
    }

    [Fact]
    public async Task The_offset_is_added_to_the_position()
    {
        using var video = new HibikiVideoPlayer(_audio) { Offset = TimeSpan.FromSeconds(4.55) };
        await video.SetActiveAsync(true);
        await video.LoadAsync(Clip, cancellationToken: Token);

        using var frame = await NextAsync(video, TimeSpan.FromSeconds(4.5));
        Assert.True(IsBlue(frame));
    }

    [Fact]
    public async Task Pictures_are_reduced_to_the_largest_size_asked_for()
    {
        using var video = new HibikiVideoPlayer(_audio) { MaxWidth = 48 };
        await video.SetActiveAsync(true);
        await video.LoadAsync(Clip, cancellationToken: Token);

        Assert.Equal((96, 64), (video.Video!.Width, video.Video.Height)); // the video's own; only the pictures shrink
        using var frame = await NextAsync(video, TimeSpan.Zero);
        Assert.Equal((48, 32, 192), (frame.Width, frame.Height, frame.Stride));
    }

    [Fact]
    public async Task A_source_without_video_has_none_and_ends_the_one_before()
    {
        using var video = new HibikiVideoPlayer(_audio);
        var failures = new List<string>();
        video.Failed += (_, reason) => failures.Add(reason);
        await video.SetActiveAsync(true);
        await video.LoadAsync(Clip, cancellationToken: Token);

        await video.LoadAsync(new LocalFileSource(Fixture("a1.flac")), cancellationToken: Token);

        Assert.Null(video.Video);
        Assert.Null(video.TryGetFrame());
        Assert.Empty(failures);
    }

    [Fact]
    public async Task A_source_that_cannot_be_read_is_said_and_leaves_no_video()
    {
        using var video = new HibikiVideoPlayer(_audio);
        var failures = new List<string>();
        video.Failed += (_, reason) => failures.Add(reason);

        await video.LoadAsync(new LocalFileSource(Fixture("not-there.webm")), cancellationToken: Token);

        Assert.Null(video.Video);
        Assert.Single(failures);
    }

    [Fact]
    public async Task The_file_is_held_only_while_decoding_and_let_go_on_loading_nothing()
    {
        var path = Path.Combine(Path.GetTempPath(), $"shirabe-video-{Guid.NewGuid():N}.webm");
        _files.Add(path);
        File.Copy(Fixture("video.webm"), path);
        using var video = new HibikiVideoPlayer(_audio);

        await video.LoadAsync(new LocalFileSource(path), cancellationToken: Token);
        Assert.True(CanBeWritten(path)); // probed and closed

        await video.SetActiveAsync(true);
        Assert.False(CanBeWritten(path));
        await video.SetActiveAsync(false);
        Assert.True(CanBeWritten(path));

        await video.SetActiveAsync(true);
        await video.LoadAsync(null, cancellationToken: Token);
        Assert.True(CanBeWritten(path));
        Assert.Null(video.Video);
    }

    [Fact]
    public async Task The_last_of_several_loads_wins()
    {
        using var video = new HibikiVideoPlayer(_audio);
        await video.SetActiveAsync(true);

        var loads = new List<Task>();
        for (var i = 0; i < 10; i++)
        {
            loads.Add(video.LoadAsync(Clip, cancellationToken: Token));
            loads.Add(video.LoadAsync(new LocalFileSource(Fixture("a1.flac")), cancellationToken: Token));
        }

        loads.Add(video.LoadAsync(Clip, cancellationToken: Token));
        await Task.WhenAll(loads);

        Assert.NotNull(video.Video);
        using var frame = await NextAsync(video, TimeSpan.Zero);
        Assert.True(IsRed(frame));
    }

    // A song in a folder of its own: "good" is the clip, "bad" a file with no picture to be had.
    private string Song(params (string Name, bool Good)[] files)
    {
        var folder = Directory.CreateTempSubdirectory("shirabe-video-").FullName;
        _folders.Add(folder);
        foreach (var (name, good) in files)
            File.Copy(Fixture(good ? "video.webm" : "a1.flac"), Path.Combine(folder, name));
        return Path.Combine(folder, "song.flac");
    }

    [Fact]
    public void The_video_files_of_a_song_bear_its_name_and_come_in_a_fixed_order()
    {
        var song = Song(("song.flac", false), ("song.ogv", true), ("song.mp4", true), ("song.webm", true),
            ("song.mkv", true), ("song.mov", true), ("song.m4v", true), ("other.webm", true), ("song.avi", true));

        var found = LocalVideoSource.Beside(new LocalFileSource(song));

        Assert.Equal(["song.webm", "song.mkv", "song.mp4", "song.m4v", "song.mov", "song.ogv"],
            found.Select(file => Path.GetFileName(file.Path)));
    }

    [Fact]
    public async Task A_video_beside_the_song_is_shown_in_place_of_the_one_inside()
    {
        // The song has a video of its own: which one is decoded shows in which file is held.
        var song = Song(("song.flac", true), ("song.mkv", true));
        using var video = new HibikiVideoPlayer(_audio, LocalVideoSource.Beside);
        await video.SetActiveAsync(true);

        await video.LoadAsync(new LocalFileSource(song), cancellationToken: Token);

        Assert.NotNull(video.Video);
        Assert.Null(video.UnplayableFile);
        Assert.False(CanBeWritten(Path.ChangeExtension(song, ".mkv")));
        Assert.True(CanBeWritten(song));
    }

    [Fact]
    public async Task A_file_beside_that_cannot_be_played_is_named_and_the_next_one_tried()
    {
        using var video = new HibikiVideoPlayer(_audio, LocalVideoSource.Beside);

        await video.LoadAsync(new LocalFileSource(Song(("song.flac", false), ("song.webm", false))), cancellationToken: Token);
        Assert.Null(video.Video);
        Assert.Equal("song.webm", video.UnplayableFile);

        // The one inside the song stands in, and the file is still named.
        await video.LoadAsync(new LocalFileSource(Song(("song.flac", true), ("song.webm", false))), cancellationToken: Token);
        Assert.NotNull(video.Video);
        Assert.Equal("song.webm", video.UnplayableFile);

        // Another file beside that works: nothing to complain of.
        await video.LoadAsync(
            new LocalFileSource(Song(("song.flac", false), ("song.webm", false), ("song.mkv", true))), cancellationToken: Token);
        Assert.NotNull(video.Video);
        Assert.Null(video.UnplayableFile);

        await video.LoadAsync(null, cancellationToken: Token);
        Assert.Null(video.Video);
    }

    [Fact]
    public async Task A_linked_video_is_downloaded_only_when_pictures_are_wanted()
    {
        var links = new FakeLinks { Downloads = { [Web("a")] = Fixture("video.webm") } };
        using var video = new HibikiVideoPlayer(_audio, videoLinks: links) { DownloadLinks = true };

        await video.LoadAsync(Silent, [Link("a")], Token);

        Assert.True(video.Downloadable);
        Assert.Null(video.Video);
        Assert.Empty(links.Asked);

        await video.SetActiveAsync(true);
        await Until(() => video.Video is not null);

        Assert.Equal([Web("a")], links.Asked);
        Assert.False(video.Downloadable);
        Assert.Null(video.Downloading);
        using var frame = await NextAsync(video, TimeSpan.Zero);
        Assert.True(IsRed(frame));
    }

    [Fact]
    public async Task A_song_with_a_video_of_its_own_leaves_the_links_alone()
    {
        var links = new FakeLinks();
        using var video = new HibikiVideoPlayer(_audio, videoLinks: links) { DownloadLinks = true };
        await video.SetActiveAsync(true);

        await video.LoadAsync(Clip, [Link("a")], Token);

        Assert.NotNull(video.Video);
        Assert.False(video.Downloadable);
        Assert.Empty(links.Asked);
    }

    [Fact]
    public async Task With_downloading_off_only_a_video_downloaded_before_is_shown()
    {
        var links = new FakeLinks { Downloads = { [Web("a")] = Fixture("video.webm") } };
        using var video = new HibikiVideoPlayer(_audio, videoLinks: links);
        await video.SetActiveAsync(true);

        await video.LoadAsync(Silent, [Link("a")], Token);
        Assert.False(video.Downloadable);
        Assert.Null(video.Video);
        Assert.Empty(links.Asked);

        links.Kept.Add(Web("a"));
        await video.LoadAsync(Silent, [Link("a")], Token);
        Assert.NotNull(video.Video);
        Assert.Empty(links.Asked);
    }

    [Fact]
    public async Task Links_of_unplayable_codecs_are_passed_over_and_no_more_than_two_are_downloaded()
    {
        var links = new FakeLinks
        {
            Downloads = { [Web("b")] = Fixture("a1.flac"), [Web("c")] = Fixture("a1.flac"), [Web("d")] = Fixture("video.webm") },
        };
        using var video = new HibikiVideoPlayer(_audio, videoLinks: links) { DownloadLinks = true };
        await video.SetActiveAsync(true);

        await video.LoadAsync(Silent,
        [
            Link("a", """video/mp4; codecs="avc1.64001f, mp4a.40.2" """), Link("b", """video/webm; codecs="vp9" """),
            Link("c"), Link("d"),
        ], Token);
        await Until(() => !video.Downloadable);

        Assert.Equal([Web("b"), Web("c")], links.Asked);
        Assert.Null(video.Video);
        Assert.Equal("b", video.UnplayableFile);
        Assert.False(video.DownloadFailed);

        // None worth downloading: said at once.
        await video.LoadAsync(Silent, [Link("a", "video/mp4; codecs=hvc1")], Token);
        Assert.False(video.Downloadable);
        Assert.Equal("a", video.UnplayableFile);
    }

    [Fact]
    public async Task A_failed_download_is_told_and_a_new_song_stops_one_under_way()
    {
        var links = new FakeLinks();
        using var video = new HibikiVideoPlayer(_audio, videoLinks: links) { DownloadLinks = true };
        await video.SetActiveAsync(true);

        await video.LoadAsync(Silent, [Link("a")], Token);
        await Until(() => video.DownloadFailed);
        Assert.False(video.Downloadable);

        links.Hold = new TaskCompletionSource();
        await video.LoadAsync(Silent, [Link("b")], Token);
        Assert.Equal(0.5, video.Downloading);
        Assert.False(video.DownloadFailed);

        await video.LoadAsync(null, cancellationToken: Token);
        Assert.Null(video.Downloading);
        Assert.False(video.Downloadable);
        await Until(() => links.Cancelled == 1);
    }

    private static LocalFileSource Silent => new(Fixture("a1.flac"));

    private static string Web(string name) => $"https://example.com/{name}.webm";

    private static VideoLink Link(string name, string? mime = null) => new(Web(name), name, Mime: mime);

    private static async Task Until(Func<bool> done)
    {
        var timer = Stopwatch.StartNew();
        while (!done())
        {
            Assert.True(timer.Elapsed < TimeSpan.FromSeconds(10), "it did not happen");
            await Task.Delay(5, Token);
        }
    }

    private sealed class FakeLinks : IVideoLinks
    {
        /// <summary>The file a download of an address gives; an address not here fails.</summary>
        public Dictionary<string, string> Downloads { get; } = [];

        /// <summary>The addresses that count as downloaded before.</summary>
        public HashSet<string> Kept { get; } = [];

        public List<string> Asked { get; } = [];

        /// <summary>While set, downloads stop half way until it completes.</summary>
        public TaskCompletionSource? Hold { get; set; }

        public int Cancelled { get; private set; }

        public string? Find(string url, string? sha256) => Kept.Contains(url) ? Downloads[url] : null;

        public async Task<string?> FetchAsync(string url, string? sha256, IProgress<double>? progress = null,
            CancellationToken cancellationToken = default)
        {
            Asked.Add(url);
            progress?.Report(0.5);
            try
            {
                if (Hold is { } hold) await hold.Task.WaitAsync(cancellationToken);
            }
            catch (OperationCanceledException)
            {
                Cancelled++;
                throw;
            }

            return Downloads.GetValueOrDefault(url);
        }
    }

    private static bool CanBeWritten(string path)
    {
        try
        {
            // What a tag writer needs: nothing else holding the file. .NET enforces it on Unix too.
            using var file = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            return true;
        }
        catch (IOException)
        {
            return false;
        }
    }

    /// <summary>The first picture for the given time, waiting for the decoder and passing over others.</summary>
    private static async Task<IVideoFrame> NextAsync(IVideoPlayer video, TimeSpan time)
    {
        var timer = Stopwatch.StartNew();
        while (timer.Elapsed < TimeSpan.FromSeconds(10))
        {
            if (video.TryGetFrame() is { } frame)
            {
                if (Math.Abs((frame.Time - time).TotalSeconds) <= 0.15) return frame;
                frame.Dispose();
            }

            await Task.Delay(5, Token);
        }

        throw new TimeoutException($"no picture for {time}");
    }

    private static bool IsRed(IVideoFrame frame) => Middle(frame) is { R: > 180, B: < 80 };

    private static bool IsBlue(IVideoFrame frame) => Middle(frame) is { B: > 180, R: < 80 };

    // Away from the white square that moves along the top edge.
    private static (byte B, byte R) Middle(IVideoFrame frame)
    {
        var at = frame.Height * 3 / 4 * frame.Stride + frame.Width / 2 * 4;
        return (frame.Pixels[at], frame.Pixels[at + 2]);
    }
}