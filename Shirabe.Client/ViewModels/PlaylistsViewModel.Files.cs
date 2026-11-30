using CommunityToolkit.Mvvm.Input;

using Shirabe.Client.Localization;
using Shirabe.Core.Library;

namespace Shirabe.Client.ViewModels;

/// <summary>Something to tell the person that does not belong to the page; already translated.</summary>
public sealed record PageNotice(string Title, string Message);

// Playlists in and out as M3U files.
public partial class PlaylistsViewModel
{
    private const int ListedSkips = 5;
    private const int MaxFileNameLength = 100;
    private static readonly string[] FilePatterns = ["*.m3u8", "*.m3u"];

    /// <summary>The outcome of an import or an export. The shell shows it as a notification.</summary>
    public event EventHandler<PageNotice>? Reported;

    /// <summary>False when there is no way to read and write playlist files.</summary>
    public bool CanUseFiles => files is not null && filePicker is not null;

    [RelayCommand]
    private async Task ImportAsync()
    {
        if (files is null || filePicker is null) return;

        var path = await filePicker.PickOpenAsync(Loc.Get("Playlists_Import"), Loc.Get("Playlists_FileType"),
            FilePatterns);
        if (path is null) return;

        PlaylistImport result;
        try
        {
            // Without settings (tests) nothing is fetched: a download needs the person's say-so.
            result = await files.ImportAsync(path, settings?.DownloadArtworkEnabled == true);
        }
        catch (Exception ex)
        {
            ErrorMessage = Loc.Get("Playlists_ImportFailed", ex.Message);
            return;
        }

        var outcome = result.PlaylistId is null
            ? Loc.Get("Playlists_ImportedNothing")
            : Loc.Get("Playlists_Imported", result.Imported);
        var coverNote = result.CoverProblem switch
        {
            PlaylistCoverProblem.Unusable => Loc.Get("Playlists_ImportCoverUnusable"),
            PlaylistCoverProblem.DownloadsOff => Loc.Get("Playlists_ImportCoverOff"),
            PlaylistCoverProblem.DownloadFailed => Loc.Get("Playlists_ImportCoverFailed"),
            _ => null,
        };
        Report(Path.GetFileName(path), outcome, coverNote, "Playlists_ImportSkipped", result.Skipped);

        if (result.PlaylistId is null) return;
        SearchText = null; // so that the new playlist is in sight
        await LoadAsync();
    }

    [RelayCommand]
    private async Task ExportAsync()
    {
        if (files is null || filePicker is null || OpenSummary is not { } playlist) return;

        var path = await filePicker.PickSaveAsync(Loc.Get("Playlists_ExportTitle"),
            SuggestedFileName(playlist.Name), Loc.Get("Playlists_FileType"), FilePatterns);
        if (path is null) return;

        PlaylistExport result;
        try
        {
            result = await files.ExportAsync(playlist.Id, path);
        }
        catch (Exception ex)
        {
            ErrorMessage = Loc.Get("Playlists_ExportFailed", ex.Message);
            return;
        }

        ErrorMessage = null;
        Report(playlist.Name, Loc.Get("Playlists_Exported", result.Exported),
            result.CoverLeftOut ? Loc.Get("Playlists_ExportCoverLeftOut") : null, "Playlists_ExportSkipped",
            result.Skipped);
    }

    // The first few of what was left out are named, so that the notification stays small.
    private void Report(string title, string outcome, string? coverNote, string skippedKey,
        IReadOnlyList<string> skipped)
    {
        var lines = new List<string> { outcome };
        if (coverNote is not null) lines.Add(coverNote);
        if (skipped.Count > 0)
        {
            lines.Add(Loc.Get(skippedKey, skipped.Count));
            lines.AddRange(skipped.Take(ListedSkips));
            if (skipped.Count > ListedSkips) lines.Add("…");
        }

        Reported?.Invoke(this, new PageNotice(title, string.Join('\n', lines)));
    }

    // The playlist's name, without what a file name cannot hold on some system the file may be copied to.
    private static string SuggestedFileName(string name)
    {
        var safe = string.Concat(name.Select(c => char.IsControl(c) || "<>:\"/\\|?*".Contains(c) ? '_' : c));
        if (safe.Length > MaxFileNameLength)
            // Not between the two halves of a character outside the basic plane.
            safe = safe[..(char.IsHighSurrogate(safe[MaxFileNameLength - 1])
                ? MaxFileNameLength - 1
                : MaxFileNameLength)];
        safe = safe.Trim().Trim('.'); // a leading dot hides the file, Windows drops a trailing one
        return (safe.Length > 0 ? safe : "playlist") + ".m3u8";
    }
}