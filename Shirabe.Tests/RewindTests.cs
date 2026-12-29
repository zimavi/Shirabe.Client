using Shirabe.Core.Library;
using Shirabe.Metadata;

using Xunit;

namespace Shirabe.Tests;

public class RewindTests
{
    private static readonly RewindPeriod March = new(2026, 3);

    private static DateTimeOffset At(int month, int day, int hour = 12, int offset = 0) =>
        new(2026, month, day, hour, 0, 0, TimeSpan.FromHours(offset));

    private static TrackSummary Track(string title, string artist, string? album = null) =>
        new(Guid.NewGuid(), title, artist, album, TimeSpan.FromMinutes(3), "file:///x.flac");

    private static Listen Of(TrackSummary track, DateTimeOffset at) =>
        new(at, track.Artist, track.Title, track.Album, track.RecordingId, TimeSpan.FromMinutes(2));

    [Fact]
    public void CountsOnlyThePeriodByTheClockWhereItWasPlayed()
    {
        var song = Track("Song", "Artist");
        // 00:00 on 1 April at UTC+3 is still March in UTC, but April to the person who listened.
        Listen[] listens = [Of(song, At(3, 1, 0, 3)), Of(song, At(3, 31, 23, -5)), Of(song, At(4, 1, 0, 3))];

        var rewind = Rewind.Build(March, listens, [song], []);

        Assert.Equal(2, rewind.Plays);
        Assert.Equal(TimeSpan.FromMinutes(4), rewind.Listened);
        Assert.Equal(31, rewind.Timeline.Count);
        Assert.Equal((1, 1), (rewind.Timeline[0], rewind.Timeline[30]));
        Assert.Equal((1, 1), (rewind.Hours[0], rewind.Hours[23]));
        // March 1st 2026 is a Sunday, the 31st a Tuesday.
        Assert.Equal((1, 1), (rewind.WeekHours[0], rewind.WeekHours[2 * 24 + 23]));
    }

    [Fact]
    public void AYearIsCountedByMonth()
    {
        var song = Track("Song", "Artist");

        var rewind = Rewind.Build(new(2026), [Of(song, At(1, 5)), Of(song, At(12, 5))], [song], []);

        Assert.Equal([1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1], rewind.Timeline);
    }

    [Fact]
    public void RanksByPlaysThenNameAndKeepsTen()
    {
        var tracks = Enumerable.Range(0, 12).Select(i => Track($"Song {i:00}", "Artist")).ToList();
        var listens = tracks.Select(t => Of(t, At(3, 1))).Append(Of(tracks[11], At(3, 2)));

        var rewind = Rewind.Build(March, listens, tracks, []);

        Assert.Equal(12, rewind.SongCount);
        Assert.Equal(10, rewind.Songs.Count);
        Assert.Equal(["Song 11", "Song 00"], rewind.Songs.Take(2).Select(s => s.Name));
    }

    [Fact]
    public void EachArtistOfASongCounts()
    {
        var song = Track("Song", "A feat. B") with
        {
            Artists = [new CreditedArtist("A", "vocals"), new CreditedArtist("B", "featured")],
        };

        var rewind = Rewind.Build(March, [Of(song, At(3, 1))], [song], []);

        Assert.Equal(["A", "B"], rewind.Artists.Select(a => a.Name));
        Assert.Equal(2, rewind.ArtistCount);
    }

    [Fact]
    public void AListenIsFoundInTheLibraryByItsNamesWhenItsIdIsNot()
    {
        var song = Track("Song", "Artist");
        var moved = Of(song, At(3, 1)) with { RecordingId = Guid.NewGuid() };
        var elsewhere = new Listen(At(3, 2), "ARTIST", "song");

        var rewind = Rewind.Build(March, [moved, elsewhere], [song], []);

        Assert.Equal(new RewindItem("Song", "Artist", 2, null), Assert.Single(rewind.Songs));
    }

    [Fact]
    public void AnAlbumOfSeveralArtistsIsOne()
    {
        TrackSummary[] tracks = [Track("One", "A", "Mix"), Track("Two", "B", "Mix")];
        var album = new AlbumSummary(Guid.NewGuid(), "Mix", "Various", null,
            [.. tracks.Select(t => new AlbumTrack(t, null, null))]);

        var rewind = Rewind.Build(March, tracks.Select(t => Of(t, At(3, 1))), tracks, [album]);

        Assert.Equal(new RewindItem("Mix", "Various", 2, null), Assert.Single(rewind.Albums));
    }

