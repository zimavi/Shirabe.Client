namespace Shirabe.Core.Lyrics;

/// <summary>Who sings a line: the first singer of the song, another singer (a duet), or everyone together (a group such as "Harmony").</summary>
public enum LyricVoice
{
    First,
    Second,
    Group,
}

/// <summary>One word (or syllable) of a line, with the time it is sung.</summary>
/// <param name="SpaceAfter">The file puts a space after it; false inside a word that is sung in several parts.</param>
public sealed record LyricWord(TimeSpan Start, TimeSpan End, string Text, bool SpaceAfter = false);

/// <summary>
/// One line of lyrics. <see cref="Start"/> is null for plain (unsynchronized) lyrics. <see cref="End"/> is only known
/// for some formats; a line is current from its start until the next line starts. An empty <see cref="Text"/> is a pause.
/// <see cref="Background"/> is the background vocal (already in <see cref="Text"/>), which is not part of <see cref="Words"/>;
/// <see cref="BackgroundWords"/> are its words when the file times them. <see cref="Voice"/> says who sings the line: a
/// second singer (a duet) is shown on the right, a group (harmony) in the middle. <see cref="Translation"/> and
/// <see cref="Romanization"/> belong to the line but are not part of <see cref="Text"/>;
/// <see cref="RomanizationWords"/> are the romanization's words when the file times them.
/// </summary>
public sealed record LyricLine(
    TimeSpan? Start,
    TimeSpan? End,
    string Text,
    IReadOnlyList<LyricWord>? Words = null,
    string? Background = null,
    IReadOnlyList<LyricWord>? BackgroundWords = null,
    LyricVoice Voice = LyricVoice.First,
    string? Translation = null,
    string? Romanization = null,
    IReadOnlyList<LyricWord>? RomanizationWords = null);

/// <summary>The lyrics of one song, and where they came from.</summary>
/// <param name="Source">A sentence for the person: where these lyrics were found.</param>
public sealed record SongLyrics(IReadOnlyList<LyricLine> Lines, bool IsSynced, string Source)
{
    /// <returns>The lyrics, or null when there is no line with any text in them.</returns>
    public static SongLyrics? Of(IReadOnlyList<LyricLine>? lines, string source) =>
        lines is { Count: > 0 } && lines.Any(l => l.Text.Length > 0)
            ? new SongLyrics(lines, lines.All(l => l.Start is not null), source)
            : null;

    /// <summary>
    /// Lyrics from text. The content decides the format, not where the text came from: tags, files and providers are often
    /// not what they say they are.
    /// </summary>
    /// <returns>The lyrics, or null when the text has none.</returns>
    public static SongLyrics? FromText(string text, string source) =>
        text.TrimStart().StartsWith('<')
            ? Of(TtmlParser.Parse(text), source)
            : Of(LrcParser.Parse(text), source);
}