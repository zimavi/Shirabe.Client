namespace Shirabe.Core.Library;

/// <summary>Playlists as M3U files, to exchange them with other players.</summary>
public interface IPlaylistFiles
{
    /// <summary>
    /// Makes a new playlist of the library songs an M3U or M3U8 file lists, in its order, repeats included. It is named
    /// by the file's <c>#PLAYLIST</c> line, else after the file. Existing playlists are never touched. Nothing is
    /// created when no line matches a song. A description and a cover the file carries come with it; a cover that
    /// cannot be had leaves the playlist without one and is reported, it does not fail the import.
    /// </summary>
    /// <param name="downloadCover">
    /// Whether a cover given as a web link may be fetched, which shows the person's address to its host.
    /// </param>
    /// <exception cref="InvalidDataException">The file is larger than 16 MB.</exception>
    /// <exception cref="IOException">The file could not be read.</exception>
    Task<PlaylistImport> ImportAsync(string path, bool downloadCover = false,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Writes a playlist to an M3U file, replacing it. Songs under the file's folder are written relative to it, others
    /// with their full path; unavailable songs with the path they had last. The description is written too, and a
    /// cover the person chose is put inside the file.
    /// </summary>
    /// <exception cref="IOException">The file could not be written; one that was there is left as it was.</exception>
    /// <exception cref="InvalidOperationException">There is no such playlist.</exception>
    Task<PlaylistExport> ExportAsync(Guid playlistId, string path, CancellationToken cancellationToken = default);
}

/// <param name="PlaylistId">The new playlist; null when nothing matched, so none was made.</param>
/// <param name="Imported">How many entries it holds.</param>
/// <param name="Skipped">The lines that match no song of the library, as the file has them.</param>
/// <param name="CoverProblem">Why the cover the file names is not the new playlist's.</param>
public sealed record PlaylistImport(
    Guid? PlaylistId,
    int Imported,
    IReadOnlyList<string> Skipped,
    PlaylistCoverProblem CoverProblem = PlaylistCoverProblem.None);

/// <param name="Exported">How many entries were written.</param>
/// <param name="Skipped">The titles of songs that have no file on this computer to point at.</param>
/// <param name="CoverLeftOut">The chosen cover's stored copy could not be read, so the file has none.</param>
public sealed record PlaylistExport(int Exported, IReadOnlyList<string> Skipped, bool CoverLeftOut = false);

public enum PlaylistCoverProblem
{
    /// <summary>There was no problem, or the file names no cover.</summary>
    None,

    /// <summary>Not a picture that can be shown, too large, or neither a data URI nor an https address.</summary>
    Unusable,

    /// <summary>It is a link, and downloading linked covers is turned off.</summary>
    DownloadsOff,

    /// <summary>It is a link, and no usable picture could be fetched from it.</summary>
    DownloadFailed,
}