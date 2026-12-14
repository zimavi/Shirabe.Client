namespace Shirabe.Client.Services;

/// <summary>What the system's media controls can ask of the player.</summary>
public enum MediaCommand
{
    Play,
    Pause,
    Toggle,
    Next,
    Previous,

    /// <summary>Comes with the position to move to, in seconds.</summary>
    Seek,
}

/// <summary>The song as the system shows it. Times are in seconds; the system counts on from them by itself.</summary>
public sealed record NowPlaying(
    string Title,
    IReadOnlyList<string> Artists,
    string? Album,
    double Duration,
    double Position,
    double Speed,
    bool IsPlaying,
    string? ArtworkPath);

/// <summary>The media controls of an operating system.</summary>
public interface IMediaCentre
{
    /// <summary>Sends what the user presses to <paramref name="handler"/>, on any thread.</summary>
    void Listen(Action<MediaCommand, double> handler);

    /// <summary>Shows the song, or nothing when there is none.</summary>
    void Show(NowPlaying? song);
}