    [Fact]
    public void FindsTheLongestRunOfDays()
    {
        var song = Track("Song", "Artist");
        var listens = new[] { 1, 2, 2, 5, 6, 7, 9 }.Select(day => Of(song, At(3, day)));

        Assert.Equal(3, Rewind.Build(March, listens, [song], []).LongestStreak);
    }

    [Fact]
    public void FindsTheBusiestDayTheMostRepeatedSongAndTheLongestSession()
    {
        var (a, b) = (Track("A", "X"), Track("B", "X"));
        Listen[] listens =
        [
            Of(a, At(3, 1, 10)), Of(a, At(3, 1, 10).AddMinutes(5)), Of(b, At(3, 1, 10).AddMinutes(12)),
            Of(b, At(3, 1, 18)), Of(b, At(3, 2)),
        ];

        var rewind = Rewind.Build(March, listens, [a, b], []);

        Assert.Equal(new RewindDay(new DateOnly(2026, 3, 1), 4), rewind.BusiestDay);
        Assert.Equal(("A", 2), (rewind.Repeat!.Song.Name, rewind.Repeat.Song.Plays));
        Assert.Equal(new RewindSession(At(3, 1, 10), TimeSpan.FromMinutes(14), 3), rewind.LongestSession);
    }

    [Fact]
    public void ComparesWithTheMonthBeforeAndCountsWhatIsNew()
    {
        var (old, fresh) = (Track("Old", "X"), Track("New", "Y"));
        Listen[] listens = [Of(old, At(2, 5)), Of(old, At(3, 5)), Of(fresh, At(3, 6))];

        var rewind = Rewind.Build(March, listens, [old, fresh], []);

        Assert.Equal(new RewindPrevious(1, TimeSpan.FromMinutes(2)), rewind.Previous);
        Assert.Equal((1, 1), (rewind.Discoveries!.SongCount, rewind.Discoveries.ArtistCount));
        Assert.Equal("New", Assert.Single(rewind.Discoveries.Songs).Name);
        Assert.Null(Rewind.Build(new(2026, 2), listens, [old, fresh], []).Discoveries);
    }

    [Fact]
    public void JanuaryComparesWithTheDecemberBefore()
    {
        var song = Track("Song", "Artist");
        var december = Of(song, new DateTimeOffset(2025, 12, 31, 12, 0, 0, TimeSpan.Zero));

        var rewind = Rewind.Build(new(2026, 1), [december, Of(song, At(1, 2))], [song], []);

        Assert.Equal(1, rewind.Previous!.Plays);
    }

    [Theory]
    [InlineData(1, 12, RewindPersonality.RepeatListener)]
    [InlineData(20, 23, RewindPersonality.NightOwl)]
    [InlineData(20, 7, RewindPersonality.EarlyBird)]
    [InlineData(20, 14, RewindPersonality.Loyalist)]
    public void NamesHowSomeoneListened(int songs, int hour, RewindPersonality expected)
    {
        var tracks = Enumerable.Range(0, songs).Select(i => Track($"Song {i}", "Artist")).ToList();
        var listens = Enumerable.Range(0, 20).Select(i => Of(tracks[i % songs], At(3, i + 1, hour)));

        Assert.Equal(expected, Rewind.Build(March, listens, tracks, []).Personality);
    }

    [Fact]
    public void SaysWhenTheTopSongWasPlayed()
    {
        var song = Track("Song", "Artist");
        Listen[] listens = [Of(song, At(3, 9)), Of(song, At(3, 2)), Of(song, At(3, 2))];

        var rewind = Rewind.Build(March, listens, [song], []);

        Assert.Equal(new RewindSpan(new DateOnly(2026, 3, 2), new DateOnly(2026, 3, 9), 2), rewind.TopSongSpan);
        Assert.Equal(2, rewind.DaysPlayed);
    }

    [Fact]
    public void AnEmptyPeriodIsAllZeroes()
    {
        var rewind = Rewind.Build(March, [], [], []);

        Assert.Equal((0, 0, 0, 0), (rewind.Plays, rewind.SongCount, rewind.ArtistCount, rewind.LongestStreak));
        Assert.Empty(rewind.Songs);
    }
}