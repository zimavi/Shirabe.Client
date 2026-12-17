using Shirabe.Client.Services;
using Shirabe.Client.ViewModels;
using Shirabe.Core.Library;

using Xunit;

namespace Shirabe.Tests;

public class MainViewModelTests
{
    private readonly FakeLibrary _library = new();
    private readonly PlayerViewModel _player;
    private readonly SongsViewModel _songs;

    public MainViewModelTests()
    {
        SynchronizationContext.SetSynchronizationContext(null);
        _player = new PlayerViewModel(new FakeAudioPlayer());
        _songs = new SongsViewModel(_library, new FakeScanner(), new FakeFolderPicker(), _player);
    }

    [Fact]
    public void It_starts_on_the_home_page()
    {
        var viewModel = new MainViewModel(_player, _songs, null);

        Assert.IsType<HomeViewModel>(viewModel.CurrentPage);
        Assert.True(viewModel.IsHomeSelected);
        Assert.False(viewModel.IsSongsSelected);
    }

    [Fact]
    public async Task Showing_songs_navigates_there_and_loads_the_library_every_time()
    {
        _library.Tracks = [new TrackSummary(Guid.NewGuid(), "One", null, null, null, "file:///one.flac")];
        var viewModel = new MainViewModel(_player, _songs, null);

        await viewModel.ShowSongsCommand.ExecuteAsync(null);

        Assert.Same(_songs, viewModel.CurrentPage);
        Assert.True(viewModel.IsSongsSelected);
        Assert.False(viewModel.IsHomeSelected);
        Assert.Single(_songs.Tracks);

        viewModel.ShowHomeCommand.Execute(null);
        Assert.True(viewModel.IsHomeSelected);

        await viewModel.ShowSongsCommand.ExecuteAsync(null);
        Assert.Equal(2, _library.LoadCount);
    }

    [Fact]
    public async Task Escape_closes_the_playlist_dialog_before_leaving_the_open_playlist()
    {
        var store = new FakePlaylistStore();
        store.Add("Mix");
        var playlists = new PlaylistsViewModel(store, _player);
        var viewModel = new MainViewModel(_player, _songs, null, playlists: playlists);
        await viewModel.ShowPlaylistsCommand.ExecuteAsync(null);
        Assert.True(viewModel.IsPlaylistsSelected);
        await playlists.OpenCommand.ExecuteAsync(Assert.Single(playlists.Playlists));
        playlists.EditCommand.Execute(null);
        Assert.NotNull(viewModel.Dialog);

        Assert.True(viewModel.GoBack());

        Assert.Null(viewModel.Dialog);
        Assert.True(playlists.IsPlaylistOpen);
        Assert.True(viewModel.GoBack());
        Assert.False(playlists.IsPlaylistOpen);
    }

    [Fact]
    public async Task Going_back_from_an_artist_returns_to_the_playlist_that_led_there()
    {
        var store = new FakePlaylistStore();
        store.Add("Mix");
        var playlists = new PlaylistsViewModel(store, _player);
        var artists = new ArtistsViewModel(_library, _player);
        _library.Artists = [new ArtistSummary("Aria", [], [])];
        var viewModel = new MainViewModel(_player, _songs, null, artists: artists, playlists: playlists);
        await viewModel.ShowPlaylistsCommand.ExecuteAsync(null);
        await playlists.OpenCommand.ExecuteAsync(Assert.Single(playlists.Playlists));

        playlists.ShowArtistCommand.Execute("Aria");
        Assert.Same(artists, viewModel.CurrentPage);
        await artists.BackCommand.ExecuteAsync(null);

        Assert.Same(playlists, viewModel.CurrentPage);
        Assert.Equal("Mix", playlists.OpenSummary?.Name);
    }

    [Fact]
    public async Task Every_song_page_can_add_to_playlists_and_the_open_playlist_shows_it()
    {
        var store = new FakePlaylistStore();
        store.Add("Mix");
        var playlists = new PlaylistsViewModel(store, _player);
        var viewModel = new MainViewModel(_player, _songs, null, playlists: playlists);
        var actions = Assert.IsType<PlaylistActions>(viewModel.PlaylistActions);
        Assert.Same(actions, _songs.PlaylistActions);
        Assert.Same(actions, playlists.PlaylistActions);
        await viewModel.ShowPlaylistsCommand.ExecuteAsync(null);
        await playlists.OpenCommand.ExecuteAsync(Assert.Single(playlists.Playlists));
        var song = new TrackSummary(Guid.NewGuid(), "One", null, null, null, "file:///one.flac");

        await actions.AddCommand.ExecuteAsync(new PlaylistAddition(playlists.OpenSummary!, [song]));

        Assert.Single(playlists.OpenRows);

        actions.NewCommand.Execute(new[] { song });
        Assert.NotNull(viewModel.Dialog);
    }

    [Fact]
    public async Task What_an_import_reports_is_shown_as_a_notification()
    {
        var picker = new FakeFilePicker { OpenResult = "/lists/road.m3u" };
        var playlists = new PlaylistsViewModel(new FakePlaylistStore(), _player, filePicker: picker,
            files: new FakePlaylistFiles());
        var viewModel = new MainViewModel(_player, _songs, null, playlists: playlists);

        await playlists.ImportCommand.ExecuteAsync(null);

        Assert.Equal("road.m3u", Assert.Single(viewModel.Notifications.Items).Title);
    }

