using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

using Shirabe.Client.ViewModels;
using Shirabe.Core.Library;
using Shirabe.Library;
using Shirabe.Library.Model;

using Xunit;

namespace Shirabe.Tests;

public class LibraryImportTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"shirabe-test-{Guid.NewGuid():N}");

    public void Dispose()
    {
        SqliteConnection.ClearAllPools(); // SQLite keeps the file open otherwise
        Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public async Task Adding_files_takes_only_those_and_leaves_the_rest_alone()
    {
        var token = TestContext.Current.CancellationToken;
        var music = Path.Combine(_root, "music");
        Directory.CreateDirectory(music);
        var one = Path.Combine(music, "one.wav");
        var two = Path.Combine(music, "two.wav");
        TestAudio.WriteWav(one, 1);
        TestAudio.WriteWav(two, 1);
        File.WriteAllText(Path.Combine(music, "notes.txt"), "not music");
        var library = LocalLibrary.Open(Path.Combine(_root, "db", "library.db"));

        Assert.Equal(1, (await library.AddFilesAsync([one, one, Path.Combine(music, "notes.txt")],
            cancellationToken: token)).Added);
        var second = await library.AddFilesAsync([two], cancellationToken: token);

        Assert.Equal((1, 0), (second.Added, second.MarkedMissing));
        Assert.Equal(["one", "two"], (await library.GetTracksAsync(token)).Select(t => t.Title));
        Assert.Equal(2, (await library.ScanFolderAsync(music, cancellationToken: token)).Unchanged);
    }

    [Fact]
    public async Task Scanned_folders_are_remembered_and_forgetting_one_keeps_its_songs()
    {
        var token = TestContext.Current.CancellationToken;
        var music = Path.Combine(_root, "music");
        Directory.CreateDirectory(music);
        TestAudio.WriteWav(Path.Combine(music, "one.wav"), 1);
        var library = LocalLibrary.Open(Path.Combine(_root, "db", "library.db"));

        await library.ScanFolderAsync(music + Path.DirectorySeparatorChar, cancellationToken: token);
        await library.ScanFolderAsync(music, cancellationToken: token);
        Assert.Equal([music], await library.GetFoldersAsync(token));

        // A folder that is not there (an unplugged drive) says so, and nothing is taken for missing.
        var away = Path.Combine(_root, "away");
        Directory.Move(music, away);
        await Assert.ThrowsAsync<DirectoryNotFoundException>(
            () => library.ScanFolderAsync(music, cancellationToken: token));
        Assert.Single(await library.GetTracksAsync(token));

        await library.ForgetFolderAsync(music, token);
        Assert.Empty(await library.GetFoldersAsync(token));
        Assert.Single(await library.GetTracksAsync(token));
    }

    // The page finds what was dropped by address, and the library writes the addresses: they have to agree.
    [Fact]
    public async Task A_dropped_folder_and_file_are_found_again_and_played()
    {
        SynchronizationContext.SetSynchronizationContext(null); // run UI-thread hops inline
        var folder = Path.Combine(_root, "My #1 album 調べ");
        var file = Path.Combine(_root, "100% single.wav");
        Directory.CreateDirectory(folder);
        TestAudio.WriteWav(Path.Combine(folder, "02 b.wav"), 1);
        TestAudio.WriteWav(Path.Combine(folder, "01 a.wav"), 1);
        TestAudio.WriteWav(file, 1);
        var library = LocalLibrary.Open(Path.Combine(_root, "db", "library.db"));
        var player = new PlayerViewModel(new FakeAudioPlayer());
        var songs = new SongsViewModel(library, library, new FakeFolderPicker(), player);

        await songs.DropAsync([folder + Path.DirectorySeparatorChar, file]);

        Assert.Equal(["01 a", "02 b", "100% single"], player.QueueItems.Select(i => i.Track.Title));
    }

    [Fact]
    public async Task A_song_keeps_the_time_it_was_added_and_songs_added_together_share_it()
    {
        var token = TestContext.Current.CancellationToken;
        var music = Path.Combine(_root, "music");
        Directory.CreateDirectory(music);
        var one = Path.Combine(music, "one.wav");
        TestAudio.WriteWav(one, 1);
        TestAudio.WriteWav(Path.Combine(music, "two.wav"), 1);
        var database = Path.Combine(_root, "db", "library.db");
        var library = LocalLibrary.Open(database);

        var before = DateTimeOffset.UtcNow;
        await library.ScanFolderAsync(music, cancellationToken: token);
        var added = (await library.GetTracksAsync(token)).Select(t => t.AddedAt).ToList();
        Assert.Equal(added[0], added[1]);
        Assert.InRange(added[0]!.Value, before, DateTimeOffset.UtcNow);

        TestAudio.WriteWav(one, 2); // changed, so it is read again
        Assert.Equal(1, (await library.ScanFolderAsync(music, cancellationToken: token)).Updated);
        Assert.All(await library.GetTracksAsync(token), t => Assert.Equal(added[0], t.AddedAt));

        // Songs from before the time was stored have none.
        var options = new DbContextOptionsBuilder<LibraryDbContext>().UseSqlite($"Data Source={database}").Options;
        await using (var db = new LibraryDbContext(options))
            await db.Recordings.ExecuteUpdateAsync(s => s.SetProperty(r => r.AddedUtcTicks, (long?)null), token);
        Assert.All(await library.GetTracksAsync(token), t => Assert.Null(t.AddedAt));
    }

    [Fact]
    public async Task Removing_a_song_erases_what_hangs_off_it_and_keeps_the_file()
    {
        var token = TestContext.Current.CancellationToken;
        var music = Path.Combine(_root, "music");
        Directory.CreateDirectory(music);
        TestAudio.WriteWav(Path.Combine(music, "keep.wav"), 1);
        TestAudio.WriteWav(Path.Combine(music, "remove.wav"), 1);
        var database = Path.Combine(_root, "db", "library.db");
        var library = LocalLibrary.Open(database);
        await library.ScanFolderAsync(music, cancellationToken: token);
        var tracks = await library.GetTracksAsync(token);
        var keep = tracks.Single(t => t.Title == "keep").RecordingId;
        var remove = tracks.Single(t => t.Title == "remove").RecordingId;

        var playlist = await library.CreateAsync("Mix", [remove, keep], token);
        await library.AddAsync(new Play(Guid.CreateVersion7(), remove, DateTimeOffset.UtcNow, TimeSpan.FromSeconds(1),
            TimeSpan.FromSeconds(1), "remove", null, null, null), token);
        var options = new DbContextOptionsBuilder<LibraryDbContext>().UseSqlite($"Data Source={database}").Options;
        await using (var db = new LibraryDbContext(options))
        {
            db.MetadataEntries.Add(new MetadataEntry
            {
                RecordingId = remove,
                Layer = MetadataLayers.Personal,
                Key = "local:mood",
                ValueJson = "\"calm\"",
            });
            await db.SaveChangesAsync(token);
        }

        var changes = 0;
        library.PlaylistsChanged += (_, _) => changes++;
        await library.RemoveAsync([remove], token);

        Assert.Equal(keep, Assert.Single(await library.GetTracksAsync(token)).RecordingId);
        Assert.Equal(1, changes);
        await using (var db = new LibraryDbContext(options))
        {
            var entry = await db.PlaylistEntries.SingleAsync(e => e.PlaylistId == playlist, token);
            Assert.Equal((keep, 0), (entry.RecordingId, entry.Position));
            Assert.Empty(db.Plays);
            Assert.Empty(db.MetadataEntries);
        }

        Assert.True(File.Exists(Path.Combine(music, "remove.wav")));
        Assert.Equal(1, (await library.ScanFolderAsync(music, cancellationToken: token)).Added);
    }
}