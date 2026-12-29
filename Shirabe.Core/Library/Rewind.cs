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

/// <summary>A day and how often something was played on it.</summary>
public sealed record RewindDay(DateOnly Date, int Plays);

/// <summary>The song played most often within one day.</summary>
public sealed record RewindRepeat(RewindItem Song, DateOnly Date);

/// <summary>Plays with no long break between them.</summary>
public sealed record RewindSession(DateTimeOffset StartedAt, TimeSpan Length, int Plays);

/// <summary>What was played for the first time in the period, as far as the history goes.</summary>
public sealed record RewindDiscoveries(
    int SongCount,
    int ArtistCount,
    IReadOnlyList<RewindItem> Songs,
    IReadOnlyList<RewindItem> Artists);

/// <summary>The first and last day something was played in the period, and on how many days.</summary>
public sealed record RewindSpan(DateOnly First, DateOnly Last, int Days);

/// <summary>The month or year before.</summary>
public sealed record RewindPrevious(int Plays, TimeSpan Listened);

/// <summary>A label for how someone listened; the first of these that fits.</summary>
public enum RewindPersonality
{
    RepeatListener,
    Explorer,
    NightOwl,
    EarlyBird,
    Loyalist,
    AllRounder,
}

/// <summary>The recap of a period.</summary>
/// <param name="Timeline">Plays per day of the month, or per month of the year.</param>
/// <param name="Hours">Plays by the hour of the day they started in.</param>
/// <param name="WeekHours">The same for each day of the week: 24 hours of Sunday, then of Monday and so on.</param>
/// <param name="LongestStreak">The most days in a row with a play.</param>
/// <param name="Repeat">Null when no song was played twice on one day.</param>
/// <param name="Discoveries">Null when nothing was listened to before the period: everything would be new.</param>
/// <param name="Previous">Null when the month or year before has no plays.</param>
/// <param name="Personality">Null when there are too few plays to say.</param>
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
    IReadOnlyList<int> WeekHours,
    int LongestStreak,
    RewindDay? BusiestDay,
    RewindRepeat? Repeat,
    RewindSession? LongestSession,
    RewindDiscoveries? Discoveries,
    RewindPrevious? Previous,
    RewindPersonality? Personality,
    int DaysPlayed,
    RewindSpan? TopSongSpan,
    RewindSpan? TopArtistSpan,
    RewindSpan? TopAlbumSpan)
{
    private const int Top = 10;
    private const int EnoughToJudge = 10;

    // Longer than a skipped song or two, which leave no play behind.
    private static readonly TimeSpan SessionBreak = TimeSpan.FromMinutes(10);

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

        (Listen Listen, TrackSummary? Track) Find(Listen l) => (l,
            l.RecordingId is { } id && byId.TryGetValue(id, out var found)
                ? found
                : byText.GetValueOrDefault(Key(l.Artist, l.Title)));

        var all = listens.Select(Find).ToList();
        var heard = all.Where(h => period.Contains(h.Listen.StartedAt)).ToList();
        // Months compare as one number, so that January follows December.
        var before = all.Where(h => IsBefore(period, h.Listen.StartedAt)).ToList();

        var songs = heard.Select(Song).ToList();
        var artists = heard.SelectMany(ArtistsOf).ToList();

        var played = heard.Select(h =>
        {
            if (h.Track is not null && albumOf.TryGetValue(h.Track.RecordingId, out var album))
                return (Key: album.Id.ToString(), Name: album.Title, album.Artist, album.ArtworkPath, Day: Day(h.Listen));

            var name = h.Track?.Album ?? h.Listen.Album;
            var artist = h.Track?.Artist ?? h.Listen.Artist;
            return (Key: string.IsNullOrWhiteSpace(name) ? "" : Key(artist, name), Name: name ?? "", Artist: artist,
                h.Track?.ArtworkPath, Day: Day(h.Listen));
        }).Where(a => a.Key.Length > 0);

        var timeline = new int[period.Month is { } month ? DateTime.DaysInMonth(period.Year, month) : 12];
        var hours = new int[24];
        var weekHours = new int[7 * 24];
        foreach (var (listen, _) in heard)
        {
            timeline[(period.Month is null ? listen.StartedAt.Month : listen.StartedAt.Day) - 1]++;
            hours[listen.StartedAt.Hour]++;
            weekHours[(int)listen.StartedAt.DayOfWeek * 24 + listen.StartedAt.Hour]++;
        }

        var days = heard.GroupBy(h => Day(h.Listen)).OrderBy(g => g.Key).ToList();
        var busiest = days.MaxBy(g => g.Count()); // the first of equals
        var repeat = days
            .Select(g => (g.Key, Song: Ranked(g.Select(Song))[0].Item))
            .Where(d => d.Song.Plays > 1)
            .OrderByDescending(d => d.Song.Plays).FirstOrDefault();

        RewindDiscoveries? discoveries = null;
        if (before.Count > 0)
        {
            var oldSongs = before.Select(h => Song(h).Key).ToHashSet();
            var oldArtists = before.SelectMany(ArtistsOf).Select(a => a.Key).ToHashSet();
            var newSongs = songs.Where(x => !oldSongs.Contains(x.Key)).ToList();
            var newArtists = artists.Where(x => !oldArtists.Contains(x.Key)).ToList();
            discoveries = new RewindDiscoveries(
                newSongs.Select(x => x.Key).Distinct().Count(),
                newArtists.Select(x => x.Key).Distinct().Count(),
                Items(Ranked(newSongs)),
                Items(Ranked(newArtists)));
        }

        var earlier = period.Month is { } m
            ? new DateTime(period.Year, m, 1).AddMonths(-1) is var last ? new(last.Year, last.Month) : default
            : new RewindPeriod(period.Year - 1);
        var previous = all.Where(h => earlier.Contains(h.Listen.StartedAt)).Select(h => h.Listen).ToList();

        var songCount = songs.Select(x => x.Key).Distinct().Count();
        var rankedSongs = Ranked(songs);
        var rankedArtists = Ranked(artists);
        var rankedAlbums = Ranked(played);
        var topSongs = Items(rankedSongs);
        var topArtists = Items(rankedArtists);

        return new Rewind(
            heard.Count,
            Total(heard.Select(h => h.Listen)),
            songCount,
            artists.Select(a => a.Key).Distinct().Count(),
            topSongs,
            topArtists,
            Items(rankedAlbums),
            timeline,
            hours,
            weekHours,
            Streak(days.Select(g => g.Key)),
            busiest is null ? null : new RewindDay(busiest.Key, busiest.Count()),
            repeat.Song is null ? null : new RewindRepeat(repeat.Song, repeat.Key),
            Session(heard.Select(h => h.Listen)),
            discoveries,
            previous.Count == 0 ? null : new RewindPrevious(previous.Count, Total(previous)),
            Judge(heard.Count, songCount, discoveries, topSongs, topArtists, hours),
            days.Count,
            rankedSongs.Select(r => r.Span).FirstOrDefault(),
            rankedArtists.Select(r => r.Span).FirstOrDefault(),
            rankedAlbums.Select(r => r.Span).FirstOrDefault());
    }

    private static (string Key, string Name, string? Artist, string? ArtworkPath, DateOnly Day) Song(
        (Listen Listen, TrackSummary? Track) h) => (
        h.Track?.RecordingId.ToString() ?? Key(h.Listen.Artist, h.Listen.Title),
        h.Track?.Title ?? h.Listen.Title,
        h.Track?.Artist ?? h.Listen.Artist,
        h.Track?.ArtworkPath,
        Day(h.Listen));

    private static IEnumerable<(string Key, string Name, string? Artist, string? ArtworkPath, DateOnly Day)> ArtistsOf(
        (Listen Listen, TrackSummary? Track) h)
    {
        IEnumerable<string> names = h.Track is { Artists.Count: > 0 } track
            ? track.Artists.Select(a => a.Name).Distinct(StringComparer.OrdinalIgnoreCase)
            : string.IsNullOrWhiteSpace(h.Listen.Artist) ? [] : [h.Listen.Artist];
        return names.Select(name =>
            (name.ToUpperInvariant(), name, (string?)null, h.Track?.ArtworkPath, Day(h.Listen)));
    }

    private static bool IsBefore(RewindPeriod period, DateTimeOffset at) =>
        at.Year < period.Year || (at.Year == period.Year && at.Month < period.Month);

    private static DateOnly Day(Listen listen) => DateOnly.FromDateTime(listen.StartedAt.DateTime);

    private static TimeSpan Total(IEnumerable<Listen> listens) => new(listens.Sum(l => l.Listened?.Ticks ?? 0));

    private static RewindSession? Session(IEnumerable<Listen> listens)
    {
        RewindSession? longest = null, current = null;
        var end = DateTimeOffset.MinValue;
        foreach (var listen in listens.OrderBy(l => l.StartedAt))
        {
            if (current is null || listen.StartedAt - end > SessionBreak)
                current = new RewindSession(listen.StartedAt, TimeSpan.Zero, 0);
            var ends = listen.StartedAt + (listen.Listened ?? TimeSpan.Zero);
            if (ends > end) end = ends;
            current = current with { Length = end - current.StartedAt, Plays = current.Plays + 1 };
            if (longest is null || current.Length > longest.Length) longest = current;
        }

        return longest;
    }

    private static RewindPersonality? Judge(int plays, int songCount, RewindDiscoveries? discoveries,
        IReadOnlyList<RewindItem> songs, IReadOnlyList<RewindItem> artists, int[] hours)
    {
        if (plays < EnoughToJudge) return null;

        double Share(int count) => (double)count / plays;

        if (Share(songs[0].Plays) >= 0.2) return RewindPersonality.RepeatListener;
        if (discoveries is not null && discoveries.SongCount * 2 >= songCount) return RewindPersonality.Explorer;
        if (Share(hours[22] + hours[23] + hours.Take(5).Sum()) >= 0.3) return RewindPersonality.NightOwl;
        if (Share(hours.Skip(5).Take(5).Sum()) >= 0.3) return RewindPersonality.EarlyBird;
        if (artists.Count > 0 && Share(artists[0].Plays) >= 0.4) return RewindPersonality.Loyalist;
        return RewindPersonality.AllRounder;
    }

    // Upper case on both sides of U+001F, which no name holds: equal keys are one song whatever the capitals.
    private static string Key(string? artist, string title) => $"{artist}\u001f{title}".ToUpperInvariant();

    private static IReadOnlyList<(RewindItem Item, RewindSpan Span)> Ranked(
        IEnumerable<(string Key, string Name, string? Artist, string? ArtworkPath, DateOnly Day)> plays) =>
    [
        .. plays.GroupBy(p => p.Key)
            .Select(g => (
                Item: new RewindItem(g.First().Name, g.First().Artist, g.Count(),
                    g.Select(p => p.ArtworkPath).FirstOrDefault(path => path is not null)),
                Span: new RewindSpan(g.Min(p => p.Day), g.Max(p => p.Day), g.Select(p => p.Day).Distinct().Count())))
            .OrderByDescending(r => r.Item.Plays)
            .ThenBy(r => r.Item.Name, StringComparer.CurrentCultureIgnoreCase)
            .Take(Top)
    ];

    private static IReadOnlyList<RewindItem> Items(IReadOnlyList<(RewindItem Item, RewindSpan Span)> ranked) =>
        [.. ranked.Select(r => r.Item)];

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