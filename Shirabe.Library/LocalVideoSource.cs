using Shirabe.Core.Media;

namespace Shirabe.Library;

/// <summary>
/// The video files beside a song: the same name with one of these endings, most preferred first. Whether one of them
/// can be played is for the video player to find out. Nothing here touches the network.
/// </summary>
public static class LocalVideoSource
{
    private static readonly string[] Extensions = [".webm", ".mkv", ".mp4", ".m4v", ".mov", ".ogv"];

    public static IReadOnlyList<LocalFileSource> Beside(IMediaSource song) =>
        song is LocalFileSource file
            ? [.. Extensions.Select(e => Path.ChangeExtension(file.Path, e)).Where(File.Exists)
                .Select(path => new LocalFileSource(path))]
            : [];
}