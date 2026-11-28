using ATL;

using Microsoft.Data.Sqlite;

using Shirabe.Client.Services;
using Shirabe.Client.ViewModels;
using Shirabe.Core.Library;
using Shirabe.Library;

using Xunit;

namespace Shirabe.Tests;

public sealed class ArtistsPageTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"shirabe-test-{Guid.NewGuid():N}");
    private readonly FakeLibrary _library = new();
    private readonly FakeAudioPlayer _audio = new();
    private readonly PlayerViewModel _player;
    private readonly SongsViewModel _songs;
    private readonly AlbumsViewModel _albums;
    private readonly ArtistsViewModel _artists;
    private readonly MainViewModel _shell;

    public ArtistsPageTests()
    {
        SynchronizationContext.SetSynchronizationContext(null); // run UI-thread hops inline
        _player = new PlayerViewModel(_audio);
        _songs = new SongsViewModel(_library, new FakeScanner(), new FakeFolderPicker(), _player);
        _albums = new AlbumsViewModel(_library, _player, new AppSettings());
        _artists = new ArtistsViewModel(_library, _player);
        _shell = new MainViewModel(_player, _songs, null, albums: _albums, artists: _artists);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public async Task The_library_lists_album_and_featured_artists_with_their_albums_and_other_songs()
    {
        var music = Path.Combine(_root, "music");
        Directory.CreateDirectory(music);
        foreach (var (fixture, artist) in new[] { ("a1.flac", "Artist A"), ("a2.flac", "artist a feat. Artist F") })
        {
            var path = Path.Combine(music, fixture);
            File.Copy(Path.Combine(AppContext.BaseDirectory, "Fixtures", fixture), path);
            var tags = new Track(path) { Artist = artist, AlbumArtist = "" };
            Assert.True(tags.Save());
        }

        var library = LocalLibrary.Open(Path.Combine(_root, "db", "library.db"));
        await library.ScanFolderAsync(music, cancellationToken: Ct);

        var artists = (await library.GetArtistsAsync(Ct)).OrderBy(a => a.Name).ToList();

        Assert.Equal(["Artist A", "Artist F"], artists.Select(a => a.Name), StringComparer.OrdinalIgnoreCase);
        Assert.Equal(2, Assert.Single(artists[0].Albums).Tracks.Count);
        Assert.Empty(artists[0].OtherSongs); // both are on the album
        Assert.Empty(artists[1].Albums);
        Assert.Equal(["Second Song"], artists[1].OtherSongs.Select(t => t.Title));
    }

    [Fact]
    public async Task Artists_are_searched_by_name_and_listed_alphabetically()
    {
        _library.Artists = [Artist("Beta"), Artist("alpha"), Artist("Gamma")];
        await _artists.LoadAsync();
        Assert.Equal(["alpha", "Beta", "Gamma"], _artists.Artists.Select(a => a.Name));

        _artists.SearchText = " MM ";

        Assert.Equal(["Gamma"], _artists.Artists.Select(a => a.Name));
    }

    [Fact]
    public async Task Back_retraces_the_links_that_were_followed_and_ends_where_they_began()
    {
        var album = new AlbumSummary(Guid.NewGuid(), "Album", "A", 2020, []);
        _library.Albums = [album];
        _library.Artists = [Artist("A", album), Artist("B")];
        await _shell.ShowSongsCommand.ExecuteAsync(null);

        _songs.ShowArtistCommand.Execute("a"); // from a song row
        Assert.Equal("A", _artists.OpenArtist?.Name);
        _artists.OpenAlbumCommand.Execute(album);
        Assert.Same(_albums, _shell.CurrentPage);
        _albums.ShowArtistCommand.Execute("B"); // from the album
        Assert.Equal("B", _artists.OpenArtist?.Name);

        Assert.True(_shell.GoBack());
        Assert.Same(_albums, _shell.CurrentPage);
        Assert.Equal(album.Id, _albums.OpenAlbum?.Id);
        await _albums.BackCommand.ExecuteAsync(null);
        Assert.Same(_artists, _shell.CurrentPage);
        Assert.Equal("A", _artists.OpenArtist?.Name);
        Assert.Null(_albums.OpenAlbum); // left behind
        await _artists.BackCommand.ExecuteAsync(null);

        Assert.Same(_songs, _shell.CurrentPage);
        Assert.Null(_artists.OpenArtist);
        Assert.Null(_artists.Return);
    }

    [Fact]
    public async Task The_sidebar_forgets_the_path_so_back_leads_to_the_grid()
    {
        _library.Artists = [Artist("A")];
        await _shell.ShowSongsCommand.ExecuteAsync(null);
        _player.ShowArtistCommand.Execute("A"); // from the player bar
        Assert.Equal("Back", _artists.BackText);

        await _shell.ShowSongsCommand.ExecuteAsync(null);
        await _shell.ShowArtistsCommand.ExecuteAsync(null); // comes back to the open artist

        Assert.Equal("A", _artists.OpenArtist?.Name);
        Assert.Equal("Back to artists", _artists.BackText);
        await _artists.BackCommand.ExecuteAsync(null);
        Assert.Same(_artists, _shell.CurrentPage);
        Assert.False(_artists.IsArtistOpen);
    }

    [Fact]
    public async Task Play_and_shuffle_queue_the_albums_newest_first_then_the_other_songs_each_once()
    {
        TrackSummary Song(string title) => new(Guid.NewGuid(), title, "A", null, null, $"file:///C:/{title}.flac");

        AlbumSummary Album(int year, params TrackSummary[] songs) =>
            new(Guid.NewGuid(), $"{year}", "A", year, [.. songs.Select(s => new AlbumTrack(s, null, null))]);

        var (old, first, second, loose) = (Song("old"), Song("first"), Song("second"), Song("loose"));
        _library.Artists = [new("A", [Album(1999, old, first), Album(2020, first, second)], [loose])];
        await _artists.ShowAsync("A");

        await _artists.PlayCommand.ExecuteAsync(null);

        Assert.Equal(["first", "second", "old", "loose"], _player.QueueItems.Select(q => q.Track.Title));
        Assert.Equal(("first", false), (_player.CurrentTrack?.Title, _player.IsShuffleOn));

        await _artists.ShuffleCommand.ExecuteAsync(null);

        Assert.True(_player.IsShuffleOn);
        Assert.Equal(4, _player.QueueItems.Count);
    }

    [Fact]
    public void The_artists_shortcut_opens_the_page_and_the_numbers_follow_the_sidebar()
    {
        Assert.True(_shell.Run(ShortcutAction.Artists));

        Assert.Same(_artists, _shell.CurrentPage);
        Assert.Equal(["Ctrl+D3", "Ctrl+D4", "Ctrl+D5"],
            new[] { ShortcutAction.Albums, ShortcutAction.Artists, ShortcutAction.Studio }
                .Select(a => Shortcuts.Default(a, mac: false)));
    }

    private static ArtistSummary Artist(string name, params AlbumSummary[] albums) => new(name, albums, []);
}