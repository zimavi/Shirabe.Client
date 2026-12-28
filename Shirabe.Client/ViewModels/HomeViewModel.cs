using System.ComponentModel;
using System.Windows.Input;

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

using Shirabe.Client.Localization;
using Shirabe.Core.Library;
using Shirabe.Core.Playback;

namespace Shirabe.Client.ViewModels;

/// <summary>A cover tile of the start page: what it shows and what pressing it does.</summary>
public sealed record HomeCard(
    string Title, string? Artist, string? ArtworkPath, object Parameter, ICommand Open, ICommand Play);

/// <summary>One row of the grid of everything added.</summary>
public sealed record HomeRow(IReadOnlyList<HomeCard> Cards);

/// <summary>
/// The landing page: carry on listening, what was played and added lately, and the playlists. Everything but the player is null
/// when the library could not be opened.
/// </summary>
public partial class HomeViewModel : ViewModelBase
{
    private const int RecentKept = 24; // more than a wide window shows: songs since removed drop out
    private const int PlaylistsShown = 3;

    private readonly ILibrary? _library;
    private readonly IPlayHistory? _history;
    private readonly PlaylistsViewModel? _playlistsPage;
    private IReadOnlyList<TrackSummary> _addedSongs = []; // the added songs that are in no album, newest first

    /// <param name="notice">Something the user should know, e.g. that the music library could not be opened.</param>
    public HomeViewModel(PlayerViewModel? player = null, string? notice = null, ILibrary? library = null,
        IPlayHistory? history = null, PlaylistsViewModel? playlists = null)
    {
        Player = player;
        Notice = notice;
        _library = library;
        _history = history;
        _playlistsPage = playlists;
        if (player is not null) player.PropertyChanged += OnPlayerChanged;
    }

    public PlayerViewModel? Player { get; }

    public string? Notice { get; }

