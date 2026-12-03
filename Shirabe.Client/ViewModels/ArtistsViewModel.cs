using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

using Shirabe.Client.Localization;
using Shirabe.Core.Library;

namespace Shirabe.Client.ViewModels;

/// <summary>One line of the artist grid. The grid is a list of lines, so that only the visible ones are built.</summary>
public sealed record ArtistRow(IReadOnlyList<ArtistSummary> Artists);

/// <summary>The library's artists, as a grid; one of them can be open, showing albums and other songs.</summary>
public partial class ArtistsViewModel : SongPageViewModel
{
    private readonly ILibrary library;
    private readonly PlayerViewModel player;
    private IReadOnlyList<ArtistSummary> _all = [];

    public ArtistsViewModel(ILibrary library, PlayerViewModel player,
        Func<TrackSummary, PropertiesViewModel>? propertiesFactory = null) : base(propertiesFactory)
    {
        this.library = library;
        this.player = player;
    }

    /// <summary>What the search leaves, by name.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<ArtistSummary> Artists { get; private set; } = [];

    [ObservableProperty] public partial IReadOnlyList<ArtistRow> Rows { get; private set; } = [];

    [ObservableProperty] public partial string? SearchText { get; set; }

    /// <summary>How many artists fit beside each other; the view sets it from its width.</summary>
    [ObservableProperty]
    public partial int Columns { get; set; } = 4;

    /// <summary>The width and height of a cover in the grid.</summary>
    [ObservableProperty]
    public partial double CoverSize { get; private set; } = CoverGrid.MinCover;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsArtistOpen), nameof(OpenDetails), nameof(OpenAlbums), nameof(HasOpenAlbums),
        nameof(HasOtherSongs), nameof(BackText))]
    public partial ArtistSummary? OpenArtist { get; private set; }

    [ObservableProperty] public partial string? ErrorMessage { get; private set; }

    public bool IsArtistOpen => OpenArtist is not null;

    /// <summary>The albums of the open artist, the newest first.</summary>
    public IReadOnlyList<AlbumSummary> OpenAlbums =>
    [
        .. (OpenArtist?.Albums ?? []).OrderByDescending(a => a.Year ?? int.MinValue)
        .ThenBy(a => a.Title, StringComparer.CurrentCultureIgnoreCase).ThenBy(a => a.Id),
    ];

    public bool HasOpenAlbums => OpenArtist?.Albums.Count > 0;

    public bool HasOtherSongs => OpenArtist?.OtherSongs.Count > 0;

    /// <summary>How many albums and songs the open artist has here.</summary>
    public string OpenDetails
    {
        get
        {
            if (OpenArtist is not { } artist) return "";

            var songs = artist.Albums.SelectMany(a => a.Tracks.Select(t => t.Track))
                .Where(t => t.Artists.Any(c => Same(c.Name, artist.Name)))
                .Concat(artist.OtherSongs).DistinctBy(t => t.RecordingId).Count();
            return string.Join(" · ",
                Loc.Get("Artists_AlbumCount", artist.Albums.Count), Loc.Get("Albums_SongCount", songs));
        }
    }

    public string BackText => Loc.Get(Return is null ? "Artists_Back" : "Common_Back");

    // The page reloads every time it opens (MainViewModel.ShowArtistsAsync), so this follows a language change by itself.
    public string Summary => Loc.Get("Artists_Summary", _all.Count);

    public bool HasArtists => _all.Count > 0;

    public bool ShowEmptyState => !HasArtists && ErrorMessage is null;

    public bool ShowNoMatches => HasArtists && Artists.Count == 0;

    /// <summary>Fills a grid this wide: as many columns as fit, the covers stretched over what is left.</summary>
    public void FitGrid(double width) => (Columns, CoverSize) = CoverGrid.Fit(width);

    public override async Task LoadAsync()
    {
        try
        {
            _all = await library.GetArtistsAsync();
            ErrorMessage = null;
        }
        catch (Exception ex)
        {
            // A broken database must not take the app down: say what happened and keep what was shown.
            ErrorMessage = Loc.Get("Artists_LoadFailed", ex.Message);
        }

        // The open artist stays open with its new content; one with no playable song any more closes.
        if (OpenArtist is { } open) OpenArtist = Find(open.Name);
        Refresh();
    }

    /// <summary>Loads the page with this artist open; null, or a name the library does not have, shows the grid.</summary>
    public async Task ShowAsync(string? name)
    {
        OpenArtist = null;
        await LoadAsync();
        OpenArtist = name is null ? null : Find(name);
    }

    private ArtistSummary? Find(string name) => _all.FirstOrDefault(a => Same(a.Name, name));

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    protected override void OnReturnChanged() => OnPropertyChanged(nameof(BackText));

    partial void OnSearchTextChanged(string? value) => Refresh();

    partial void OnColumnsChanged(int value) => BuildRows();

    private void Refresh()
    {
        var search = SearchText?.Trim();
        var found = string.IsNullOrEmpty(search)
            ? _all
            : _all.Where(a => a.Name.Contains(search, StringComparison.OrdinalIgnoreCase));
        Artists = [.. found.OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase)];
        BuildRows();

        OnPropertyChanged(nameof(Summary));
        OnPropertyChanged(nameof(HasArtists));
        OnPropertyChanged(nameof(ShowEmptyState));
        OnPropertyChanged(nameof(ShowNoMatches));
    }

    private void BuildRows() => Rows = [.. Artists.Chunk(Math.Max(1, Columns)).Select(row => new ArtistRow(row))];

    /// <summary>Opens an artist of the grid; going back from there is going back to the grid.</summary>
    [RelayCommand]
    private void Open(ArtistSummary? artist)
    {
        if (artist is null) return;

        Return = null;
        OpenArtist = artist;
    }

    [RelayCommand]
    private Task BackAsync()
    {
        if (Return is { } back) return back();

        Close();
        return Task.CompletedTask;
    }

    public void Close() => OpenArtist = null;

    [RelayCommand]
    private void OpenAlbum(AlbumSummary? album)
    {
        if (album is not null) RequestAlbum(album);
    }

    /// <summary>Everything the open artist's page shows, in its order: the albums, then the other songs.</summary>
    private List<TrackSummary> OpenSongs() =>
    [
        .. OpenAlbums.SelectMany(a => a.Tracks.Select(t => t.Track))
            .Concat(OpenArtist?.OtherSongs ?? [])
            .DistinctBy(t => t.RecordingId), // a song can be on two albums
    ];

    /// <summary>Plays the open artist from the top of the page.</summary>
    [RelayCommand]
    private Task PlayAsync() => player.PlayAllAsync(OpenSongs(), false);

    /// <summary>Plays the open artist's songs in random order.</summary>
    [RelayCommand]
    private Task ShuffleAsync() => player.PlayAllAsync(OpenSongs(), true);

    /// <summary>Plays one of the other songs and queues the ones after it.</summary>
    [RelayCommand]
    private Task PlayTrackAsync(TrackSummary? track)
    {
        if (track is null) return Task.CompletedTask;

        var songs = OpenArtist?.OtherSongs ?? [];
        var index = songs.ToList().FindIndex(t => t.RecordingId == track.RecordingId);
        return index < 0 ? player.PlayTracksAsync([track], 0) : player.PlayTracksAsync(songs, index);
    }

    [RelayCommand]
    private Task PlayTrackNextAsync(TrackSummary? track) =>
        track is null ? Task.CompletedTask : player.PlayNextAsync(track);

    [RelayCommand]
    private Task AddTrackToQueueAsync(TrackSummary? track) =>
        track is null ? Task.CompletedTask : player.EnqueueAsync(track);
}