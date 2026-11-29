using System.Globalization;
using System.Text;

namespace Shirabe.Core.Playlists;

/// <param name="Location">A path or an address, as the file has it.</param>
/// <param name="Title">What <c>#EXTINF</c> calls the entry, usually "Artist - Title".</param>
public sealed record M3uEntry(string Location, string? Title = null, TimeSpan? Duration = null);

/// <param name="Name">The name given by <c>#PLAYLIST</c>, or null.</param>
/// <param name="Description">Text about the playlist, given by <c>#SHIRABE-DESCRIPTION</c>; may have several lines.</param>
/// <param name="Cover">What <c>#SHIRABE-COVER</c> says, as the file has it: a data URI or an address.</param>
public sealed record M3uPlaylist(
    string? Name,
    IReadOnlyList<M3uEntry> Entries,
    string? Description = null,
    string? Cover = null);

/// <summary>
/// M3U and M3U8 playlist files: text with one location on a line, and optional lines starting with <c>#</c>.
/// <para>
/// Shirabe adds two lines of its own, which other players pass over as comments:
/// <c>#SHIRABE-DESCRIPTION:&lt;text&gt;</c>, where <c>\\</c> stands for a backslash and <c>\n</c> for a line break; and
/// <c>#SHIRABE-COVER:&lt;picture&gt;</c>, the cover as <c>data:image/...;base64,...</c> or as an <c>https</c> address.
/// </para>
/// </summary>
public static class M3u
{
    private const string Info = "#EXTINF:";
    private const string NameLine = "#PLAYLIST:";
    private const string DescriptionLine = "#SHIRABE-DESCRIPTION:";
    private const string CoverLine = "#SHIRABE-COVER:";

    private static readonly UTF8Encoding StrictUtf8 = new(false, throwOnInvalidBytes: true);

    /// <summary>
    /// The text of a playlist file: UTF-8, or, when it is not valid UTF-8, Latin-1, which old <c>.m3u</c> files often are.
    /// </summary>
    public static string Decode(ReadOnlySpan<byte> file)
    {
        if (file.StartsWith(Encoding.UTF8.Preamble)) file = file[Encoding.UTF8.Preamble.Length..];
        try
        {
            return StrictUtf8.GetString(file);
        }
        catch (DecoderFallbackException)
        {
            return Encoding.Latin1.GetString(file);
        }
    }

    public static M3uPlaylist Parse(string text)
    {
        string? name = null;
        string? description = null;
        string? cover = null;
        string? title = null;
        TimeSpan? duration = null;
        var entries = new List<M3uEntry>();

        using var reader = new StringReader(text);
        while (reader.ReadLine() is { } raw)
        {
            var line = raw.Trim().TrimStart('\uFEFF');
            if (line.Length == 0) continue;

            if (line.StartsWith(Info, StringComparison.OrdinalIgnoreCase))
                (duration, title) = ParseInfo(line[Info.Length..]);
            else if (line.StartsWith(NameLine, StringComparison.OrdinalIgnoreCase))
                name = NullIfBlank(line[NameLine.Length..]);
            else if (line.StartsWith(DescriptionLine, StringComparison.OrdinalIgnoreCase))
                description = NullIfBlank(Unescape(line[DescriptionLine.Length..]));
            else if (line.StartsWith(CoverLine, StringComparison.OrdinalIgnoreCase))
                cover = NullIfBlank(line[CoverLine.Length..]);
            else if (line[0] != '#')
            {
                entries.Add(new M3uEntry(line, title, duration));
                (title, duration) = (null, null); // they describe one entry only
            }
        }

        return new M3uPlaylist(name, entries, description, cover);
    }

    /// <summary>The text of a playlist file, to be stored as UTF-8.</summary>
    /// <exception cref="ArgumentException">A location holds a line break, which the format cannot express.</exception>
    public static string Write(M3uPlaylist playlist)
    {
        var text = new StringBuilder("#EXTM3U\n");
        if (playlist.Name is { } name) text.Append(NameLine).Append(OneLine(name)).Append('\n');
        if (playlist.Description is { } description)
            text.Append(DescriptionLine).Append(Escape(description)).Append('\n');
        if (playlist.Cover is { } cover) text.Append(CoverLine).Append(OneLine(cover)).Append('\n');

        foreach (var entry in playlist.Entries)
        {
            if (entry.Location.AsSpan().IndexOfAny('\r', '\n') >= 0)
                throw new ArgumentException("A location cannot hold a line break.", nameof(playlist));

            var seconds = entry.Duration is { } length ? (long)Math.Round(length.TotalSeconds, MidpointRounding.AwayFromZero) : -1;
            text.Append(Info).Append(seconds.ToString(CultureInfo.InvariantCulture)).Append(',')
                .Append(OneLine(entry.Title ?? "")).Append('\n');
            // A name starting with "#" would read as a comment, and leading spaces are trimmed away.
            if (entry.Location.StartsWith('#') || entry.Location.StartsWith(' ')) text.Append("./");
            text.Append(entry.Location).Append('\n');
        }

        return text.ToString();
    }

    // "<seconds>[ attributes],<title>"; the seconds are -1 when unknown.
    private static (TimeSpan?, string?) ParseInfo(string info)
    {
        var comma = info.IndexOf(',');
        var head = (comma < 0 ? info : info[..comma]).Trim();
        var space = head.IndexOf(' ');
        if (space >= 0) head = head[..space];

        TimeSpan? duration =
            double.TryParse(head, NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds)
            && seconds is >= 0 and < int.MaxValue
                ? TimeSpan.FromSeconds(seconds)
                : null;
        return (duration, comma < 0 ? null : NullIfBlank(info[(comma + 1)..]));
    }

    private static string? NullIfBlank(string text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    private static string OneLine(string text) => text.ReplaceLineEndings(" ");

    private static string Escape(string text) =>
        text.ReplaceLineEndings("\n").Replace("\\", "\\\\").Replace("\n", "\\n");

    // A backslash before anything else, as a person editing the file may leave it, stays as it is.
    private static string Unescape(string text)
    {
        var result = new StringBuilder(text.Length);
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '\\' && i + 1 < text.Length && text[i + 1] is '\\' or 'n')
                result.Append(text[++i] == 'n' ? '\n' : '\\');
            else result.Append(text[i]);
        }

        return result.ToString();
    }
}