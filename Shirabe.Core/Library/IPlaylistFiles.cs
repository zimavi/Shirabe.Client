namespace Shirabe.Core.Library;

/// <summary>Playlists as M3U files, to exchange them with other players.</summary>
public interface IPlaylistFiles
{
    /// <summary>
    /// Makes a new playlist of the library songs an M3U or M3U8 file lists, in its order, repeats included. It is named
    /// by the file's <c>#PLAYLIST</c> line, else after the file. Existing playlists are never touched. Nothing is
    /// created when no line matches a song.
    /// </summary>
    /// <exception cref="InvalidDataException">The file is larger than 10 MB.</exception>
    /// <exception cref="IOException">The file could not be read.</exception>
    Task<PlaylistImport> ImportAsync(string path, CancellationToken cancellationToken = default);

    /// <summary>
    /// Writes a playlist to an M3U file, replacing it. Songs under the file's folder are written relative to it, others
    /// with their full path; unavailable songs with the path they had last.
    /// </summary>
    /// <exception cref="IOException">The file could not be written; one that was there is left as it was.</exception>
    /// <exception cref="InvalidOperationException">There is no such playlist.</exception>
    Task<PlaylistExport> ExportAsync(Guid playlistId, string path, CancellationToken cancellationToken = default);
}

/// <param name="PlaylistId">The new playlist; null when nothing matched, so none was made.</param>
/// <param name="Imported">How many entries it holds.</param>
/// <param name="Skipped">The lines that match no song of the library, as the file has them.</param>
public sealed record PlaylistImport(Guid? PlaylistId, int Imported, IReadOnlyList<string> Skipped);

/// <param name="Exported">How many entries were written.</param>
/// <param name="Skipped">The titles of songs that have no file on this computer to point at.</param>
public sealed record PlaylistExport(int Exported, IReadOnlyList<string> Skipped);