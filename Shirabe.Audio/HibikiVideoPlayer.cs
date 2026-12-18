using Hibiki.Audio.Video;

using Shirabe.Core.Library;
using Shirabe.Core.Media;
using Shirabe.Core.Playback;
using Shirabe.Metadata;

namespace Shirabe.Audio;

/// <summary>
/// <see cref="IVideoPlayer"/> over Hibiki's video decoder, on the audio player's clock. A source is probed when loaded and
/// opened only while <see cref="Active"/>; each takes a stream of its own, beside the one the audio reads.
/// </summary>
/// <param name="beside">The files that may hold a source's video in its place, most preferred first. Null: none.</param>
/// <param name="videoLinks">Where linked videos are downloaded and kept. Null: links are not used.</param>
public sealed class HibikiVideoPlayer(
    IAudioPlayer audio,
    Func<IMediaSource, IReadOnlyList<LocalFileSource>>? beside = null,
    IVideoLinks? videoLinks = null) : IVideoPlayer, ICodecSupport, IFFmpegCheck
{
    private const int MaxLinksTried = 2; // each may be a large download
    private static readonly string[] Codecs = ["vp8", "vp08", "vp9", "vp09", "av1", "av01", "theora"];

    // What a link's type calls the codecs that only the operating system can decode.
    private static readonly (string Decoder, string[] Names)[] SystemOnly =
        [("h264", ["avc1", "avc3"]), ("hevc", ["hvc1", "hev1"])];

    private readonly SemaphoreSlim _gate = new(1, 1); // one load or switch at a time
    private readonly Lock _decoderLock = new();
    private CancellationTokenSource _loading = new();
    private IMediaSource? _source;
    private IReadOnlyList<VideoLink> _links = []; // linked videos of the source still to be downloaded and tried
    private CancellationToken _current; // of the load that found them
    private VideoDecoder? _decoder;
    private bool _disposed;

    public VideoDetails? Video { get; private set; }

    public string? UnplayableFile { get; private set; }

    public bool Downloadable => DownloadLinks && _links.Count > 0;

    public double? Downloading { get; private set; }

    public bool DownloadFailed { get; private set; }

    public bool DownloadLinks { get; set; }

    public bool Active { get; private set; }

    public int MaxWidth { get; set; } = 1920;

    public int MaxHeight { get; set; } = 1080;

    public TimeSpan Offset { get; set; }

    public bool HardwareDecoding { get; set; }

    public bool SystemCodecs { get; set; }

    public string? FFmpegFolder { get; set; }

    public CodecSupport Supports(string codec) => VideoSupport.DecoderFor(codec, Decoding()) switch
    {
        VideoDecoderKind.Bundled => CodecSupport.Bundled,
        VideoDecoderKind.System => CodecSupport.System,
        VideoDecoderKind.External => CodecSupport.Custom,
        _ => CodecSupport.None,
    };

    public FFmpegCheck Check(string folder)
    {
        var status = VideoSupport.LoadExternalFFmpeg(folder);
        return new((FFmpegState)status.State, status.Version);
    }

    // What decides who decodes: the states match the library's.
    private VideoOptions Decoding() => new() { SystemCodecs = SystemCodecs, FFmpegFolder = FFmpegFolder };

    public event EventHandler? VideoChanged;

    public event EventHandler? DownloadChanged;

    public event EventHandler<string>? Failed;

    public async Task LoadAsync(IMediaSource? source, IReadOnlyList<VideoLink>? links = null,
        CancellationToken cancellationToken = default)
    {
        var loading = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        await Interlocked.Exchange(ref _loading, loading).CancelAsync().ConfigureAwait(false);

        // Not cancellable: a caller that was told the load is over must know the file before it is closed.
        await _gate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
        try
        {
            if (_disposed) return;

            CloseDecoder();
            _source = null;
            SetDownloading(null, CancellationToken.None);
            SetVideo(null);
            if (source is null || loading.IsCancellationRequested) return;

            var token = _current = loading.Token;
            var found = await Task.Run(() => FindAsync(source, links ?? [], token), token).ConfigureAwait(false);

            _source = found.Shown;
            SetVideo(found.Video, found.Unplayable, found.Links);
            if (!Active) return;

            if (found.Shown is { } shown) await OpenDecoderAsync(shown, token).ConfigureAwait(false);
            else StartDownload();
        }
        catch (OperationCanceledException) when (loading.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            // A later load took its place.
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or VideoException)
        {
            Failed?.Invoke(this, ex.Message);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task SetActiveAsync(bool active)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_disposed || Active == active) return;

            Active = active;
            if (!active) CloseDecoder(); // opening again seeks to where the audio is by then
            else if (_source is { } source) await OpenDecoderAsync(source, CancellationToken.None).ConfigureAwait(false);
            else StartDownload();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or VideoException)
        {
            Failed?.Invoke(this, ex.Message);
        }
        finally
        {
            _gate.Release();
        }
    }

    public IVideoFrame? TryGetFrame()
    {
        lock (_decoderLock)
        {
            return _decoder?.TryGetFrame() is { } frame ? new Frame(frame) : null;
        }
    }

    public void Dispose()
    {
        _loading.Cancel();
        _gate.Wait();
        try
        {
            _disposed = true;
            CloseDecoder();
        }
        finally
        {
            _gate.Release();
        }
    }

    // The files beside the source in their order, then the source itself, then a linked video downloaded before: the
    // first that has pictures. Links that would have to be downloaded are only listed.
    private async Task<Found> FindAsync(IMediaSource source, IReadOnlyList<VideoLink> links,
        CancellationToken cancellationToken)
    {
        string? unplayable = null;
        foreach (var file in beside?.Invoke(source) ?? [])
        {
            if (await TryProbeAsync(file, cancellationToken).ConfigureAwait(false) is { } found)
                return new Found(file, Details(found), null, []);

            unplayable ??= Path.GetFileName(file.Path);
        }

        if (await ProbeAsync(source, cancellationToken).ConfigureAwait(false) is { } own)
            return new Found(source, Details(own), unplayable, []);

        if (videoLinks is null || links.Count == 0) return new Found(null, null, unplayable, []);

        var candidates = links.Where(l => MayPlay(l.Mime)).Take(MaxLinksTried).ToList();
        if (candidates.Count == 0) unplayable ??= links[0].Label;

        var toDownload = new List<VideoLink>();
        foreach (var link in candidates)
        {
            if (videoLinks.Find(link.Url, link.Sha256) is not { } path)
            {
                toDownload.Add(link);
                continue;
            }

            var file = new LocalFileSource(path);
            if (await TryProbeAsync(file, cancellationToken).ConfigureAwait(false) is { } found)
                return new Found(file, Details(found), null, []);

            unplayable ??= link.Label;
        }

        return new Found(null, null, unplayable, toDownload);
    }

    // A link whose type names codecs is only worth downloading when one of them is a picture codec that can be decoded.
    // shortcut: a profile the system cannot decode (10-bit H.264) is downloaded and then refused; read the profile from
    // the name if such links turn up.
    private bool MayPlay(string? mime)
    {
        var at = mime?.IndexOf("codecs=", StringComparison.OrdinalIgnoreCase) ?? -1;
        if (at < 0) return true;

        var playable = !SystemCodecs && FFmpegFolder is null
            ? Codecs
            : [.. Codecs, .. SystemOnly.Where(c => VideoSupport.DecoderFor(c.Decoder, Decoding()) is
                VideoDecoderKind.System or VideoDecoderKind.External).SelectMany(c => c.Names)];
        return mime![(at + "codecs=".Length)..].Split(';')[0].Trim().Trim('"').Split(',')
            .Any(codec => playable.Any(c => codec.Trim().StartsWith(c, StringComparison.OrdinalIgnoreCase)));
    }

    // Under the gate. Not waited for: a download must not hold up a load or a switch.
    private void StartDownload()
    {
        if (_disposed || !Active || !Downloadable || Downloading is not null) return;

        SetDownloading(0, _current);
        _ = DownloadAsync(_links, _current);
    }

    private async Task DownloadAsync(IReadOnlyList<VideoLink> links, CancellationToken cancellationToken)
    {
        try
        {
            var progress = new Report(done => SetDownloading(Math.Floor(done * 100) / 100, cancellationToken));
            string? unplayable = null;
            foreach (var link in links)
            {
                SetDownloading(0, cancellationToken);
                var path = await videoLinks!.FetchAsync(link.Url, link.Sha256, progress, cancellationToken)
                    .ConfigureAwait(false);
                if (path is null) continue;

                var file = new LocalFileSource(path);
                if (await Task.Run(() => TryProbeAsync(file, cancellationToken), cancellationToken).ConfigureAwait(false)
                    is { } found)
                {
                    await DownloadedAsync(file, Details(found), null, cancellationToken).ConfigureAwait(false);
                    return;
                }

                unplayable ??= link.Label;
            }

            await DownloadedAsync(null, null, unplayable, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception) when (cancellationToken.IsCancellationRequested)
        {
            // Another song was loaded.
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or VideoException)
        {
            Failed?.Invoke(this, ex.Message);
        }
    }

    // The end of a download: a file to show, or none with why.
    private async Task DownloadedAsync(LocalFileSource? file, VideoDetails? video, string? unplayable,
        CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
        try
        {
            if (_disposed || cancellationToken.IsCancellationRequested) return;

            SetDownloading(null, cancellationToken);
            _source = file;
            SetVideo(video, file is null ? unplayable ?? UnplayableFile : null, failed: file is null && unplayable is null);
            if (Active && file is not null) await OpenDecoderAsync(file, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private void SetDownloading(double? done, CancellationToken cancellationToken)
    {
        lock (_decoderLock)
        {
            // A load that was taken over says nothing any more.
            if (cancellationToken.IsCancellationRequested || Downloading == done) return;

            Downloading = done;
        }

        DownloadChanged?.Invoke(this, EventArgs.Empty);
    }

    private static VideoDetails Details(VideoInfo info) => new(info.Width, info.Height, info.PixelAspect);

    // For a file that stands in for the source: one that cannot be read is like one with no picture the decoder knows.
    private async Task<VideoInfo?> TryProbeAsync(IMediaSource source, CancellationToken cancellationToken)
    {
        try
        {
            return await ProbeAsync(source, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or VideoException)
        {
            return null;
        }
    }

    private async Task<VideoInfo?> ProbeAsync(IMediaSource source, CancellationToken cancellationToken)
    {
        var stream = await source.OpenReadAsync(cancellationToken).ConfigureAwait(false);
        await using (stream.ConfigureAwait(false))
            return VideoProbe.Probe(VideoSource.FromStream(stream, leaveOpen: true),
                Decoding(), cancellationToken);
    }

    private async Task OpenDecoderAsync(IMediaSource source, CancellationToken cancellationToken)
    {
        var options = new VideoOptions
        {
            MaxWidth = MaxWidth,
            MaxHeight = MaxHeight,
            HardwareDecoding = HardwareDecoding,
            SystemCodecs = SystemCodecs,
            FFmpegFolder = FFmpegFolder,
        };
        var decoder = await Task.Run(async () =>
        {
            var stream = await source.OpenReadAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                // The decoder owns the stream from here on and closes it.
                return VideoDecoder.Open(VideoSource.FromStream(stream), () => audio.Position + Offset, options,
                    cancellationToken);
            }
            catch
            {
                await stream.DisposeAsync().ConfigureAwait(false);
                throw;
            }
        }, cancellationToken).ConfigureAwait(false);

        decoder.Error += (_, e) => Failed?.Invoke(this, e.Exception.Message);
        lock (_decoderLock)
            _decoder = decoder;
    }

    private void CloseDecoder()
    {
        VideoDecoder? decoder;
        lock (_decoderLock)
            (decoder, _decoder) = (_decoder, null);

        decoder?.Dispose();
    }

    private void SetVideo(VideoDetails? video, string? unplayable = null, IReadOnlyList<VideoLink>? links = null,
        bool failed = false)
    {
        var next = links ?? [];
        if (Video == video && UnplayableFile == unplayable && DownloadFailed == failed && _links.SequenceEqual(next)) return;

        (Video, UnplayableFile, DownloadFailed, _links) = (video, unplayable, failed, next);
        VideoChanged?.Invoke(this, EventArgs.Empty);
    }

    private sealed record Found(IMediaSource? Shown, VideoDetails? Video, string? Unplayable, IReadOnlyList<VideoLink> Links);

    // Unlike Progress<T>, reports on the calling thread, so none can arrive after the download has ended.
    private sealed class Report(Action<double> report) : IProgress<double>
    {
        void IProgress<double>.Report(double value) => report(value);
    }

    private sealed class Frame(VideoFrame frame) : IVideoFrame
    {
        public int Width => frame.Width;

        public int Height => frame.Height;

        public int Stride => frame.Stride;

        public TimeSpan Time => frame.Time;

        public ReadOnlySpan<byte> Pixels => frame.Pixels;

        public void Dispose() => frame.Dispose();
    }
}