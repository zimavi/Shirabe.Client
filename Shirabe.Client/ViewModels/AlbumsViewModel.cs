using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

using Shirabe.Client.Converters;
using Shirabe.Client.Localization;
using Shirabe.Client.Services;
using Shirabe.Core.Library;
using Shirabe.Metadata;

namespace Shirabe.Client.ViewModels;

/// <summary>One line of the album grid. The grid is a list of lines, so that only the visible ones are built.</summary>
public sealed record AlbumRow(IReadOnlyList<AlbumSummary> Albums);

/// <summary>Stands before the songs of one disc in the track list of an album with several discs.</summary>
public sealed record AlbumDiscHeading(string Text);

/// <summary>A song of the open album, as its row shows it.</summary>
public sealed partial class AlbumTrackRow(AlbumTrack song, string? albumArtist) : ObservableObject
{
    public AlbumTrack Song => song;

    // The album's own artist is not repeated on every row.
    private readonly bool _sameArtist =
        string.Equals(song.Track.Artist, albumArtist, StringComparison.OrdinalIgnoreCase);

    /// <summary>The artists to show as links; none when they are the album's own.</summary>
    public IReadOnlyList<CreditedArtist> Links => _sameArtist ? [] : song.Track.Artists;

    /// <summary>What to show when there are no links to show; null when there are, or nothing is to be shown.</summary>
    public string? Artist => _sameArtist || Links.Count > 0
        ? null
        : song.Track.Artist ?? Loc.Get("Common_UnknownArtist");

    /// <summary>The player has this song loaded.</summary>
    [ObservableProperty]
    public partial bool IsCurrent { get; set; }
}

/// <summary>The library's albums, as a grid; one of them can be open, showing its songs.</summary>
public partial class AlbumsViewModel : SongPageViewModel
{
    private readonly ILibrary library;
    private readonly PlayerViewModel player;
    private readonly AppSettings settings;
    private IReadOnlyList<AlbumSummary> _all = [];

