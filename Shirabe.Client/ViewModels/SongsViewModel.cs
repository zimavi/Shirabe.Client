using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

using Shirabe.Client.Localization;
using Shirabe.Client.Services;
using Shirabe.Core.Library;

namespace Shirabe.Client.ViewModels;

/// <summary>Every playable recording in the library, plus adding music by scanning a folder.</summary>
public partial class SongsViewModel(
    ILibrary library,
    IFolderScanner scanner,
    IFolderPicker folderPicker,
    PlayerViewModel player,
    Func<TrackSummary, PropertiesViewModel>? propertiesFactory = null) : SongPageViewModel(propertiesFactory)
{
    private CancellationTokenSource? _scanCancellation;
    private bool _loadFailed;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasTracks), nameof(Summary), nameof(ShowEmptyState))]
    public partial IReadOnlyList<TrackSummary> Tracks { get; set; } = [];

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(AddFolderCommand))]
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

    /// <summary>Not while scanning: the list is still empty then, and "No songs yet" would be wrong.</summary>
    public bool ShowEmptyState => !HasTracks && !IsScanning;

    // The page reloads every time it opens (MainViewModel.ShowSongsAsync), so this follows a language change by itself.
    public string Summary => Loc.Get("Songs_Summary", Tracks.Count);

    public override async Task LoadAsync()
    {
        try
        {
            Tracks = await library.GetTracksAsync();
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

    [RelayCommand(CanExecute = nameof(CanAddFolder))]
    private async Task AddFolderAsync()
    {
        var folder = await folderPicker.PickFolderAsync();
        if (folder is null) return;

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

        try
        {
            ScanText = Describe(await scanner.ScanFolderAsync(folder, progress, _scanCancellation.Token));
        }
        catch (OperationCanceledException)
        {
            ScanText = Loc.Get("Songs_ScanCancelled");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ScanText = null;
            ErrorMessage = Loc.Get("Songs_ScanFailed", folder, ex.Message);
        }
        finally
        {
            _scanCancellation.Dispose();
            _scanCancellation = null;
            IsScanning = false;
        }

        await LoadAsync(); // also after a cancel: what was scanned so far is kept
    }

    private bool CanAddFolder() => !IsScanning;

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

    private static string Describe(ScanResult result)
    {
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