using System.ComponentModel;

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

using Shirabe.Client.Localization;
using Shirabe.Core.Library;
using Shirabe.Core.Playback;

namespace Shirabe.Client.ViewModels;

/// <summary>
/// The landing page: carry on listening, what was played lately, and the playlists. Everything but the player is null
/// when the library could not be opened.
/// </summary>
public partial class HomeViewModel : ViewModelBase
{
    private const int RecentKept = 24; // more than a wide window shows: songs since removed drop out
    private const int PlaylistsShown = 3;

    private readonly ILibrary? _library;
    private readonly IPlayHistory? _history;
    private readonly PlaylistsViewModel? _playlistsPage;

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
    public IReadOnlyList<TrackSummary> ShownRecent => [.. Recent.Take(Columns)];

    public bool HasRecent => Recent.Count > 0;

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
    [NotifyPropertyChangedFor(nameof(ShownRecent))]
    public partial int Columns { get; private set; } = 5;

    [ObservableProperty]
    public partial double CoverSize { get; private set; } = CoverGrid.MinCover;

    /// <summary>Fewer in a narrow window, so that the names stay readable.</summary>
    [ObservableProperty]
    public partial int PlaylistColumns { get; private set; } = PlaylistsShown;

    [ObservableProperty]
    public partial string? ErrorMessage { get; private set; }

    public event EventHandler<PlaylistSummary>? PlaylistRequested;

    public event EventHandler? AddFolderRequested;

    public void FitGrid(double width)
    {
        (Columns, CoverSize) = CoverGrid.Fit(width);
        PlaylistColumns = Math.Clamp((int)(width / 260), 1, PlaylistsShown);
    }

    // shortcut: reads the whole library each time, also on a song change while the page shows; query only the recent
    // songs when a large library makes that noticeable
    public async Task LoadAsync()
    {
        if (_library is null) return;

        try
        {
            var tracks = await _library.GetTracksAsync();
            IsLibraryEmpty = tracks.Count == 0;

            var ids = _history is null ? [] : await _history.GetRecentlyPlayedAsync(RecentKept);
            var byId = tracks.DistinctBy(t => t.RecordingId).ToDictionary(t => t.RecordingId);
            Recent = [.. ids.Where(byId.ContainsKey).Select(id => byId[id])];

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
}