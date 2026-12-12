using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

using Shirabe.Core.Library;
using Shirabe.Library;
using Shirabe.Library.Model;

using Xunit;

namespace Shirabe.Tests;

public class LibraryRemoveTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"shirabe-test-{Guid.NewGuid():N}");

    public void Dispose()
    {
        SqliteConnection.ClearAllPools(); // SQLite keeps the file open otherwise
        Directory.Delete(_root, recursive: true);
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