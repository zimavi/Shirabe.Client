using Shirabe.Core.Media;
using Shirabe.Metadata;

namespace Shirabe.Core.Playback;

/// <summary>What there is to see of the loaded source: the video's own size; the pictures may be smaller.</summary>
/// <param name="PixelAspect">The shape of one pixel, width over height: a picture is shown Width * PixelAspect wide for Height.</param>
public sealed record VideoDetails(int Width, int Height, double PixelAspect);

/// <summary>One picture, B G R A, <see cref="Height"/> rows of <see cref="Stride"/> bytes. Dispose it when drawn or not wanted.</summary>
public interface IVideoFrame : IDisposable
{
    int Width { get; }

    int Height { get; }

    int Stride { get; }

    /// <summary>When the picture is first shown, from the start of the media.</summary>
    TimeSpan Time { get; }

    ReadOnlySpan<byte> Pixels { get; }
}

/// <summary>
/// The pictures that go with what an <see cref="IAudioPlayer"/> plays. It follows that player's position by itself, through
/// seeks and changes of speed; whoever loads the audio loads the same source here.
/// </summary>
public interface IVideoPlayer : IDisposable
{
    /// <summary>The video of the loaded source; null when it has none, or nothing is loaded.</summary>
    VideoDetails? Video { get; }

    /// <summary>
    /// The name of a video file beside the source, or the label of a linked video, that has nothing that can be shown;
    /// null when there is none.
    /// </summary>
    string? UnplayableFile { get; }

    /// <summary>The source has no video on this computer, and a linked one can be downloaded, or is being.</summary>
    bool Downloadable { get; }

    /// <summary>How much of a linked video has arrived, 0 to 1 (0 while that is not known); null when none is on its way.</summary>
    double? Downloading { get; }

    /// <summary>A linked video was wanted and could not be downloaded.</summary>
    bool DownloadFailed { get; }

    /// <summary>Linked videos may be downloaded. One that was downloaded before is shown either way.</summary>
    bool DownloadLinks { get; set; }

    /// <summary>Pictures are wanted. While false nothing is decoded.</summary>
    bool Active { get; }

    /// <summary>Pictures are reduced to fit this box, keeping their shape; 0 leaves that side alone. Takes effect when the video is next opened.</summary>
    int MaxWidth { get; set; }

    int MaxHeight { get; set; }

    /// <summary>
    /// Added to the audio position before a picture is chosen. The position runs ahead of the speakers by the output's
    /// delay, so a negative offset shows the pictures later.
    /// </summary>
    TimeSpan Offset { get; set; }

    /// <summary>Decode on the graphics hardware where that can be had. Takes effect when the video is next opened.</summary>
    bool HardwareDecoding { get; set; }

    /// <summary>
    /// Decode H.264 and HEVC with the operating system's decoders, where it has them. Takes effect from the next load.
    /// </summary>
    bool SystemCodecs { get; set; }

    /// <summary>
    /// The folder of a user's FFmpeg that decodes H.264 and HEVC, in place of the system's codecs; null for none. A full
    /// path. Takes effect from the next load.
    /// </summary>
    string? FFmpegFolder { get; set; }

    /// <summary>
    /// Raised when <see cref="Video"/>, <see cref="UnplayableFile"/>, <see cref="Downloadable"/> or
    /// <see cref="DownloadFailed"/> changes. May be raised on a non-UI thread.
    /// </summary>
    event EventHandler? VideoChanged;

    /// <summary>Raised when <see cref="Downloading"/> changes. May be raised on a non-UI thread.</summary>
    event EventHandler? DownloadChanged;

    /// <summary>Raised, with the reason, when a video could not be read. The audio is not affected. May be raised on a non-UI thread.</summary>
    event EventHandler<string>? Failed;

    /// <summary>
    /// Replaces the source; null for nothing. When the task completes the previous source's file is closed. A later call
    /// takes over from an earlier one still under way, and stops the download of its video.
    /// </summary>
    /// <param name="links">Videos to download when the source has none on this computer, once pictures are wanted.</param>
    Task LoadAsync(IMediaSource? source, IReadOnlyList<VideoLink>? links = null,
        CancellationToken cancellationToken = default);

    Task SetActiveAsync(bool active);

    /// <summary>The newest picture due now, or null when there is nothing newer than the last one returned.</summary>
    IVideoFrame? TryGetFrame();
}