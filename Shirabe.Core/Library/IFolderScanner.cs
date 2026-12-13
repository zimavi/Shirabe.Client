namespace Shirabe.Core.Library;

/// <summary>Decides what a local library holds: fills it from folders on disk, and removes songs. Specific to local
/// libraries, hence separate from <see cref="ILibrary"/>.</summary>
public interface IFolderScanner
{
    /// <summary>
    /// Adds or updates the audio files under <paramref name="folder"/>. Safe to repeat: unchanged files are
    /// skipped, changed files update their recording in place, and files that disappeared are flagged missing,
    /// never deleted. A file that cannot be read is reported in the result and skipped. The folder is remembered (see
    /// <see cref="GetFoldersAsync"/>).
    /// </summary>
    Task<ScanResult> ScanFolderAsync(
        string folder, IProgress<ScanProgress>? progress = null, CancellationToken cancellationToken = default);

    /// <summary>The folders that have been scanned and not forgotten, by path.</summary>
    Task<IReadOnlyList<string>> GetFoldersAsync(CancellationToken cancellationToken = default);

    /// <summary>Takes a folder off that list. Its songs stay in the library.</summary>
    Task ForgetFolderAsync(string folder, CancellationToken cancellationToken = default);

    /// <summary>
    /// Adds or updates these audio files, wherever they are, as <see cref="ScanFolderAsync"/> does for a folder; files
    /// that are not audio are skipped. No other file is touched.
    /// </summary>
    Task<ScanResult> AddFilesAsync(IReadOnlyList<string> files, IProgress<ScanProgress>? progress = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Erases songs from the library: their places in playlists, edited details, documents and listening history go
    /// too. The files stay on disk, so scanning their folder again adds them as new songs.
    /// </summary>
    Task RemoveAsync(IReadOnlyCollection<Guid> recordingIds, CancellationToken cancellationToken = default);
}

public sealed record ScanProgress(int Processed, int Total);

public sealed record ScanFailure(string Path, string Reason);

/// <param name="Added">New recordings.</param>
/// <param name="Updated">Files that changed since the last scan; their recording was updated in place.</param>
/// <param name="Unchanged">Files skipped because size and modification time match the last scan.</param>
/// <param name="MarkedMissing">Previously known files in this folder that were not found. Their data is kept.</param>
/// <param name="DocumentProblems">Metadata documents (sidecar or embedded) that could not be read; the audio itself was scanned fine.</param>
public sealed record ScanResult(
    int Added,
    int Updated,
    int Unchanged,
    int MarkedMissing,
    IReadOnlyList<ScanFailure> Failed,
    IReadOnlyList<ScanFailure>? DocumentProblems = null);