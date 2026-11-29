using System.Text;

using ATL;

using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

using Shirabe.Core.Metadata;
using Shirabe.Library;
using Shirabe.Library.Model;
using Shirabe.Metadata;

using Xunit;

namespace Shirabe.Tests;

public sealed class ArtistSplittingTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"shirabe-test-{Guid.NewGuid():N}");
    private readonly string _music;
    private readonly string _dbPath;

    public ArtistSplittingTests()
    {
        _music = Path.Combine(_root, "music");
        Directory.CreateDirectory(_music);
        _dbPath = Path.Combine(_root, "db", "library.db");
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        Directory.Delete(_root, recursive: true);
    }

    [Theory]
    [InlineData("A", "A")]
    [InlineData("Simon & Garfunkel", "Simon & Garfunkel")]
    [InlineData("AC/DC", "AC/DC")]
    [InlineData("Earth, Wind & Fire", "Earth, Wind & Fire")]
    [InlineData("A; B", "A; B")]
    [InlineData("A\u001FB", "A|B")]
    [InlineData("A feat. B", "A|+B")]
    [InlineData("A Ft. B & C", "A|+B & C")]
    [InlineData("A (feat. B)", "A|+B")]
    [InlineData("A [ft. B (UK)]", "A|+B (UK)")]
    [InlineData("A feat. B feat. C", "A|+B|+C")]
    [InlineData("A (feat. B) & C", "A (feat. B) & C")]
    [InlineData("A feat. ", "A feat.")]
    [InlineData("Little Feat", "Little Feat")]
    [InlineData("Left. Right", "Left. Right")]
    [InlineData("A\u001Fa", "A")]
    public void A_tag_is_split_only_where_no_name_can_be_cut_in_half(string tag, string expected)
    {
        Assert.Equal(expected, Written(ArtistNames(tag.Trim(), null)));
    }

    [Theory]
    [InlineData("A feat. B & C", "A\u001FB\u001FC", "A|+B|+C")]
    [InlineData("A & B", "A\u001FB", "A|B")]
    [InlineData("A feat. B", "A feat. B", "A|+B")] // one value says nothing the tag does not
    public void The_list_of_artists_names_each_when_it_holds_several(string tag, string list, string expected)
    {
        Assert.Equal(expected, Written(ArtistNames(tag, list)));
    }

    [Fact]
    public async Task A_featured_artist_gets_a_credit_but_no_album_of_their_own()
    {
        Retag("a1.flac", artist: "Artist A", albumArtist: "");
        Retag("a2.flac", artist: "Artist A feat. Artist F", albumArtist: "");
        var library = LocalLibrary.Open(_dbPath);

        await library.ScanFolderAsync(_music, cancellationToken: Ct);

        var featuring = (await library.GetTracksAsync(Ct)).Single(t => t.Title == "Second Song");
        Assert.Equal("Artist A & Artist F", featuring.Artist);
        Assert.Equal(
            [new CreditedArtist("Artist A", "artist"), new CreditedArtist("Artist F", "featured")], featuring.Artists);
        var album = Assert.Single(await library.GetAlbumsAsync(Ct));
        Assert.Equal(("Artist A", 2), (album.Artist, album.Tracks.Count));
    }

    [Fact]
    public async Task A_library_scanned_by_an_older_version_is_split_and_keeps_its_ids()
    {
        Retag("a1.flac", artist: "Artist A feat. Artist F", albumArtist: "Artist A feat. Artist F");
        var library = LocalLibrary.Open(_dbPath);
        await library.ScanFolderAsync(_music, cancellationToken: Ct);
        Guid recordingId, releaseId;

        // Put the library back into what version 2 stored: one artist named after the whole tag.
        await using (var db = OpenDb())
        {
            recordingId = (await db.Recordings.SingleAsync(Ct)).Id;
            releaseId = (await db.Releases.SingleAsync(Ct)).Id;
            var whole = new Artist { Name = "Artist A feat. Artist F" };
            db.Artists.Add(whole);
            db.ArtistCredits.RemoveRange(db.ArtistCredits);
            db.ArtistCredits.Add(new ArtistCredit { ArtistId = whole.Id, RecordingId = recordingId, Role = "artist" });
            db.ArtistCredits.Add(new ArtistCredit
            {
                ArtistId = whole.Id,
                ReleaseId = releaseId,
                Role = "album-artist"
            });
            (await db.MediaSources.SingleAsync(Ct)).ScannerVersion = 2;
            await db.SaveChangesAsync(Ct);
        }

        await library.ScanFolderAsync(_music, cancellationToken: Ct);

        var track = Assert.Single(await library.GetTracksAsync(Ct));
        Assert.Equal((recordingId, "Artist A & Artist F"), (track.RecordingId, track.Artist));
        var album = Assert.Single(await library.GetAlbumsAsync(Ct));
        Assert.Equal((releaseId, "Artist A"), (album.Id, album.Artist));
    }

    [Theory]
    [InlineData((byte)3)]
    [InlineData((byte)4)]
    public async Task A_slash_in_an_id3_artist_survives_reading_and_writing_the_file(byte version)
    {
        var path = Path.Combine(_music, "c1.mp3");
        WriteId3(path, version, "AC/DC");
        var library = LocalLibrary.Open(_dbPath);
        await library.ScanFolderAsync(_music, cancellationToken: Ct);
        var track = Assert.Single(await library.GetTracksAsync(Ct));
        Assert.Equal("AC/DC", track.Artist);

        await library.WriteToFileAsync(track.RecordingId,
            DocumentTemplates.New(track.RecordingId, "canonical", DateTime.UtcNow), DocumentOrigin.Embedded, Ct);

        Assert.True(File.ReadAllBytes(path).AsSpan().IndexOf("AC/DC"u8) >= 0);
    }

    [Fact]
    public async Task A_semicolon_in_a_name_survives_writing_the_file()
    {
        var path = Retag("a1.flac", artist: "A;B", albumArtist: "A;B");
        var library = LocalLibrary.Open(_dbPath);
        await library.ScanFolderAsync(_music, cancellationToken: Ct);
        var track = Assert.Single(await library.GetTracksAsync(Ct));

        await library.WriteToFileAsync(track.RecordingId,
            DocumentTemplates.New(track.RecordingId, "canonical", DateTime.UtcNow), DocumentOrigin.Embedded, Ct);

        Assert.True(File.ReadAllBytes(path).AsSpan().IndexOf("A;B"u8) >= 0);
    }

    private static IReadOnlyList<CreditedArtist> ArtistNames(string? tag, string? list) =>
        Library.ArtistNames.From(tag, list, "artist");

    // "A|+B": names in order, a plus before the featured ones.
    private static string Written(IEnumerable<CreditedArtist> artists) =>
        string.Join('|', artists.Select(a => a.Role == "featured" ? "+" + a.Name : a.Name));

    private string Retag(string fixture, string artist, string albumArtist)
    {
        var path = Path.Combine(_music, fixture);
        File.Copy(Path.Combine(AppContext.BaseDirectory, "Fixtures", fixture), path);
        Settings.DisplayValueSeparator = '\u001F'; // as the app sets it: ";" is then part of a name
        var track = new Track(path) { Artist = artist, AlbumArtist = albumArtist };
        Assert.True(track.Save());
        return path;
    }

    /// <summary>The MP3 fixture with its tag replaced by a hand-written one, so that no tag library has touched it.</summary>
    private static void WriteId3(string path, byte version, string artist)
    {
        var data = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", "c1.mp3"));
        if (data.AsSpan().StartsWith("ID3"u8))
            data = data[(10 + data[6..10].Aggregate(0, (size, b) => size << 7 | b))..];

        static byte[] SyncSafe(int n) =>
            [(byte)(n >> 21 & 127), (byte)(n >> 14 & 127), (byte)(n >> 7 & 127), (byte)(n & 127)];

        // Encoding byte 0 (Latin-1) is valid in both versions; sizes this small read the same either way.
        byte[] payload = [0, .. Encoding.Latin1.GetBytes(artist)];
        byte[] frame = [.. "TPE1"u8, .. SyncSafe(payload.Length), 0, 0, .. payload];
        File.WriteAllBytes(path, [.. "ID3"u8, version, 0, 0, .. SyncSafe(frame.Length), .. frame, .. data]);
    }

    private LibraryDbContext OpenDb() => new(new DbContextOptionsBuilder<LibraryDbContext>()
        .UseSqlite(new SqliteConnectionStringBuilder { DataSource = _dbPath }.ToString()).Options);
}