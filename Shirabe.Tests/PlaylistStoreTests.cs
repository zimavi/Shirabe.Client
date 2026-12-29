using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

using Shirabe.Core.Library;
using Shirabe.Core.Playlists;
using Shirabe.Library;

using Xunit;

namespace Shirabe.Tests;

/// <summary>The playlists in <see cref="LocalLibrary"/>, against a real SQLite database.</summary>
public class PlaylistStoreTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"shirabe-playlists-{Guid.NewGuid():N}");
    private readonly string _music;
    private readonly string _dbPath;
    private readonly LocalLibrary _library;
    private readonly Guid _first;
    private readonly Guid _second;
    private readonly Guid _single;
    private int _changes;
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public PlaylistStoreTests()
    {
        _music = Path.Combine(_root, "music");
        Directory.CreateDirectory(_music);
        _dbPath = Path.Combine(_root, "db", "library.db");
        Fixture("a1.flac");
        Fixture("a2.flac");
        Fixture("b1.flac");
        _library = LocalLibrary.Open(_dbPath);
        Scan().GetAwaiter().GetResult();
        var tracks = _library.GetTracksAsync(Ct).GetAwaiter().GetResult();
        _first = tracks.Single(t => t.Title == "First Song").RecordingId;
        _second = tracks.Single(t => t.Title == "Second Song").RecordingId;
        _single = tracks.Single(t => t.Title == "Lonely Single").RecordingId;
        _library.PlaylistsChanged += (_, _) => _changes++;
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools(); // SQLite keeps the file open otherwise
        Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public async Task A_new_playlist_holds_its_songs_in_the_order_given()
    {
        var id = await _library.CreateAsync("  Evening  ", [_second, _first, _second], Ct);

        var playlist = await Get(id);
        Assert.Equal("Evening", playlist.Summary.Name);
        Assert.Equal([_second, _first, _second], Songs(playlist));
        Assert.Equal(3, playlist.Entries.Select(e => e.EntryId).Distinct().Count());
        Assert.All(playlist.Entries, e => Assert.True(e.IsAvailable));
        Assert.Equal(3, playlist.Summary.SongCount);
        Assert.Equal(1.5, playlist.Summary.Duration.TotalSeconds, precision: 1);
        Assert.Equal("Artist A", playlist.Entries[0].Track.Artist);
        Assert.Equal(1, _changes);
    }

    [Fact]
    public async Task A_smart_playlist_is_filled_from_the_library_and_history_each_time_it_is_read()
    {
        var rules = new SmartRules(true,
            [new SmartRuleGroup(true, [new SmartRule(RuleField.PlayCount, RuleOperator.Is, "0")])]);
        var id = await _library.CreateSmartAsync("Unheard", rules, Ct);
        Assert.Equal(3, (await Get(id)).Entries.Count);

        var refills = 0;
        _library.SmartSongsChanged += (_, _) => refills++;
        await _library.AddAsync(new Play(Guid.CreateVersion7(), _first, DateTimeOffset.Now, TimeSpan.FromSeconds(1),
            TimeSpan.FromSeconds(1), "First Song", null, null, null), Ct);

        Assert.Equal(1, refills);
        var playlist = await Get(id);
        Assert.Equal([_single, _second], Songs(playlist));
        Assert.True(playlist.Summary.IsSmart);
        Assert.Equal(rules.ToJson(), playlist.Rules!.ToJson());
        var listed = Assert.Single(await _library.GetPlaylistsAsync(Ct));
        Assert.Equal((2, true), (listed.SongCount, listed.IsSmart));

        await _library.SetRulesAsync(id, rules with { MaxCount = 1 }, Ct);
        Assert.Single((await Get(id)).Entries);
    }

    [Fact]
    public async Task Songs_can_be_pinned_and_excluded_and_taken_back()
    {
        var id = await _library.CreateSmartAsync("All", new SmartRules(true, []), Ct);

        await _library.SetChoiceAsync(id, _second, SongChoice.Pinned, Ct);
        await _library.SetChoiceAsync(id, _first, SongChoice.Excluded, Ct);
        var playlist = await Get(id);
        Assert.Equal([_second, _single], Songs(playlist));
        Assert.Equal([_second], playlist.Pinned);
        Assert.Equal([_first], playlist.Excluded.Select(t => t.RecordingId));

        await _library.SetChoiceAsync(id, _first, SongChoice.None, Ct);
        await _library.SetChoiceAsync(id, _second, SongChoice.Excluded, Ct);
        playlist = await Get(id);
        Assert.Equal([_first, _single], Songs(playlist));
        Assert.Empty(playlist.Pinned);

        // Removing a song from the library takes its choice with it; so does deleting the playlist.
        await _library.RemoveAsync([_second], Ct);
        Assert.Empty((await Get(id)).Excluded);
        await _library.SetChoiceAsync(id, _first, SongChoice.Pinned, Ct);
        await _library.DeleteAsync(id, Ct);
        await _library.RemoveAsync([_first], Ct);
    }

    [Fact]
    public async Task The_songs_of_a_smart_playlist_cannot_be_edited_by_hand_nor_an_ordinary_one_given_rules()
    {
        var smart = await _library.CreateSmartAsync("All", new SmartRules(true, []), Ct);
        var ordinary = await _library.CreateAsync("Mine", [_first], Ct);

        await Assert.ThrowsAsync<InvalidOperationException>(() => _library.AddAsync(smart, [_first], true, Ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() => _library.RemoveEntryAsync(smart, _first, Ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() => _library.MoveEntryAsync(smart, _first, 0, Ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            _library.SetRulesAsync(ordinary, new SmartRules(true, []), Ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            _library.SetChoiceAsync(ordinary, _first, SongChoice.Pinned, Ct));
    }

    [Fact]
    public async Task A_smart_playlist_is_exported_with_the_songs_it_shows_in_their_order()
    {
        var id = await _library.CreateSmartAsync("All", new SmartRules(true, []), Ct);
        await _library.SetChoiceAsync(id, _second, SongChoice.Pinned, Ct);
        await _library.SetChoiceAsync(id, _first, SongChoice.Excluded, Ct);
        var file = Path.Combine(_music, "all.m3u8");

        var export = await _library.ExportAsync(id, file, Ct);

        Assert.Equal((2, 0), (export.Exported, export.Skipped.Count));
        Assert.Equal(["a2.flac", "b1.flac"], M3u.Parse(await File.ReadAllTextAsync(file, Ct)).Entries
            .Select(e => e.Location));
    }

    [Fact]
    public async Task Playlists_are_listed_by_name_and_names_may_repeat()
    {
        await _library.CreateAsync("beta", [_first], Ct);
        await _library.CreateAsync("Alpha", cancellationToken: Ct);
        await _library.CreateAsync("beta", cancellationToken: Ct);

        var playlists = await _library.GetPlaylistsAsync(Ct);

        Assert.Equal(["Alpha", "beta", "beta"], playlists.Select(p => p.Name));
        Assert.Equal([0, 1, 0], playlists.Select(p => p.SongCount));
        Assert.Equal(3, playlists.Select(p => p.Id).Distinct().Count());
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task A_playlist_cannot_have_a_blank_name(string name)
    {
        await Assert.ThrowsAsync<ArgumentException>(() => _library.CreateAsync(name, cancellationToken: Ct));

        var id = await _library.CreateAsync("Kept", cancellationToken: Ct);
        await Assert.ThrowsAsync<ArgumentException>(() => _library.UpdateAsync(id, name, null, Ct));
        Assert.Equal("Kept", (await Get(id)).Summary.Name);
    }

    [Fact]
    public async Task A_song_that_is_not_in_the_library_cannot_be_added()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            _library.CreateAsync("New", [_first, Guid.NewGuid()], Ct));
        Assert.Empty(await _library.GetPlaylistsAsync(Ct));

        var id = await _library.CreateAsync("Kept", cancellationToken: Ct);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            _library.AddAsync(id, [_first, Guid.NewGuid()], allowDuplicates: true, Ct));
        Assert.Empty((await Get(id)).Entries);
    }

    [Fact]
    public async Task Renaming_replaces_the_name_and_the_description()
    {
        var id = await _library.CreateAsync("Old", cancellationToken: Ct);

        await _library.UpdateAsync(id, "New", "  For the train  ", Ct);
        var described = (await Get(id)).Summary;
        await _library.UpdateAsync(id, "New", "  ", Ct);

        Assert.Equal(("New", "For the train"), (described.Name, described.Description));
        Assert.Null((await Get(id)).Summary.Description);
    }

    [Fact]
    public async Task Adding_without_duplicates_leaves_out_and_reports_songs_already_there()
    {
        var id = await _library.CreateAsync("Mix", [_first], Ct);

        var skipped = await _library.AddAsync(id, [_second, _first, _second], allowDuplicates: false, Ct);

        Assert.Equal([_first, _second], skipped);
        Assert.Equal([_first, _second], Songs(await Get(id)));
    }

    [Fact]
    public async Task Adding_with_duplicates_appends_everything()
    {
        var id = await _library.CreateAsync("Mix", [_first], Ct);

        var skipped = await _library.AddAsync(id, [_first, _single], allowDuplicates: true, Ct);

        Assert.Empty(skipped);
        Assert.Equal([_first, _first, _single], Songs(await Get(id)));
    }

    [Fact]
    public async Task Adding_nothing_new_is_not_a_change()
    {
        var id = await _library.CreateAsync("Mix", [_first], Ct);
        _changes = 0;

        await _library.AddAsync(id, [_first], allowDuplicates: false, Ct);

        Assert.Equal(0, _changes);
    }

    [Fact]
    public async Task Removing_an_entry_takes_out_only_that_one_of_two_copies()
    {
        var id = await _library.CreateAsync("Mix", [_first, _second, _first], Ct);
        var entries = (await Get(id)).Entries;

        await _library.RemoveEntryAsync(id, entries[2].EntryId, Ct);
        await _library.RemoveEntryAsync(id, entries[2].EntryId, Ct); // already gone: nothing happens

        Assert.Equal(entries.Take(2).Select(e => e.EntryId), (await Get(id)).Entries.Select(e => e.EntryId));
        Assert.Equal([0, 1], await Positions(id));
    }

    [Theory]
    [InlineData(0, 2, new[] { 1, 2, 0 })]
    [InlineData(2, 0, new[] { 2, 0, 1 })]
    [InlineData(1, 99, new[] { 0, 2, 1 })]
    [InlineData(1, -5, new[] { 1, 0, 2 })]
    [InlineData(1, 1, new[] { 0, 1, 2 })]
    public async Task Moving_an_entry_puts_it_at_the_new_index(int from, int to, int[] expected)
    {
        var id = await _library.CreateAsync("Mix", [_first, _second, _single], Ct);
        var entries = (await Get(id)).Entries;

        await _library.MoveEntryAsync(id, entries[from].EntryId, to, Ct);

        Assert.Equal(expected.Select(i => entries[i].EntryId), (await Get(id)).Entries.Select(e => e.EntryId));
        Assert.Equal([0, 1, 2], await Positions(id));
    }

    [Fact]
    public async Task Moving_an_entry_the_playlist_does_not_have_fails()
    {
        var id = await _library.CreateAsync("Mix", [_first], Ct);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            _library.MoveEntryAsync(id, Guid.NewGuid(), 0, Ct));
    }

    [Fact]
    public async Task Deleting_a_playlist_removes_only_that_one_and_keeps_the_songs()
    {
        var doomed = await _library.CreateAsync("Doomed", [_first], Ct);
        var kept = await _library.CreateAsync("Kept", [_first, _second], Ct);

        await _library.DeleteAsync(doomed, Ct);
        await _library.DeleteAsync(doomed, Ct); // already gone: nothing happens

        Assert.Null(await _library.GetPlaylistAsync(doomed, Ct));
        Assert.Equal([_first, _second], Songs(await Get(kept)));
        Assert.Equal(3, (await _library.GetTracksAsync(Ct)).Count);
        await using var db = OpenDb();
        Assert.Equal(2, await db.PlaylistEntries.CountAsync(Ct));
    }

    [Fact]
    public async Task A_song_whose_file_is_gone_stays_in_the_playlist_as_unavailable_until_it_returns()
    {
        var id = await _library.CreateAsync("Mix", [_first, _second], Ct);
        File.Delete(Path.Combine(_music, "a2.flac"));
        await Scan();

        var without = await Get(id);
        Assert.Equal([_first, _second], Songs(without));
        Assert.Equal([true, false], without.Entries.Select(e => e.IsAvailable));
        Assert.Equal("Second Song", without.Entries[1].Track.Title);
        Assert.EndsWith("/a2.flac", without.Entries[1].Track.MediaUri); // where it was last
        Assert.Equal(2, Assert.Single(await _library.GetPlaylistsAsync(Ct)).SongCount);
        Assert.Equal(2, (await _library.GetTracksAsync(Ct)).Count); // the library still leaves it out

        Fixture("a2.flac");
        await Scan();

        Assert.All((await Get(id)).Entries, e => Assert.True(e.IsAvailable));
    }

    [Fact]
    public async Task A_changed_file_keeps_its_place_in_the_playlist()
    {
        var id = await _library.CreateAsync("Mix", [_first], Ct);
        var entry = Assert.Single((await Get(id)).Entries);

        Fixture("a1-retagged.flac", "a1.flac");
        await Scan();

        var after = Assert.Single((await Get(id)).Entries);
        Assert.Equal((entry.EntryId, _first), (after.EntryId, after.Track.RecordingId));
        Assert.NotEqual(entry.Track.Title, after.Track.Title);
    }

    [Fact]
    public async Task The_cover_is_that_of_the_first_available_song_that_has_one()
    {
        Fixture("cover-a1.flac");
        Fixture("cover-b1.flac");
        await Scan();
        var tracks = (await _library.GetTracksAsync(Ct)).ToDictionary(t => t.Title);
        var one = tracks["Covered One"];
        var three = tracks["Covered Three"];
        var id = await _library.CreateAsync("Mix", [_first, one.RecordingId, three.RecordingId], Ct);

        Assert.Equal(one.ArtworkPath, (await Get(id)).Summary.ArtworkPath);

        File.Delete(Path.Combine(_music, "cover-a1.flac"));
        await Scan();

        Assert.Equal(three.ArtworkPath, Assert.Single(await _library.GetPlaylistsAsync(Ct)).ArtworkPath);
    }

    [Fact]
    public async Task A_chosen_cover_replaces_that_of_the_songs_and_survives_the_original_file()
    {
        Fixture("cover-a1.flac");
        await Scan();
        var covered = (await _library.GetTracksAsync(Ct)).Single(t => t.Title == "Covered One");
        var id = await _library.CreateAsync("Mix", [covered.RecordingId], Ct);
        var picture = Picture("coverA.jpg", "mine.jpg");
        var other = Path.Combine(_root, "other.png"); // the cache goes by the first bytes, whatever follows
        await File.WriteAllBytesAsync(other, [0x89, 0x50, 0x4E, 0x47, 1, 2, 3], Ct);
        _changes = 0;

        await _library.SetCoverAsync(id, picture, Ct);
        File.Delete(picture);
        var chosen = (await Get(id)).Summary;

        Assert.True(chosen.HasCustomCover);
        Assert.True(File.Exists(chosen.ArtworkPath));
        Assert.Equal(1, _changes);

        await _library.SetCoverAsync(id, other, Ct);
        var replaced = Assert.Single(await _library.GetPlaylistsAsync(Ct));
        Assert.Equal(await File.ReadAllBytesAsync(other, Ct), await File.ReadAllBytesAsync(replaced.ArtworkPath!, Ct));

        await _library.SetCoverAsync(id, null, Ct);
        var removed = (await Get(id)).Summary;
        Assert.False(removed.HasCustomCover);
        Assert.Equal(covered.ArtworkPath, removed.ArtworkPath);
    }

    [Theory]
    [InlineData(100)]
    [InlineData(10 * 1024 * 1024 + 1)]
    public async Task A_file_that_is_no_picture_or_too_large_is_refused_and_the_cover_stays(int size)
    {
        var id = await _library.CreateAsync("Mix", cancellationToken: Ct);
        await _library.SetCoverAsync(id, Picture("coverA.jpg", "good.jpg"), Ct);
        var before = (await Get(id)).Summary;
        var bad = Path.Combine(_root, "bad.jpg");
        var bytes = new byte[size];
        if (size > 1000) (bytes[0], bytes[1], bytes[2]) = (0xFF, 0xD8, 0xFF); // looks like a JPEG, but is too large
        await File.WriteAllBytesAsync(bad, bytes, Ct);

        await Assert.ThrowsAsync<InvalidDataException>(() => _library.SetCoverAsync(id, bad, Ct));

        Assert.Equal(before, (await Get(id)).Summary);
    }

    [Fact]
    public async Task A_cover_cannot_be_set_from_a_missing_file_or_on_a_missing_playlist()
    {
        var id = await _library.CreateAsync("Mix", cancellationToken: Ct);

        await Assert.ThrowsAnyAsync<IOException>(() =>
            _library.SetCoverAsync(id, Path.Combine(_root, "nowhere.jpg"), Ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() => _library.SetCoverAsync(Guid.NewGuid(), null, Ct));

        Assert.False((await Get(id)).Summary.HasCustomCover);
    }

    [Fact]
    public async Task A_recording_in_a_playlist_cannot_be_deleted()
    {
        await _library.CreateAsync("Mix", [_first], Ct);
        await using var db = OpenDb();
        await db.MediaSources.Where(s => s.RecordingId == _first).ExecuteDeleteAsync(Ct);

        await Assert.ThrowsAnyAsync<Exception>(() => db.Recordings.Where(r => r.Id == _first).ExecuteDeleteAsync(Ct));
    }

    [Fact]
    public async Task A_library_from_before_playlists_upgrades_keeps_its_songs_and_gets_the_feature()
    {
        var oldPath = Path.Combine(_root, "old", "library.db");
        Directory.CreateDirectory(Path.GetDirectoryName(oldPath)!);
        var recordingId = Guid.CreateVersion7();
        await using (var old = OpenDb(oldPath))
        {
            old.GetService<IMigrator>().Migrate("AddMetadataDocuments"); // the schema before playlists existed
            await old.Database.ExecuteSqlInterpolatedAsync(
                $"INSERT INTO Recordings (Id, Title, Duration, ArtworkFile) VALUES ({recordingId.ToString().ToUpperInvariant()}, 'Old Song', NULL, NULL)",
                Ct);
            await old.Database.ExecuteSqlInterpolatedAsync(
                $"INSERT INTO MediaSources (Id, RecordingId, Uri, SizeBytes, ModifiedUtcTicks, IsMissing, ScannerVersion) VALUES ({Guid.CreateVersion7().ToString().ToUpperInvariant()}, {recordingId.ToString().ToUpperInvariant()}, 'file:///old.flac', 1, 1, 0, 1)",
                Ct);
        }

        var upgraded = LocalLibrary.Open(oldPath);

        Assert.Single(Directory.GetFiles(Path.GetDirectoryName(oldPath)!, "*.bak-*")); // a copy was kept
        Assert.Equal("Old Song", Assert.Single(await upgraded.GetTracksAsync(Ct)).Title);
        var id = await upgraded.CreateAsync("New", [recordingId], Ct);
        var playlist = await upgraded.GetPlaylistAsync(id, Ct);
        Assert.Equal("Old Song", Assert.Single(playlist!.Entries).Track.Title);
    }

    private string Picture(string fixture, string name)
    {
        var path = Path.Combine(_root, name);
        File.Copy(Path.Combine(AppContext.BaseDirectory, "Fixtures", fixture), path);
        return path;
    }

    private Task Scan() => _library.ScanFolderAsync(_music, cancellationToken: Ct);

    private async Task<PlaylistDetails> Get(Guid id) => Assert.IsType<PlaylistDetails>(
        await _library.GetPlaylistAsync(id, Ct));

    private static IEnumerable<Guid> Songs(PlaylistDetails playlist) =>
        playlist.Entries.Select(e => e.Track.RecordingId);

    private async Task<List<int>> Positions(Guid playlistId)
    {
        await using var db = OpenDb();
        return await db.PlaylistEntries.Where(e => e.PlaylistId == playlistId).Select(e => e.Position).Order()
            .ToListAsync(Ct);
    }

    private void Fixture(string name, string? target = null) =>
        File.Copy(Path.Combine(AppContext.BaseDirectory, "Fixtures", name), Path.Combine(_music, target ?? name),
            overwrite: true);

    private LibraryDbContext OpenDb(string? path = null) =>
        new(new DbContextOptionsBuilder<LibraryDbContext>()
            .UseSqlite(new SqliteConnectionStringBuilder { DataSource = path ?? _dbPath }.ToString()).Options);
}