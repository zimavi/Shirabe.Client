namespace Shirabe.Core.Library;

/// <summary>Which files a library takes as music.</summary>
public static class AudioFiles
{
    public static IReadOnlySet<string> Extensions { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        ".mp3",
        ".flac",
        ".ogg",
        ".oga",
        ".opus",
        ".wav",
        ".m4a",
        ".aac",
        ".wma",
        ".aiff",
        ".aif",
    };

    public static bool IsAudio(string path) => Extensions.Contains(Path.GetExtension(path));
}