    public bool HasLibrary => _library is not null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShownRecent), nameof(HasRecent))]
    [NotifyCanExecuteChangedFor(nameof(ContinueCommand))]
    public partial IReadOnlyList<TrackSummary> Recent { get; private set; } = [];

    /// <summary>One row of <see cref="Recent"/>: as many as fit.</summary>
    public IReadOnlyList<HomeCard> ShownRecent =>
    [
        .. Recent.Take(Columns).Select(t =>
            new HomeCard(t.Title, t.Artist, t.ArtworkPath, t, PlayRecentCommand, PlayRecentCommand))
    ];

    public bool HasRecent => Recent.Count > 0;

    /// <summary>Something was listened to, so there is a recap to open.</summary>
    [ObservableProperty]
    public partial bool HasHistory { get; private set; }

    /// <summary>The albums, and the songs in no album, added to the library last; newest first.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShownAdded), nameof(HasAdded), nameof(AddedRows))]
    public partial IReadOnlyList<HomeCard> Added { get; private set; } = [];

    /// <summary>One row of <see cref="Added"/>.</summary>
    public IReadOnlyList<HomeCard> ShownAdded => [.. Added.Take(Columns)];

    public bool HasAdded => Added.Count > 0;

    /// <summary>The page shows all of <see cref="Added"/> instead of the start page.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AddedRows))]
    public partial bool ShowsAllAdded { get; set; }

    /// <summary>All of <see cref="Added"/> in rows, so that only those in sight are built.</summary>
    public IReadOnlyList<HomeRow> AddedRows =>
        ShowsAllAdded ? [.. Added.Chunk(Columns).Select(cards => new HomeRow(cards))] : [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPlaylists))]
    public partial IReadOnlyList<PlaylistSummary> Playlists { get; private set; } = [];

    public bool HasPlaylists => Playlists.Count > 0;

    /// <summary>The library has no song yet: the page offers to add a folder instead of playing.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanShuffle), nameof(ShowDropHint))]
    public partial bool IsLibraryEmpty { get; private set; }

    public bool CanShuffle => HasLibrary && !IsLibraryEmpty;

    public bool ShowDropHint => !HasLibrary || IsLibraryEmpty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShownRecent), nameof(ShownAdded), nameof(AddedRows))]
    public partial int Columns { get; private set; } = 5;

    [ObservableProperty]
    public partial double CoverSize { get; private set; } = CoverGrid.MinCover;

    /// <summary>Fewer in a narrow window, so that the names stay readable.</summary>
    [ObservableProperty]
    public partial int PlaylistColumns { get; private set; } = PlaylistsShown;

    [ObservableProperty]
    public partial string? ErrorMessage { get; private set; }

    public event EventHandler<PlaylistSummary>? PlaylistRequested;

    public event EventHandler<AlbumSummary>? AlbumRequested;

    public event EventHandler? AddFolderRequested;

    public event EventHandler? RewindRequested;

    public void FitGrid(double width)
    {
        (Columns, CoverSize) = CoverGrid.Fit(width);
        PlaylistColumns = Math.Clamp((int)(width / 260), 1, PlaylistsShown);
    }

    // shortcut: reads the whole library each time, twice once something has a date, also on a song change while the
    // page shows; query only what is shown when a large library makes that noticeable
    public async Task LoadAsync()
    {
        if (_library is null) return;

        try
        {
            var tracks = await _library.GetTracksAsync();
            IsLibraryEmpty = tracks.Count == 0;

            var ids = _history is null ? [] : await _history.GetRecentlyPlayedAsync(RecentKept);
            HasHistory = ids.Count > 0;
            var byId = tracks.DistinctBy(t => t.RecordingId).ToDictionary(t => t.RecordingId);
            Recent = [.. ids.Where(byId.ContainsKey).Select(id => byId[id])];

            // Not under an open grid: a song starting would rebuild it and lose the place scrolled to.
            if (!ShowsAllAdded) await LoadAddedAsync(tracks);

            Playlists = _playlistsPage is null
                ? []
                : [.. (await _playlistsPage.Store.GetPlaylistsAsync()).Take(PlaylistsShown)];
            ErrorMessage = null;
        }
        catch (Exception ex)
        {
            ErrorMessage = Loc.Get("Songs_LoadFailed", ex.Message);
        }
    }

    // One card per album, so that one big folder does not fill the row.
    private async Task LoadAddedAsync(IReadOnlyList<TrackSummary> tracks)
    {
        if (!tracks.Any(t => t.AddedAt is not null))
        {
            (_addedSongs, Added) = ([], []);
            return;
        }

        var albums = await _library!.GetAlbumsAsync();
        var inAlbum = albums.SelectMany(a => a.Tracks).Select(t => t.Track.RecordingId).ToHashSet();
        var byTitle = StringComparer.CurrentCultureIgnoreCase;
        _addedSongs =
        [
            .. tracks.Where(t => t.AddedAt is not null && !inAlbum.Contains(t.RecordingId))
                .DistinctBy(t => t.RecordingId)
                .OrderByDescending(t => t.AddedAt).ThenBy(t => t.Title, byTitle)
        ];

        var cards = albums.Where(a => a.AddedAt is not null)
            .Select(a => (At: a.AddedAt, Card: new HomeCard(
                a.Title, a.Artist, a.ArtworkPath, a, OpenAlbumCommand, PlayAlbumCommand)))
            .Concat(_addedSongs.Select(t => (At: t.AddedAt, Card: new HomeCard(
                t.Title, t.Artist, t.ArtworkPath, t, PlayAddedCommand, PlayAddedCommand))));
        Added = [.. cards.OrderByDescending(c => c.At).ThenBy(c => c.Card.Title, byTitle).Select(c => c.Card)];
    }

    private void OnPlayerChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(PlayerViewModel.IsPlaying) or nameof(PlayerViewModel.CurrentTrack))
            ContinueCommand.NotifyCanExecuteChanged();
    }

    private bool CanContinue() => Player is { IsPlaying: false } && (Player.CurrentTrack is not null || HasRecent);

    /// <summary>Plays on where the last session stopped; with nothing loaded, the songs played lately.</summary>
    [RelayCommand(CanExecute = nameof(CanContinue))]
    private async Task ContinueAsync()
    {
        if (Player!.CurrentTrack is null) await Player.PlayTracksAsync(Recent, 0);
        else if (Player.State != PlaybackState.Playing) Player.TogglePlayPauseCommand.Execute(null);
    }

    [RelayCommand]
    private async Task ShuffleAsync()
    {
        if (_library is null || Player is null) return;

        await Player.PlayAllAsync(await _library.GetTracksAsync(), true);
    }

    [RelayCommand]
    private async Task PlayRecentAsync(TrackSummary? track)
    {
        if (track is null || Player is null) return;

        var index = Recent.ToList().IndexOf(track);
        if (index >= 0) await Player.PlayTracksAsync(Recent, index);
    }

    [RelayCommand]
    private async Task PlayAddedAsync(TrackSummary? track)
    {
        if (track is null || Player is null) return;

        var index = _addedSongs.ToList().IndexOf(track);
        if (index >= 0) await Player.PlayTracksAsync(_addedSongs, index);
    }

    [RelayCommand]
    private void OpenAlbum(AlbumSummary? album)
    {
        if (album is not null) AlbumRequested?.Invoke(this, album);
    }

    [RelayCommand]
    private async Task PlayAlbumAsync(AlbumSummary? album)
    {
        if (album is not null && Player is not null)
            await Player.PlayAllAsync([.. album.Tracks.Select(t => t.Track)], false);
    }

    [RelayCommand]
    private void ShowAllAdded() => ShowsAllAdded = true;

    [RelayCommand]
    private void HideAllAdded() => ShowsAllAdded = false;

    [RelayCommand]
    private async Task PlayPlaylistAsync(PlaylistSummary? playlist)
    {
        if (_playlistsPage is not null) await _playlistsPage.PlayCommand.ExecuteAsync(playlist);
    }

    [RelayCommand]
    private void OpenPlaylist(PlaylistSummary? playlist)
    {
        if (playlist is not null) PlaylistRequested?.Invoke(this, playlist);
    }

    [RelayCommand]
    private void AddFolder() => AddFolderRequested?.Invoke(this, EventArgs.Empty);

    [RelayCommand]
    private void OpenRewind() => RewindRequested?.Invoke(this, EventArgs.Empty);
}