using System.Net;
using System.Text;

using Microsoft.Data.Sqlite;

using Shirabe.Core.Library;
using Shirabe.Library;

using Xunit;

namespace Shirabe.Tests;

/// <summary>M3U files into and out of <see cref="LocalLibrary"/>, with real files and a real database.</summary>
public class PlaylistFilesTests : IDisposable
{
    // Names that need care in an address or in the file format.
    private const string Plain = "plain.flac";
    private const string Odd = "Ірис 100% #2.flac";
    private const string Hash = "#hash.flac";

    private readonly string _root = Path.Combine(Path.GetTempPath(), $"shirabe-m3u-{Guid.NewGuid():N}");
    private readonly string _music;
    private readonly LocalLibrary _library;
    private readonly Guid _plain;
    private readonly Guid _odd;
    private readonly Guid _hash;
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public PlaylistFilesTests()
    {
        _music = Path.Combine(_root, "music");
        Fixture("a1.flac", Plain);
        Fixture("a2.flac", Path.Combine("sub", Odd));
        Fixture("b1.flac", Hash);
        _library = LocalLibrary.Open(Path.Combine(_root, "db", "library.db"));
        Scan().GetAwaiter().GetResult();
        var tracks = _library.GetTracksAsync(Ct).GetAwaiter().GetResult();
        _plain = tracks.Single(t => t.Title == "First Song").RecordingId;
        _odd = tracks.Single(t => t.Title == "Second Song").RecordingId;
        _hash = tracks.Single(t => t.Title == "Lonely Single").RecordingId;
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools(); // SQLite keeps the file open otherwise
        Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public async Task Relative_absolute_and_address_entries_are_matched_in_order_with_repeats()
    {
        var odd = Path.Combine(_music, "sub", Odd);
        var file = Write(Path.Combine(_music, "list.m3u8"),
            $"sub/{Odd}", Path.Combine(_music, Plain), new Uri(odd).AbsoluteUri, $"sub\\{Odd}", $"./{Hash}",
            $"sub/../{Plain}");

        var result = await _library.ImportAsync(file, cancellationToken: Ct);

        Assert.Empty(result.Skipped);
        Assert.Equal(6, result.Imported);
        var playlist = await Get(result.PlaylistId);
        Assert.Equal("list", playlist.Summary.Name);
        Assert.Equal([_odd, _plain, _odd, _odd, _hash, _plain], playlist.Entries.Select(e => e.Track.RecordingId));
    }

    [Fact]
    public async Task Lines_that_match_no_song_are_skipped_and_reported()
    {
        string[] unknown = ["http://example.com/plain.flac", "nowhere.flac", "C:\\Music\\other.flac", "file://%%%"];
        var file = Write(Path.Combine(_music, "list.m3u"), [.. unknown, Plain]);

        var result = await _library.ImportAsync(file, cancellationToken: Ct);

        Assert.Equal(unknown, result.Skipped);
        Assert.Equal(1, result.Imported);
    }

    [Fact]
    public async Task Nothing_is_created_when_nothing_matches()
    {
        var file = Write(Path.Combine(_music, "list.m3u"), "nowhere.flac");

        var result = await _library.ImportAsync(file, cancellationToken: Ct);

        Assert.Null(result.PlaylistId);
        Assert.Empty(await _library.GetPlaylistsAsync(Ct));
    }

    [Fact]
    public async Task The_name_comes_from_the_file_and_an_existing_playlist_is_never_replaced()
    {
        var existing = await _library.CreateAsync("Road", [_hash], Ct);
        var file = Write(Path.Combine(_music, "list.m3u"), "#PLAYLIST:Road", Plain);

        var result = await _library.ImportAsync(file, cancellationToken: Ct);

        Assert.NotEqual(existing, result.PlaylistId);
        Assert.Equal(["Road", "Road"], (await _library.GetPlaylistsAsync(Ct)).Select(p => p.Name));
        Assert.Equal([_hash], (await Get(existing)).Entries.Select(e => e.Track.RecordingId));
    }

    [Fact]
    public async Task A_latin1_file_with_windows_line_ends_is_read()
    {
        Fixture("cover-a1.flac", "Éclair.flac");
        await Scan();
        var file = Path.Combine(_music, "old.m3u");
        await File.WriteAllBytesAsync(file, Encoding.Latin1.GetBytes("#EXTM3U\r\nÉclair.flac\r\n"), Ct);

        Assert.Equal(1, (await _library.ImportAsync(file, cancellationToken: Ct)).Imported);
    }

    [Fact]
    public async Task A_file_that_is_too_large_is_refused()
    {
        var file = Path.Combine(_music, "huge.m3u");
        await File.WriteAllBytesAsync(file, new byte[16 * 1024 * 1024 + 1], Ct);

        await Assert.ThrowsAsync<InvalidDataException>(() => _library.ImportAsync(file, cancellationToken: Ct));
    }

    [Fact]
    public async Task Export_writes_relative_paths_under_its_folder_and_full_paths_elsewhere()
    {
        var id = await _library.CreateAsync("Road", [_odd, _hash, _odd], Ct);
        var inside = Path.Combine(_music, "inside.m3u8");
        var outside = Path.Combine(_root, "elsewhere", "outside.m3u8");
        Directory.CreateDirectory(Path.GetDirectoryName(outside)!);

        var result = await _library.ExportAsync(id, inside, Ct);
        await _library.ExportAsync(id, outside, Ct);

        Assert.Equal((3, 0), (result.Exported, result.Skipped.Count));
        var relative = Path.Combine("sub", Odd);
        Assert.Equal(["#EXTM3U", "#PLAYLIST:Road"], (await File.ReadAllLinesAsync(inside, Ct)).Take(2));
        Assert.Equal([relative, $"./{Hash}", relative], await Locations(inside));
        Assert.Equal(Path.Combine(_music, "sub", Odd), (await Locations(outside))[0]);
        Assert.Contains("#EXTINF:1,Artist A - Second Song", await File.ReadAllTextAsync(inside, Ct));
    }

    [Fact]
    public async Task An_exported_playlist_imports_as_it_was_unavailable_songs_included()
    {
        var id = await _library.CreateAsync("Road", [_odd, _plain, _hash, _plain], Ct);
        File.Delete(Path.Combine(_music, Plain));
        await Scan();
        var file = Path.Combine(_music, "road.m3u8");

        await _library.ExportAsync(id, file, Ct);
        var result = await _library.ImportAsync(file, cancellationToken: Ct);

        Assert.Empty(result.Skipped);
        var copy = await Get(result.PlaylistId);
        Assert.Equal([_odd, _plain, _hash, _plain], copy.Entries.Select(e => e.Track.RecordingId));
        Assert.Equal([true, false, true, false], copy.Entries.Select(e => e.IsAvailable));
    }

    [Fact]
    public async Task Export_replaces_a_file_and_leaves_nothing_else_behind()
    {
        var id = await _library.CreateAsync("Road", [_plain], Ct);
        var folder = Path.Combine(_root, "out");
        Directory.CreateDirectory(folder);
        var file = Path.Combine(folder, "road.m3u8");
        await File.WriteAllTextAsync(file, "old", Ct);

        await _library.ExportAsync(id, file, Ct);

        Assert.StartsWith("#EXTM3U", await File.ReadAllTextAsync(file, Ct));
        Assert.Equal([file], Directory.GetFiles(folder));
    }

    [Fact]
    public async Task Export_of_a_missing_playlist_or_into_a_missing_folder_writes_nothing()
    {
        var id = await _library.CreateAsync("Road", [_plain], Ct);
        var file = Path.Combine(_root, "no-such-folder", "road.m3u8");

        await Assert.ThrowsAnyAsync<IOException>(() => _library.ExportAsync(id, file, Ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            _library.ExportAsync(Guid.NewGuid(), Path.Combine(_root, "none.m3u8"), Ct));

        Assert.False(File.Exists(Path.Combine(_root, "none.m3u8")));
    }

    [Fact]
    public async Task The_description_and_a_chosen_cover_survive_export_and_import()
    {
        var id = await _library.CreateAsync("Road", [_plain], Ct);
        const string description = "First line\nC:\\new\\n folder";
        await _library.UpdateAsync(id, "Road", description, Ct);
        var picture = Path.Combine(AppContext.BaseDirectory, "Fixtures", "coverA.jpg");
        await _library.SetCoverAsync(id, picture, Ct);
        var file = Path.Combine(_music, "road.m3u8");

        var exported = await _library.ExportAsync(id, file, Ct);
        await _library.DeleteAsync(id, Ct);
        var result = await _library.ImportAsync(file, cancellationToken: Ct);

        Assert.False(exported.CoverLeftOut);
        Assert.Contains("\n#SHIRABE-COVER:data:image/jpeg;base64,", await File.ReadAllTextAsync(file, Ct));
        Assert.Equal(PlaylistCoverProblem.None, result.CoverProblem);
        var copy = (await Get(result.PlaylistId)).Summary;
        Assert.Equal(description, copy.Description);
        Assert.True(copy.HasCustomCover);
        Assert.Equal(await File.ReadAllBytesAsync(picture, Ct), await File.ReadAllBytesAsync(copy.ArtworkPath!, Ct));
    }

    [Fact]
    public async Task The_cover_of_a_song_is_not_written()
    {
        Fixture("cover-a1.flac", "covered.flac");
        await Scan();
        var covered = (await _library.GetTracksAsync(Ct)).Single(t => t.Title == "Covered One");
        var id = await _library.CreateAsync("Road", [covered.RecordingId], Ct);
        var file = Path.Combine(_music, "road.m3u8");

        await _library.ExportAsync(id, file, Ct);

        Assert.DoesNotContain("#SHIRABE-", await File.ReadAllTextAsync(file, Ct));
    }

    [Fact]
    public async Task A_cover_whose_stored_copy_is_gone_is_left_out_and_reported()
    {
        var id = await _library.CreateAsync("Road", [_plain], Ct);
        await _library.SetCoverAsync(id, Path.Combine(AppContext.BaseDirectory, "Fixtures", "coverA.jpg"), Ct);
        File.Delete((await Get(id)).Summary.ArtworkPath!);

        var result = await _library.ExportAsync(id, Path.Combine(_music, "road.m3u8"), Ct);

        Assert.Equal((1, true), (result.Exported, result.CoverLeftOut));
    }

    [Theory]
    [InlineData("data:image/jpeg;base64,not base64!")]
    [InlineData("data:image/jpeg;base64,aGVsbG8=")] // text, not a picture
    [InlineData("data:image/svg+xml,<svg/>")]
    [InlineData("http://example.com/cover.jpg")]
    [InlineData("cover.jpg")]
    public async Task A_cover_that_cannot_be_used_is_reported_and_the_playlist_is_still_made(string cover)
    {
        var file = Write(Path.Combine(_music, "list.m3u"), $"#SHIRABE-COVER:{cover}", Plain);

        var result = await _library.ImportAsync(file, downloadCover: true, Ct);

        Assert.Equal(PlaylistCoverProblem.Unusable, result.CoverProblem);
        Assert.False((await Get(result.PlaylistId)).Summary.HasCustomCover);
    }

    [Fact]
    public async Task A_description_that_is_too_long_is_cut()
    {
        var file = Write(Path.Combine(_music, "list.m3u"),
            "#SHIRABE-DESCRIPTION:" + new string('a', 1999) + "🎵tail", Plain);

        var result = await _library.ImportAsync(file, cancellationToken: Ct);

        Assert.Equal(new string('a', 1999), (await Get(result.PlaylistId)).Summary.Description);
    }

    [Theory]
    [InlineData(true, HttpStatusCode.OK, PlaylistCoverProblem.None, 1)]
    [InlineData(false, HttpStatusCode.OK, PlaylistCoverProblem.DownloadsOff, 0)]
    [InlineData(true, HttpStatusCode.NotFound, PlaylistCoverProblem.DownloadFailed, 1)]
    public async Task A_linked_cover_is_downloaded_only_when_allowed(bool allowed, HttpStatusCode status,
        PlaylistCoverProblem expected, int requests)
    {
        var host = new PictureHost(status);
        var library = LocalLibrary.Open(Path.Combine(_root, "db", "library.db"), host);
        var file = Write(Path.Combine(_music, "list.m3u"), "#SHIRABE-COVER:https://example.com/cover.jpg", Plain);

        var result = await library.ImportAsync(file, allowed, Ct);

        Assert.Equal((expected, requests), (result.CoverProblem, host.Requests));
        Assert.Equal(expected == PlaylistCoverProblem.None, (await Get(result.PlaylistId)).Summary.HasCustomCover);
    }

    [Fact]
    public async Task Nothing_is_downloaded_for_a_file_that_matches_no_song()
    {
        var host = new PictureHost(HttpStatusCode.OK);
        var library = LocalLibrary.Open(Path.Combine(_root, "db", "library.db"), host);
        var file = Write(Path.Combine(_music, "list.m3u"), "#SHIRABE-COVER:https://example.com/cover.jpg",
            "nowhere.flac");

        await library.ImportAsync(file, downloadCover: true, Ct);

        Assert.Equal(0, host.Requests);
    }

    private sealed class PictureHost(HttpStatusCode status) : HttpMessageHandler
    {
        public int Requests { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Requests++;
            var picture = Path.Combine(AppContext.BaseDirectory, "Fixtures", "coverA.jpg");
            return new HttpResponseMessage(status)
            {
                Content = new ByteArrayContent(await File.ReadAllBytesAsync(picture, cancellationToken)),
            };
        }
    }

    private Task Scan() => _library.ScanFolderAsync(_music, cancellationToken: Ct);

    private async Task<PlaylistDetails> Get(Guid? id) => Assert.IsType<PlaylistDetails>(
        await _library.GetPlaylistAsync(Assert.NotNull(id), Ct));

    private static async Task<List<string>> Locations(string file) =>
        [.. (await File.ReadAllLinesAsync(file, Ct)).Where(line => !line.StartsWith('#'))];

    private static string Write(string path, params string[] lines)
    {
        File.WriteAllLines(path, lines);
        return path;
    }

    private void Fixture(string name, string target)
    {
        var destination = Path.Combine(_music, target);
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        File.Copy(Path.Combine(AppContext.BaseDirectory, "Fixtures", name), destination, overwrite: true);
    }
}