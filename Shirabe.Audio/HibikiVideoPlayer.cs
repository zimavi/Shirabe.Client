using Hibiki.Audio.Video;

using Shirabe.Core.Media;
using Shirabe.Core.Playback;

namespace Shirabe.Audio;

/// <summary>
/// <see cref="IVideoPlayer"/> over Hibiki's video decoder, on the audio player's clock. A source is probed when loaded and
/// opened only while <see cref="Active"/>; each takes a stream of its own, beside the one the audio reads.
/// </summary>
/// <param name="beside">The files that may hold a source's video in its place, most preferred first. Null: none.</param>
public sealed class HibikiVideoPlayer(
    IAudioPlayer audio,
    Func<IMediaSource, IReadOnlyList<LocalFileSource>>? beside = null) : IVideoPlayer
{
    private readonly SemaphoreSlim _gate = new(1, 1); // one load or switch at a time
    private readonly Lock _decoderLock = new();
    private CancellationTokenSource _loading = new();
    private IMediaSource? _source;
    private VideoDecoder? _decoder;
    private bool _disposed;

    public VideoDetails? Video { get; private set; }

    public string? UnplayableFile { get; private set; }

    public bool Active { get; private set; }

    public int MaxWidth { get; set; } = 1920;

    public int MaxHeight { get; set; } = 1080;

    public TimeSpan Offset { get; set; }

    public bool HardwareDecoding { get; set; }

    public event EventHandler? VideoChanged;

    public event EventHandler<string>? Failed;

    public async Task LoadAsync(IMediaSource? source, CancellationToken cancellationToken = default)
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
            SetVideo(null);
            if (source is null || loading.IsCancellationRequested) return;

            var (shown, video, unplayable) =
                await Task.Run(() => FindAsync(source, loading.Token), loading.Token).ConfigureAwait(false);

            _source = shown;
            SetVideo(video, unplayable);
            if (Active && shown is not null) await OpenDecoderAsync(shown, loading.Token).ConfigureAwait(false);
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

    // The files beside the source in their order, then the source itself: the first that has pictures.
    private async Task<(IMediaSource? Shown, VideoDetails? Video, string? Unplayable)> FindAsync(IMediaSource source,
        CancellationToken cancellationToken)
    {
        string? unplayable = null;
        foreach (var file in beside?.Invoke(source) ?? [])
        {
            try
            {
                if (await ProbeAsync(file, cancellationToken).ConfigureAwait(false) is { } found)
                    return (file, Details(found), null);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or VideoException)
            {
                // Counts as unplayable, like a file with no picture the decoder knows.
            }

            unplayable ??= Path.GetFileName(file.Path);
        }

        return await ProbeAsync(source, cancellationToken).ConfigureAwait(false) is { } own
            ? (source, Details(own), unplayable)
            : (null, null, unplayable);
    }

    private static VideoDetails Details(VideoInfo info) => new(info.Width, info.Height, info.PixelAspect);

    private static async Task<VideoInfo?> ProbeAsync(IMediaSource source, CancellationToken cancellationToken)
    {
        var stream = await source.OpenReadAsync(cancellationToken).ConfigureAwait(false);
        await using (stream.ConfigureAwait(false))
            return VideoProbe.Probe(VideoSource.FromStream(stream, leaveOpen: true), cancellationToken);
    }

    private async Task OpenDecoderAsync(IMediaSource source, CancellationToken cancellationToken)
    {
        var options = new VideoOptions { MaxWidth = MaxWidth, MaxHeight = MaxHeight, HardwareDecoding = HardwareDecoding };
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

    private void SetVideo(VideoDetails? video, string? unplayable = null)
    {
        if (Video == video && UnplayableFile == unplayable) return;

        (Video, UnplayableFile) = (video, unplayable);
        VideoChanged?.Invoke(this, EventArgs.Empty);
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