    public AlbumsViewModel(ILibrary library, PlayerViewModel player, AppSettings settings,
        Func<TrackSummary, PropertiesViewModel>? propertiesFactory = null) : base(propertiesFactory)
    {
        this.library = library;
        this.player = player;
        this.settings = settings;

        // Both live as long as the app, so there is nothing to unsubscribe.
        player.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(PlayerViewModel.CurrentTrack)) MarkCurrent();
        };
    }

    /// <summary>What the search and the sort order leave, in the order shown.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<AlbumSummary> Albums { get; private set; } = [];

    [ObservableProperty] public partial IReadOnlyList<AlbumRow> Rows { get; private set; } = [];

    [ObservableProperty] public partial string? SearchText { get; set; }

    /// <summary>How many albums fit beside each other; the view sets it from its width.</summary>
    [ObservableProperty]
    public partial int Columns { get; set; } = 4;

    /// <summary>The width and height of a cover in the grid.</summary>
    [ObservableProperty]
    public partial double CoverSize { get; private set; } = CoverGrid.MinCover;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAlbumOpen), nameof(OpenDetails), nameof(BackText))]
    public partial AlbumSummary? OpenAlbum { get; private set; }

    /// <summary>The songs of the open album, with a heading before each disc when there are several.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<object> OpenRows { get; private set; } = [];

    [ObservableProperty] public partial string? ErrorMessage { get; private set; }

    public bool IsAlbumOpen => OpenAlbum is not null;

    /// <summary>Year, number of songs and total length of the open album; what is not known is left out.</summary>
    public string OpenDetails
    {
        get
        {
            if (OpenAlbum is not { } album) return "";

            // A total with a song missing from it would be wrong, so it needs every length.
            var length = album.Tracks.All(t => t.Track.Duration is not null)
                ? TimeSpanTextConverter.Format(TimeSpan.FromTicks(album.Tracks.Sum(t => t.Track.Duration!.Value.Ticks)))
                : null;
            string?[] parts = [album.Year?.ToString(), Loc.Get("Albums_SongCount", album.Tracks.Count), length];
            return string.Join(" \u00b7 ", parts.OfType<string>());
        }
    }

    public string BackText => Loc.Get(Return is null ? "Albums_Back" : "Common_Back");

    protected override void OnReturnChanged() => OnPropertyChanged(nameof(BackText));

    /// <summary>Fills a grid this wide: as many columns as fit, the covers stretched over what is left.</summary>
    public void FitGrid(double width) => (Columns, CoverSize) = CoverGrid.Fit(width);

    partial void OnOpenAlbumChanged(AlbumSummary? value)
    {
        OpenRows = value is null ? [] : TrackRows(value);
        MarkCurrent();
    }

    private static IReadOnlyList<object> TrackRows(AlbumSummary album)
    {
        var discs = album.Tracks.GroupBy(t => t.DiscNumber ?? 1).ToList(); // already in disc order
        return
        [
            .. discs.SelectMany(disc =>
            {
                var songs = disc.Select(object (t) => new AlbumTrackRow(t, album.Artist));
                return discs.Count < 2 ? songs : songs.Prepend(new AlbumDiscHeading(Loc.Get("Albums_Disc", disc.Key)));
            }),
        ];
    }

    private void MarkCurrent()
    {
        foreach (var row in OpenRows.OfType<AlbumTrackRow>())
            row.IsCurrent = row.Song.Track.RecordingId == player.CurrentTrack?.RecordingId;
    }

    // The page reloads every time it opens (MainViewModel.ShowAlbumsAsync), so this follows a language change by itself.
    public string Summary => Loc.Get("Albums_Summary", _all.Count);

    public bool HasAlbums => _all.Count > 0;

    public bool ShowEmptyState => !HasAlbums && ErrorMessage is null;

    public bool ShowNoMatches => HasAlbums && Albums.Count == 0;

    /// <summary>The position of the sort order in the drop-down, which lists <see cref="AlbumSort"/> in its order.</summary>
    public int SortIndex
    {
        get => (int)settings.AlbumSort;
        set
        {
            var sort = (AlbumSort)value;
            if (!Enum.IsDefined(sort) || sort == settings.AlbumSort) return; // a drop-down reports -1 while it changes

            settings.AlbumSort = sort;
            OnPropertyChanged();
            Refresh();
        }
    }

    public async Task LoadAsync()
    {
        try
        {
            _all = await library.GetAlbumsAsync();
            ErrorMessage = null;
        }
        catch (Exception ex)
        {
            // A broken database must not take the app down: say what happened and keep what was shown.
            ErrorMessage = Loc.Get("Albums_LoadFailed", ex.Message);
        }

        // The open album stays open with its new content; one that has no playable song any more closes.
        if (OpenAlbum is { } open) OpenAlbum = _all.FirstOrDefault(a => a.Id == open.Id);
        Refresh();
    }

    partial void OnSearchTextChanged(string? value) => Refresh();

    partial void OnColumnsChanged(int value) => BuildRows();

    private void Refresh()
    {
        var search = SearchText?.Trim();
        var found = string.IsNullOrEmpty(search) ? _all : _all.Where(a => Matches(a, search));

        var byTitle = StringComparer.CurrentCultureIgnoreCase;
        var ordered = settings.AlbumSort switch
        {
            AlbumSort.Artist => found.OrderBy(a => a.Artist is null).ThenBy(a => a.Artist, byTitle)
                .ThenBy(a => a.Year ?? int.MaxValue).ThenBy(a => a.Title, byTitle),
            AlbumSort.Year => found.OrderByDescending(a => a.Year ?? int.MinValue).ThenBy(a => a.Title, byTitle),
            _ => found.OrderBy(a => a.Title, byTitle).ThenBy(a => a.Artist, byTitle),
        };
        Albums = [.. ordered.ThenBy(a => a.Id)];
        BuildRows();

        OnPropertyChanged(nameof(Summary));
        OnPropertyChanged(nameof(HasAlbums));
        OnPropertyChanged(nameof(ShowEmptyState));
        OnPropertyChanged(nameof(ShowNoMatches));
    }

    private void BuildRows() => Rows = [.. Albums.Chunk(Math.Max(1, Columns)).Select(row => new AlbumRow(row))];

    private static bool Matches(AlbumSummary album, string search)
    {
        bool Has(string? text) => text?.Contains(search, StringComparison.OrdinalIgnoreCase) == true;

        return Has(album.Title) || Has(album.Artist)
                                || album.Tracks.Any(t => Has(t.Track.Title) || Has(t.Track.Artist));
    }

    [RelayCommand]
    private void Open(AlbumSummary? album)
    {
        if (album is null) return;

        Return = null; // chosen from the grid, so back leads to the grid
        OpenAlbum = album;
    }

    [RelayCommand]
    private Task BackAsync()
    {
        if (Return is { } back) return back();

        Close();
        return Task.CompletedTask;
    }

    public void Close() => OpenAlbum = null;

    /// <summary>Loads the page with this album open; null, or one that is gone, shows the grid.</summary>
    public Task ShowAsync(AlbumSummary? album)
    {
        OpenAlbum = album;
        return LoadAsync();
    }

    /// <summary>Plays an album from its first song, in order.</summary>
    [RelayCommand]
    private Task PlayAsync(AlbumSummary? album) => album is null ? Task.CompletedTask : StartAsync(album, false);

    /// <summary>Plays an album in random order.</summary>
    [RelayCommand]
    private Task ShuffleAsync(AlbumSummary? album) => album is null ? Task.CompletedTask : StartAsync(album, true);

    // Both set the player's shuffle switch, so that it says what is happening.
    private Task StartAsync(AlbumSummary album, bool shuffle)
    {
        if (player.IsShuffleOn != shuffle) player.ToggleShuffleCommand.Execute(null);
        return player.PlayTracksAsync(Songs(album), shuffle ? Random.Shared.Next(album.Tracks.Count) : 0);
    }

    /// <summary>Plays a song of the open album and queues the album after it, like the Songs page does with its list.</summary>
    [RelayCommand]
    private async Task PlayTrackAsync(AlbumTrack? track)
    {
        if (track is null || OpenAlbum is not { } album) return;

        var songs = Songs(album);
        var index = songs.FindIndex(t => t.RecordingId == track.Track.RecordingId);
        if (index < 0) await player.PlayTracksAsync([track.Track], 0); // the album changed under us
        else await player.PlayTracksAsync(songs, index);
    }

    [RelayCommand]
    private Task PlayNextAsync(AlbumSummary? album) =>
        album is null ? Task.CompletedTask : player.PlayNextAsync(Songs(album));

    [RelayCommand]
    private Task AddToQueueAsync(AlbumSummary? album) =>
        album is null ? Task.CompletedTask : player.EnqueueAsync(Songs(album));

    [RelayCommand]
    private Task PlayTrackNextAsync(AlbumTrack? track) =>
        track is null ? Task.CompletedTask : player.PlayNextAsync(track.Track);

    [RelayCommand]
    private Task AddTrackToQueueAsync(AlbumTrack? track) =>
        track is null ? Task.CompletedTask : player.EnqueueAsync(track.Track);

    private static List<TrackSummary> Songs(AlbumSummary album) => [.. album.Tracks.Select(t => t.Track)];
}