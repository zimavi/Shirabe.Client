using System.Text;

using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

using Shirabe.Core.Library;
using Shirabe.Library;

using Xunit;

namespace Shirabe.Tests;

public class PlayHistoryTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"shirabe-test-{Guid.NewGuid():N}");
    private readonly string _dbPath;

    public PlayHistoryTests()
    {
        Directory.CreateDirectory(Path.Combine(_root, "music"));
        _dbPath = Path.Combine(_root, "db", "library.db");
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools(); // SQLite keeps the file open otherwise
        Directory.Delete(_root, recursive: true);
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private async Task<(LocalLibrary Library, Guid RecordingId)> OpenAsync()
    {
        TestAudio.WriteWav(Path.Combine(_root, "music", "song.wav"), 1);
        var library = LocalLibrary.Open(_dbPath);
        await library.ScanFolderAsync(Path.Combine(_root, "music"), cancellationToken: Token);
        return (library, Assert.Single(await library.GetTracksAsync(Token)).RecordingId);
    }

    private static Play PlayOf(Guid? recordingId, DateTimeOffset startedAt, string title = "Song") =>
        new(Guid.CreateVersion7(), recordingId, startedAt, TimeSpan.FromSeconds(80), TimeSpan.FromSeconds(100),
            title, "Artist", "Album", TimeSpan.FromSeconds(200));

    private static readonly DateTimeOffset Evening = new(2026, 12, 12, 23, 30, 0, TimeSpan.FromHours(2));

    [Fact]
    public async Task Recently_played_lists_each_song_once_newest_first()
    {
        TestAudio.WriteWav(Path.Combine(_root, "music", "other.wav"), 1);
        TestAudio.WriteWav(Path.Combine(_root, "music", "song.wav"), 1);
        var library = LocalLibrary.Open(_dbPath);
        await library.ScanFolderAsync(Path.Combine(_root, "music"), cancellationToken: Token);
        var ids = (await library.GetTracksAsync(Token)).Select(t => t.RecordingId).ToList();

        await library.AddAsync(PlayOf(ids[0], Evening.AddDays(-2)), Token);
        await library.AddAsync(PlayOf(ids[1], Evening.AddDays(-1)), Token);
        await library.AddAsync(PlayOf(ids[0], Evening), Token);

        Assert.Equal([ids[0], ids[1]], await library.GetRecentlyPlayedAsync(10, Token));
        Assert.Equal([ids[0]], await library.GetRecentlyPlayedAsync(1, Token));
    }

    [Fact]
    public async Task Plays_are_stored_updated_and_listed_from_a_date_oldest_first()
    {
        var (library, id) = await OpenAsync();
        var later = PlayOf(id, Evening);
        var earlier = PlayOf(id, Evening.AddDays(-1).ToOffset(TimeSpan.FromHours(-5)));
        await library.AddAsync(later, Token);
        await library.AddAsync(earlier, Token);

        await library.UpdateAsync(later.Id, TimeSpan.FromSeconds(150), TimeSpan.FromSeconds(190), Token);

        var plays = await LocalLibrary.Open(_dbPath).GetPlaysAsync(DateTimeOffset.MinValue, Token);
        Assert.Equal(
            [earlier, later with { Listened = TimeSpan.FromSeconds(150), Heard = TimeSpan.FromSeconds(190) }], plays);
        Assert.Equal(TimeSpan.FromHours(-5), plays[0].StartedAt.Offset); // equality ignores the offset
        Assert.Equal(later.Id, Assert.Single(await library.GetPlaysAsync(Evening, Token)).Id);
    }

    [Fact]
    public async Task A_song_outside_the_library_is_not_stored()
    {
        var (library, _) = await OpenAsync();

        await library.AddAsync(PlayOf(Guid.NewGuid(), Evening), Token);

        Assert.Empty(await library.GetPlaysAsync(DateTimeOffset.MinValue, Token));
    }

    [Fact]
    public async Task A_song_from_a_room_is_stored_but_cannot_be_played_again()
    {
        var (library, id) = await OpenAsync();
        await library.AddAsync(PlayOf(id, Evening.AddDays(-1)), Token);
        var sent = PlayOf(null, Evening, "Sent");

        await library.AddAsync(sent, Token);

        Assert.Equal(sent, (await library.GetPlaysAsync(Evening, Token)).Single());
        Assert.Equal([id], await library.GetRecentlyPlayedAsync(10, Token));
        await library.PreviewAsync(null, Token); // the counts behind smart playlists
    }

    // The column became optional by rebuilding the table: what was in it must come through.
    [Fact]
    public async Task Upgrading_keeps_the_history()
    {
        var recording = Guid.CreateVersion7().ToString().ToUpperInvariant();
        var play = Guid.CreateVersion7().ToString().ToUpperInvariant();
        Directory.CreateDirectory(Path.GetDirectoryName(_dbPath)!);
        var options = new DbContextOptionsBuilder<LibraryDbContext>().UseSqlite($"Data Source={_dbPath}").Options;
        await using (var old = new LibraryDbContext(options))
        {
            old.GetService<IMigrator>().Migrate("AddSmartPlaylists");
            await old.Database.ExecuteSqlInterpolatedAsync(
                $"INSERT INTO Recordings (Id, Title) VALUES ({recording}, 'Song')", Token);
            await old.Database.ExecuteSqlInterpolatedAsync(
                $"INSERT INTO Plays (Id, RecordingId, StartedUtcTicks, UtcOffsetMinutes, ListenedMs, HeardMs, Title) VALUES ({play}, {recording}, {Evening.UtcTicks}, 0, 1000, 2000, 'Song')",
                Token);
        }

        var kept = Assert.Single(await LocalLibrary.Open(_dbPath).GetPlaysAsync(DateTimeOffset.MinValue, Token));

        Assert.Equal((Guid.Parse(recording), "Song", TimeSpan.FromSeconds(2)), (kept.RecordingId, kept.Title, kept.Heard));
    }

    [Fact]
    public async Task Clearing_leaves_nothing_readable_in_the_database_or_its_copies()
    {
        var (library, id) = await OpenAsync();
        const string secret = "heard-only-by-the-history";
        var play = PlayOf(id, Evening, secret);
        await library.AddAsync(play, Token);

        SqliteConnection.ClearAllPools(); // everything into the one file, as when the app closes
        var copy = _dbPath + ".bak-20260101000000";
        File.Copy(_dbPath, copy);
        Assert.True(Contains(copy, secret));

        await library.ClearAsync(Token);
        await library.UpdateAsync(play.Id, play.Listened, play.Heard, Token); // the song is still playing

        Assert.Empty(await library.GetPlaysAsync(DateTimeOffset.MinValue, Token));
        Assert.Single(await library.GetTracksAsync(Token));
        SqliteConnection.ClearAllPools();
        Assert.All(Directory.GetFiles(Path.GetDirectoryName(_dbPath)!), file => Assert.False(Contains(file, secret)));
    }

    [Fact]
    public async Task A_damaged_copy_is_reported_and_the_others_are_still_cleared()
    {
        var (library, id) = await OpenAsync();
        const string secret = "heard-only-by-the-history";
        await library.AddAsync(PlayOf(id, Evening, secret), Token);
        SqliteConnection.ClearAllPools();
        await File.WriteAllTextAsync(_dbPath + ".bak-20250101000000", new string('x', 4096), Token); // listed first
        var copy = _dbPath + ".bak-20260101000000";
        File.Copy(_dbPath, copy);

        await Assert.ThrowsAsync<SqliteException>(() => library.ClearAsync(Token));

        Assert.False(Contains(copy, secret));
        Assert.Empty(await library.GetPlaysAsync(DateTimeOffset.MinValue, Token));
    }

    private static bool Contains(string path, string text) =>
        File.ReadAllBytes(path).AsSpan().IndexOf(Encoding.UTF8.GetBytes(text)) >= 0;
}