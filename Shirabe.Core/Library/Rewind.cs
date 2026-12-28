namespace Shirabe.Core.Library;

/// <summary>A calendar year, or one month of it.</summary>
public readonly record struct RewindPeriod(int Year, int? Month = null)
{
    /// <summary>By the clock where the song was played, so a late night stays in its own month after travelling.</summary>
    public bool Contains(DateTimeOffset startedAt) =>
        startedAt.Year == Year && (Month is null || startedAt.Month == Month);
}

/// <summary>One song listened to, wherever that was recorded.</summary>
/// <param name="Listened">Null where the source does not say how long.</param>
public sealed record Listen(
    DateTimeOffset StartedAt,
    string? Artist,
    string Title,
    string? Album = null,
    Guid? RecordingId = null,
    TimeSpan? Listened = null);

/// <summary>A song, artist or album with how often it was played.</summary>
public sealed record RewindItem(string Name, string? Artist, int Plays, string? ArtworkPath);

/// <summary>The recap of a period.</summary>
/// <param name="Timeline">Plays per day of the month, or per month of the year.</param>
/// <param name="Hours">Plays by the hour of the day they started in.</param>
/// <param name="LongestStreak">The most days in a row with a play.</param>
public sealed record Rewind(
    int Plays,
    TimeSpan Listened,
    int SongCount,
    int ArtistCount,
    IReadOnlyList<RewindItem> Songs,
    IReadOnlyList<RewindItem> Artists,
    IReadOnlyList<RewindItem> Albums,
    IReadOnlyList<int> Timeline,
    IReadOnlyList<int> Hours,
    int LongestStreak)
{
    private const int Top = 10;

    /// <param name="listens">May reach outside the period; those are left out.</param>
    /// <param name="tracks">The library, for current names, covers and each artist of a song on its own.</param>
    /// <param name="albums">The library's albums, so that one with several artists counts as one.</param>
    public static Rewind Build(RewindPeriod period, IEnumerable<Listen> listens, IReadOnlyList<TrackSummary> tracks,
        IReadOnlyList<AlbumSummary> albums)
    {
        var byId = tracks.DistinctBy(t => t.RecordingId).ToDictionary(t => t.RecordingId);
        // For a moved file, which is a new recording, and for listens from elsewhere.
        var byText = tracks.DistinctBy(t => Key(t.Artist, t.Title)).ToDictionary(t => Key(t.Artist, t.Title));
        var albumOf = albums.SelectMany(a => a.Tracks.Select(t => (t.Track.RecordingId, Album: a)))
            .DistinctBy(x => x.RecordingId)
            .ToDictionary(x => x.RecordingId, x => x.Album);

        var heard = listens.Where(l => period.Contains(l.StartedAt))
            .Select(l => (Listen: l, Track: l.RecordingId is { } id && byId.TryGetValue(id, out var found)
                ? found
                : byText.GetValueOrDefault(Key(l.Artist, l.Title))))
            .ToList();

        var songs = heard.Select(h => (
            Key: h.Track?.RecordingId.ToString() ?? Key(h.Listen.Artist, h.Listen.Title),
            Name: h.Track?.Title ?? h.Listen.Title,
            Artist: h.Track?.Artist ?? h.Listen.Artist,
            h.Track?.ArtworkPath));

        var artists = heard.SelectMany(h =>
        {
            IEnumerable<string> names = h.Track is { Artists.Count: > 0 } track
                ? track.Artists.Select(a => a.Name).Distinct(StringComparer.OrdinalIgnoreCase)
                : string.IsNullOrWhiteSpace(h.Listen.Artist) ? [] : [h.Listen.Artist];
            return names.Select(name =>
                (Key: name.ToUpperInvariant(), Name: name, Artist: (string?)null, h.Track?.ArtworkPath));
        }).ToList();

        var played = heard.Select(h =>
        {
            if (h.Track is not null && albumOf.TryGetValue(h.Track.RecordingId, out var album))
                return (Key: album.Id.ToString(), Name: album.Title, album.Artist, album.ArtworkPath);

            var name = h.Track?.Album ?? h.Listen.Album;
            var artist = h.Track?.Artist ?? h.Listen.Artist;
            return (Key: string.IsNullOrWhiteSpace(name) ? "" : Key(artist, name), Name: name ?? "", Artist: artist,
                h.Track?.ArtworkPath);
        }).Where(a => a.Key.Length > 0);

        var timeline = new int[period.Month is { } month ? DateTime.DaysInMonth(period.Year, month) : 12];
        var hours = new int[24];
        foreach (var (listen, _) in heard)
        {
            timeline[(period.Month is null ? listen.StartedAt.Month : listen.StartedAt.Day) - 1]++;
            hours[listen.StartedAt.Hour]++;
        }

        return new Rewind(
            heard.Count,
            new TimeSpan(heard.Sum(h => h.Listen.Listened?.Ticks ?? 0)),
            songs.Select(s => s.Key).Distinct().Count(),
            artists.Select(a => a.Key).Distinct().Count(),
            Ranked(songs),
            Ranked(artists),
            Ranked(played),
            timeline,
            hours,
            Streak(heard.Select(h => DateOnly.FromDateTime(h.Listen.StartedAt.DateTime))));
    }

    // Upper case on both sides of U+001F, which no name holds: equal keys are one song whatever the capitals.
    private static string Key(string? artist, string title) => $"{artist}\u001f{title}".ToUpperInvariant();

    private static IReadOnlyList<RewindItem> Ranked(
        IEnumerable<(string Key, string Name, string? Artist, string? ArtworkPath)> plays) =>
    [
        .. plays.GroupBy(p => p.Key)
            .Select(g => new RewindItem(g.First().Name, g.First().Artist, g.Count(),
                g.Select(p => p.ArtworkPath).FirstOrDefault(path => path is not null)))
            .OrderByDescending(i => i.Plays)
            .ThenBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase)
            .Take(Top)
    ];

    private static int Streak(IEnumerable<DateOnly> dates)
    {
        var (longest, run, previous) = (0, 0, 0);
        foreach (var day in dates.Select(d => d.DayNumber).Distinct().Order())
        {
            run = day == previous + 1 ? run + 1 : 1;
            previous = day;
            longest = Math.Max(longest, run);
        }

        return longest;
    }
}
