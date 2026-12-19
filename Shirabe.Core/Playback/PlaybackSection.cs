namespace Shirabe.Core.Playback;

/// <summary>
/// A part of one song that is played on its own. Kept when <paramref name="Enabled"/> is off, so it can be turned back on.
/// </summary>
public sealed record PlaybackSection(TimeSpan Start, TimeSpan End, bool Enabled = true)
{
    /// <summary>Shorter than this would loop faster than the position is checked.</summary>
    public static readonly TimeSpan MinimumLength = TimeSpan.FromSeconds(1);

    /// <summary>Whether this is a usable section of a song of the given length (null: not known, so no upper limit).</summary>
    public bool IsValid(TimeSpan? duration) =>
        Start >= TimeSpan.Zero && End - Start >= MinimumLength && (duration is not { } length || End <= length);

    /// <summary>
    /// The end has been reached: playback is at or past it. Also true after a seek beyond it, so the song carries on
    /// as if the section had ended.
    /// </summary>
    public bool IsOver(TimeSpan position) => Enabled && position >= End;

    /// <summary>The section ends where the song does, so the song's own end handling does the job.</summary>
    public bool EndsWithSong(TimeSpan? duration) => duration is { } length && End >= length - TimeSpan.FromMilliseconds(50);
}