    [Fact]
    public async Task The_sidebar_lists_the_playlists_and_opens_one_marking_only_its_entry()
    {
        var store = new FakePlaylistStore();
        await store.CreateAsync("Beta", cancellationToken: TestContext.Current.CancellationToken);
        await store.CreateAsync("Alpha", cancellationToken: TestContext.Current.CancellationToken);
        var playlists = new PlaylistsViewModel(store, _player);
        var viewModel = new MainViewModel(_player, _songs, null, playlists: playlists);
        Assert.Equal(["Alpha", "Beta"], viewModel.SidebarPlaylists.Select(p => p.Name));
        var (alpha, beta) = (viewModel.SidebarPlaylists[0], viewModel.SidebarPlaylists[1]);

        await viewModel.ShowPlaylistCommand.ExecuteAsync(beta);

        Assert.Same(playlists, viewModel.CurrentPage);
        Assert.Equal("Beta", playlists.OpenSummary?.Name);
        Assert.Equal((false, true, false), (alpha.IsSelected, beta.IsSelected, viewModel.IsPlaylistsSelected));

        await viewModel.ShowPlaylistCommand.ExecuteAsync(alpha);
        Assert.Equal((true, false), (alpha.IsSelected, beta.IsSelected));

        await viewModel.ShowSongsCommand.ExecuteAsync(null);
        Assert.Equal((false, false), (alpha.IsSelected, viewModel.IsPlaylistsSelected));

        await viewModel.ShowPlaylistsCommand.ExecuteAsync(null); // still open from before
        Assert.True(alpha.IsSelected);
        await viewModel.ShowPlaylistsCommand.ExecuteAsync(null); // asked again: the grid
        Assert.Equal((false, true), (alpha.IsSelected, viewModel.IsPlaylistsSelected));
    }

    [Fact]
    public async Task The_sidebar_follows_new_renamed_and_deleted_playlists_and_keeps_its_entries_otherwise()
    {
        var ct = TestContext.Current.CancellationToken;
        var store = new FakePlaylistStore();
        var viewModel = new MainViewModel(_player, _songs, null,
            playlists: new PlaylistsViewModel(store, _player));
        Assert.Empty(viewModel.SidebarPlaylists);

        var id = await store.CreateAsync("Mix", cancellationToken: ct);
        var entries = viewModel.SidebarPlaylists;
        await store.AddAsync(id, [Guid.NewGuid()], allowDuplicates: true, ct);
        Assert.Same(entries, viewModel.SidebarPlaylists);

        await store.UpdateAsync(id, "Renamed", null, ct);
        Assert.Equal(["Renamed"], viewModel.SidebarPlaylists.Select(p => p.Name));

        await store.DeleteAsync(id, ct);
        Assert.Empty(viewModel.SidebarPlaylists);
    }

    [Fact]
    public void Showing_settings_navigates_there_and_selects_the_sidebar_entry()
    {
        var viewModel = new MainViewModel(_player, _songs, null);

        viewModel.ShowSettingsCommand.Execute(null);

        Assert.Same(viewModel.Settings, viewModel.CurrentPage);
        Assert.True(viewModel.IsSettingsSelected);
        Assert.False(viewModel.IsHomeSelected);
    }

    [Fact]
    public void Without_a_library_songs_is_unavailable_and_the_reason_is_on_the_home_page()
    {
        var viewModel =
            new MainViewModel(_player, songs: null, startupError: null, libraryNotice: "library is damaged");

        Assert.False(viewModel.HasLibrary);
        Assert.False(viewModel.ShowSongsCommand.CanExecute(null));
        Assert.False(viewModel.ShowPlaylistsCommand.CanExecute(null));
        Assert.Equal("library is damaged", Assert.IsType<HomeViewModel>(viewModel.CurrentPage).Notice);
    }

    [Fact]
    public async Task A_playlist_made_from_the_sidebar_is_shown_once_it_is_saved()
    {
        var playlists = new PlaylistsViewModel(new FakePlaylistStore(), _player);
        var viewModel = new MainViewModel(_player, _songs, null, playlists: playlists);

        viewModel.CreatePlaylistCommand.Execute(null);
        Assert.True(viewModel.IsHomeSelected);
        var dialog = Assert.IsType<PlaylistEditorViewModel>(viewModel.Dialog);
        dialog.Name = "Mix";
        await dialog.SaveCommand.ExecuteAsync(null);

        Assert.Same(playlists, viewModel.CurrentPage);
        Assert.Null(viewModel.Dialog);
    }

    [Fact]
    public void Whats_new_is_a_dialog_that_escape_closes_and_no_releases_open_none()
    {
        var viewModel = new MainViewModel(_player, _songs, null);
        viewModel.ShowChangelog([]);
        Assert.Null(viewModel.Dialog);

        viewModel.ShowChangelog([new ChangelogRelease("1.2.0", [])]);
        var dialog = Assert.IsType<ChangelogViewModel>(viewModel.Dialog);
        Assert.EndsWith("/releases/tag/v1.2.0", dialog.ReleasePage);

        Assert.True(viewModel.GoBack());
        Assert.Null(viewModel.Dialog);
    }

    [Fact]
    public void The_menu_bar_opens_settings_and_about_but_not_from_under_a_dialog()
    {
        var playlists = new PlaylistsViewModel(new FakePlaylistStore(), _player);
        var viewModel = new MainViewModel(_player, _songs, null, playlists: playlists);

        viewModel.ShowFromMenu(about: true);
        Assert.Same(viewModel.Settings, viewModel.CurrentPage);
        Assert.IsType<AboutViewModel>(viewModel.Settings.SelectedPage);

        viewModel.ShowHomeCommand.Execute(null);
        viewModel.CreatePlaylistCommand.Execute(null);
        viewModel.ShowFromMenu(about: false);
        Assert.True(viewModel.IsHomeSelected);
    }
}