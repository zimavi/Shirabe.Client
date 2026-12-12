using Shirabe.Client.Services;
using Shirabe.Client.ViewModels;
using Shirabe.Core.Library;

using Xunit;

namespace Shirabe.Tests;

public class HomeViewModelTests
{
    private readonly FakeLibrary _library = new();
    private readonly PlayRecorderTests.History _history = new();
    private readonly PlayerViewModel _player;
    private readonly HomeViewModel _home;

    public HomeViewModelTests()
    {
        SynchronizationContext.SetSynchronizationContext(null);
        _player = new PlayerViewModel(new FakeAudioPlayer());
        _home = new HomeViewModel(_player, library: _library, history: _history);
    }

    private static TrackSummary Song(string title) =>
        new(Guid.NewGuid(), title, null, null, null, $"file:///{title}.flac");

    private Play PlayOf(TrackSummary song, int minute) => new(Guid.NewGuid(), song.RecordingId,
        new DateTimeOffset(2026, 12, 12, 20, minute, 0, TimeSpan.Zero), default, default, song.Title, null, null, null);

    [Fact]
    public async Task Recently_played_shows_songs_still_in_the_library_newest_first()
    {
        var (one, two, gone) = (Song("one"), Song("two"), Song("gone"));
        _library.Tracks = [one, two];
        await _history.AddAsync(PlayOf(one, 1), TestContext.Current.CancellationToken);
        await _history.AddAsync(PlayOf(gone, 2), TestContext.Current.CancellationToken);
        await _history.AddAsync(PlayOf(two, 3), TestContext.Current.CancellationToken);

        await _home.LoadAsync();

        Assert.Equal([two, one], _home.Recent);
        Assert.False(_home.IsLibraryEmpty);
    }

    [Fact]
    public async Task Continue_plays_the_recent_songs_when_nothing_is_loaded_and_is_off_while_playing()
    {
        var song = Song("one");
        _library.Tracks = [song];
        Assert.False(_home.ContinueCommand.CanExecute(null));
        await _history.AddAsync(PlayOf(song, 1), TestContext.Current.CancellationToken);
        await _home.LoadAsync();
        Assert.True(_home.ContinueCommand.CanExecute(null));

        await _home.ContinueCommand.ExecuteAsync(null);

        Assert.Equal(song, _player.CurrentTrack);
        Assert.False(_home.ContinueCommand.CanExecute(null));
    }

    [Fact]
    public async Task Recently_added_shows_one_card_per_album_and_loose_songs_newest_first()
    {
        static TrackSummary Added(string title, int? day) => Song(title) with
        {
            AddedAt = day is { } d ? new DateTimeOffset(2026, 12, d, 0, 0, 0, TimeSpan.Zero) : null,
        };
        var (first, second, loose, newest, old) =
            (Added("a1", 2), Added("a2", 2), Added("loose", 1), Added("newest", 3), Added("old", null));
        var album = new AlbumSummary(Guid.NewGuid(), "Album", null, null,
            [new AlbumTrack(first, 1, 1), new AlbumTrack(second, 1, 2)]);
        _library.Tracks = [first, second, loose, newest, old];
        _library.Albums = [album];

        await _home.LoadAsync();

        Assert.Equal(["newest", "Album", "loose"], _home.Added.Select(c => c.Title));

        AlbumSummary? opened = null;
        _home.AlbumRequested += (_, a) => opened = a;
        _home.Added[1].Open.Execute(_home.Added[1].Parameter);
        Assert.Equal(album, opened);
        Assert.Null(_player.CurrentTrack); // opening does not play

        _home.Added[2].Open.Execute(_home.Added[2].Parameter);
        Assert.Equal(loose, _player.CurrentTrack);
    }

    [Fact]
    public async Task View_all_holds_everything_added_and_back_from_an_album_returns_to_it()
    {
        var added = new DateTimeOffset(2026, 12, 13, 0, 0, 0, TimeSpan.Zero);
        var inAlbum = Song("in") with { AddedAt = added.AddDays(1) };
        _library.Tracks = [inAlbum, .. Enumerable.Range(0, 30).Select(i => Song($"s{i:00}") with { AddedAt = added })];
        _library.Albums = [new AlbumSummary(Guid.NewGuid(), "Album", null, null, [new AlbumTrack(inAlbum, 1, 1)])];
        var albums = new AlbumsViewModel(_library, _player, new AppSettings());
        var main = new MainViewModel(_player, null, null, albums: albums, home: _home);
        await _home.LoadAsync();

        _home.ShowAllAddedCommand.Execute(null);

        Assert.Equal(31, _home.AddedRows.Sum(r => r.Cards.Count));
        var shown = _home.Added;
        await _home.LoadAsync(); // as when a song starts
        Assert.Same(shown, _home.Added);

        _home.Added[0].Open.Execute(_home.Added[0].Parameter);
        Assert.Same(albums, main.CurrentPage);
        await albums.BackCommand.ExecuteAsync(null);
        Assert.Same(_home, main.CurrentPage);
        Assert.True(_home.ShowsAllAdded);

        Assert.True(main.GoBack()); // Escape
        Assert.False(_home.ShowsAllAdded);
    }

    [Fact]
    public async Task Nothing_dated_hides_recently_added()
    {
        _library.Tracks = [Song("one")];

        await _home.LoadAsync();

        Assert.False(_home.HasAdded);
    }

    [Fact]
    public async Task An_empty_library_offers_a_folder_instead_of_shuffle()
    {
        await _home.LoadAsync();

        Assert.True(_home.IsLibraryEmpty);
        Assert.False(_home.CanShuffle);
        Assert.True(_home.ShowDropHint);
    }
}