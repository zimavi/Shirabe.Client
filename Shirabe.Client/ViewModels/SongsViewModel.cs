using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

using Shirabe.Client.Localization;
using Shirabe.Client.Services;
using Shirabe.Core.Library;

namespace Shirabe.Client.ViewModels;

/// <summary>Every playable recording in the library, plus adding and removing music.</summary>
public partial class SongsViewModel(
    ILibrary library,
    IFolderScanner scanner,
    IFolderPicker folderPicker,
    PlayerViewModel player,
    Func<TrackSummary, PropertiesViewModel>? propertiesFactory = null,
    IFilePicker? filePicker = null,
    AppSettings? settings = null) : SongPageViewModel(propertiesFactory)
{
    private readonly AppSettings _settings = settings ?? new AppSettings();
    private CancellationTokenSource? _scanCancellation;
    private bool _loadFailed;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasTracks), nameof(Summary), nameof(ShowEmptyState))]
    public partial IReadOnlyList<TrackSummary> Tracks { get; set; } = [];

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(AddFolderCommand), nameof(AddSongsCommand))]
    [NotifyPropertyChangedFor(nameof(ShowEmptyState))]
    public partial bool IsScanning { get; set; }

    [ObservableProperty] public partial int ScanProcessed { get; set; }

    [ObservableProperty] public partial int ScanTotal { get; set; }

    /// <summary>Progress while scanning, then a summary of the last scan.</summary>
    [ObservableProperty]
    public partial string? ScanText { get; set; }

    [ObservableProperty] public partial string? ErrorMessage { get; set; }

    /// <summary>The songs waiting for the person to confirm that they go; null when none are.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsConfirmingRemoval), nameof(RemovalQuestion))]
    public partial IReadOnlyList<TrackSummary>? PendingRemoval { get; private set; }

    public bool IsConfirmingRemoval => PendingRemoval is not null;

    public string? RemovalQuestion => PendingRemoval switch
    {
        null => null,
        [var one] => Loc.Get("Songs_RemoveOne", one.Title),
        var several => Loc.Get("Songs_RemoveMany", several.Count),
    };

    public bool HasTracks => Tracks.Count > 0;

    public bool SortDescending => _settings.SongSortDescending;

    /// <summary>See <see cref="AppSettings.SongColumnWidths"/>. The file can be edited by hand, so nonsense is null.</summary>
    public double[]? ColumnWidths
    {
        get => _settings.SongColumnWidths is { Length: 4 } widths && widths.All(w => w is > 0 and < 100_000)
            ? widths
            : null;
        set => _settings.SongColumnWidths = value;
    }

    // The direction of the column the list is ordered by, said by a screen reader; null for the other columns.
    public string? TitleOrder => OrderOf(SongSort.Title);

    public string? ArtistOrder => OrderOf(SongSort.Artist);

    public string? AlbumOrder => OrderOf(SongSort.Album);

    public string? AddedOrder => OrderOf(SongSort.Added);

    /// <summary>Not while scanning: the list is still empty then, and "No songs yet" would be wrong.</summary>
    public bool ShowEmptyState => !HasTracks && !IsScanning;

    // The page reloads every time it opens (MainViewModel.ShowSongsAsync), so this follows a language change by itself.
    public string Summary => Loc.Get("Songs_Summary", Tracks.Count);

    public override async Task LoadAsync()
    {
        try
        {
            Tracks = Sorted(await library.GetTracksAsync());
            if (_loadFailed) ErrorMessage = null; // only clear a message that loading itself caused, not a scan error
            _loadFailed = false;
        }
        catch (Exception ex)
        {
            // A broken database must not take the app down: say what happened and keep playing.
            ErrorMessage = Loc.Get("Songs_LoadFailed", ex.Message);
            _loadFailed = true;
        }
    }

    /// <summary>Orders the list by a column; the column it is already ordered by turns around.</summary>
    [RelayCommand]
    private void SortBy(SongSort column)
    {
        // Dates are first wanted newest first, names from A.
        _settings.SongSortDescending = _settings.SongSort == column ? !SortDescending : column == SongSort.Added;
        _settings.SongSort = column;
        Tracks = Sorted(Tracks);

        OnPropertyChanged(nameof(SortDescending));
        OnPropertyChanged(nameof(TitleOrder));
        OnPropertyChanged(nameof(ArtistOrder));
        OnPropertyChanged(nameof(AlbumOrder));
        OnPropertyChanged(nameof(AddedOrder));
    }

    private string? OrderOf(SongSort column) =>
        _settings.SongSort != column ? null : Loc.Get(SortDescending ? "Songs_SortDescending" : "Songs_SortAscending");

    // Only the chosen column turns around: the songs of one artist or album stay in their order either way.
    private IReadOnlyList<TrackSummary> Sorted(IReadOnlyList<TrackSummary> tracks)
    {
        var byName = StringComparer.CurrentCultureIgnoreCase;
        IOrderedEnumerable<TrackSummary> By<TKey>(IEnumerable<TrackSummary> songs, Func<TrackSummary, TKey> key,
            IComparer<TKey>? comparer = null) =>
            SortDescending ? songs.OrderByDescending(key, comparer) : songs.OrderBy(key, comparer);

        // Songs without the name go last whichever way the names run.
        var ordered = _settings.SongSort switch
        {
            SongSort.Artist => SortDescending
                ? tracks.OrderBy(t => t.Artist is null).ThenByDescending(t => t.Artist, byName)
                    .ThenBy(t => t.Album, byName)
                : tracks.OrderBy(t => t.Artist is null).ThenBy(t => t.Artist, byName).ThenBy(t => t.Album, byName),
            SongSort.Album => SortDescending
                ? tracks.OrderBy(t => t.Album is null).ThenByDescending(t => t.Album, byName)
                : tracks.OrderBy(t => t.Album is null).ThenBy(t => t.Album, byName),
            SongSort.Added => By(tracks, t => t.AddedAt).ThenBy(t => t.Album, byName), // no date is the oldest
            _ => By(tracks, t => t.Title, byName),
        };
        if (_settings.SongSort != SongSort.Title)
            ordered = ordered.ThenBy(t => t.DiscNumber).ThenBy(t => t.TrackNumber).ThenBy(t => t.Title, byName);

        return [.. ordered.ThenBy(t => t.RecordingId)];
    }

    [RelayCommand(CanExecute = nameof(CanAdd))]
    private async Task AddFolderAsync()
    {
        if (await folderPicker.PickFolderAsync() is { } folder) await ImportAsync([folder], []);
    }

    [RelayCommand(CanExecute = nameof(CanAdd))]
    private async Task AddSongsAsync()
    {
        if (filePicker is null) return;

        var files = await filePicker.PickOpenManyAsync(Loc.Get("Songs_ChooseSongs"), Loc.Get("Songs_AudioFiles"),
            [.. AudioFiles.Extensions.Select(extension => "*" + extension)]);
        if (files.Count > 0) await ImportAsync([], files);
    }

    /// <summary>Whether anything here can go into the library: a folder, or an audio file.</summary>
    public static bool CanImport(IReadOnlyList<string> paths) =>
        paths.Any(path => Directory.Exists(path) || AudioFiles.IsAudio(path));

    /// <summary>Adds dropped files and folders, then plays them from the first one.</summary>
    public async Task DropAsync(IReadOnlyList<string> paths)
    {
        if (RefuseWhileScanning()) return;

        var folders = paths.Where(Directory.Exists).ToList();
        if (!await ImportAsync(folders, [.. paths.Except(folders).Where(AudioFiles.IsAudio)])) return;

        // In the order they were dropped; a folder's songs in the order of their paths.
        var dropped = new List<TrackSummary>();
        foreach (var path in paths)
        {
            var isFolder = folders.Contains(path);
            var full = Path.GetFullPath(path);
            var uri = new Uri(isFolder ? Path.TrimEndingDirectorySeparator(full) + Path.DirectorySeparatorChar : full)
                .AbsoluteUri;
            dropped.AddRange(Tracks
                .Where(t => isFolder ? t.MediaUri.StartsWith(uri, StringComparison.Ordinal) : t.MediaUri == uri)
                .OrderBy(t => t.MediaUri, StringComparer.Ordinal));
        }

        if (dropped.Count > 0) await player.PlayTracksAsync([.. dropped.DistinctBy(t => t.RecordingId)], 0);
    }

    /// <summary>Scans a remembered folder again.</summary>
    public async Task RescanAsync(string folder)
    {
        if (!RefuseWhileScanning()) await ImportAsync([folder], []);
    }

    private bool RefuseWhileScanning()
    {
        if (IsScanning) ErrorMessage = Loc.Get("Songs_Busy");
        return IsScanning;
    }

    // False when the person cancelled, or a folder could not be read; what was added until then is kept.
    private async Task<bool> ImportAsync(IReadOnlyList<string> folders, IReadOnlyList<string> files)
    {
        _scanCancellation = new CancellationTokenSource();
        IsScanning = true;
        ScanProcessed = 0;
        ScanTotal = 0;
        ScanText = Loc.Get("Songs_ScanLooking");
        ErrorMessage = null;

        // Reports come from the scanner's thread; marshal them to the UI thread (inline in tests).
        var progress = new CallbackProgress<ScanProgress>(p => OnUiThread(() =>
        {
            ScanProcessed = p.Processed;
            ScanTotal = p.Total;
            ScanText = Loc.Get("Songs_ScanProgress", p.Processed, p.Total);
        }));

        var done = false;
        var scanning = "";
        try
        {
            var results = new List<ScanResult>();
            foreach (var folder in folders)
            {
                scanning = folder;
                results.Add(await scanner.ScanFolderAsync(folder, progress, _scanCancellation.Token));
            }

            if (files.Count > 0)
            {
                scanning = files[0];
                results.Add(await scanner.AddFilesAsync(files, progress, _scanCancellation.Token));
            }

            ScanText = Describe(results);
            done = true;
        }
        catch (OperationCanceledException)
        {
            ScanText = Loc.Get("Songs_ScanCancelled");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ScanText = null;
            ErrorMessage = Loc.Get("Songs_ScanFailed", scanning, ex.Message);
        }
        finally
        {
            _scanCancellation.Dispose();
            _scanCancellation = null;
            IsScanning = false;
        }

        await LoadAsync(); // also after a cancel: what was scanned so far is kept
        return done;
    }

    private bool CanAdd() => !IsScanning;

    [RelayCommand]
    private void CancelScan() => _scanCancellation?.Cancel();

    // Not while scanning: the scan writes the same rows.
    [RelayCommand]
    private void AskRemove(IReadOnlyList<TrackSummary> tracks)
    {
        if (!IsScanning && tracks.Count > 0) PendingRemoval = tracks;
    }

    [RelayCommand]
    private void CancelRemove() => PendingRemoval = null;

    [RelayCommand]
    private async Task ConfirmRemoveAsync()
    {
        if (PendingRemoval is not { } tracks || IsScanning) return;
        PendingRemoval = null;

        Guid[] ids = [.. tracks.Select(t => t.RecordingId)];
        try
        {
            await scanner.RemoveAsync(ids);
        }
        catch (Exception ex)
        {
            ErrorMessage = Loc.Get("Songs_RemoveFailed", ex.Message);
            return;
        }

        ErrorMessage = null;
        ScanText = null; // the last scan's summary no longer describes the list
        player.Forget(ids);
        await LoadAsync();
    }

    /// <summary>Plays a song and queues the whole list after it, so playback carries on down the list.</summary>
    [RelayCommand]
    private async Task PlayAsync(TrackSummary? track)
    {
        if (track is null) return;

        var tracks = Tracks;
        var index = 0;
        while (index < tracks.Count && tracks[index].RecordingId != track.RecordingId) index++;

        // Not in the list (it changed under us): still play the song that was asked for.
        if (index == tracks.Count) await player.PlayTracksAsync([track], 0);
        else await player.PlayTracksAsync(tracks, index);
    }

    [RelayCommand]
    private async Task PlayNextAsync(IReadOnlyList<TrackSummary> tracks) => await player.PlayNextAsync(tracks);

    [RelayCommand]
    private async Task AddToQueueAsync(IReadOnlyList<TrackSummary> tracks) => await player.EnqueueAsync(tracks);

    private static string Describe(List<ScanResult> results)
    {
        var result = new ScanResult(results.Sum(r => r.Added), results.Sum(r => r.Updated),
            results.Sum(r => r.Unchanged), results.Sum(r => r.MarkedMissing), [.. results.SelectMany(r => r.Failed)],
            [.. results.SelectMany(r => r.DocumentProblems ?? [])]);
        var parts = new List<string>
        {
            Loc.Get("Songs_ScanAdded", result.Added),
            Loc.Get("Songs_ScanUpdated", result.Updated),
            Loc.Get("Songs_ScanUnchanged", result.Unchanged),
        };
        if (result.MarkedMissing > 0) parts.Add(Loc.Get("Songs_ScanMissing", result.MarkedMissing));
        if (result.Failed.Count > 0) parts.Add(Loc.Get("Songs_ScanFailedFiles", result.Failed.Count));
        if (result.DocumentProblems is { Count: > 0 } documents)
            parts.Add(Loc.Get("Songs_ScanDocumentProblems", documents.Count));
        return Loc.Get("Songs_ScanFinished", string.Join(", ", parts));
    }

    private sealed class CallbackProgress<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }
}