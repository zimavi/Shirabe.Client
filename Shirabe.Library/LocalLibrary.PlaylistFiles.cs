using System.Text;

using Microsoft.EntityFrameworkCore;

using Shirabe.Core.Library;
using Shirabe.Core.Playlists;

namespace Shirabe.Library;

// M3U files in and out of the playlists. The format itself is in Shirabe.Core.Playlists.
public sealed partial class LocalLibrary : IPlaylistFiles
{
    private const int MaxPlaylistFileSize = 10 * 1024 * 1024;

    public async Task<PlaylistImport> ImportAsync(string path, CancellationToken cancellationToken = default)
    {
        var file = Path.GetFullPath(path);
        if (new FileInfo(file).Length > MaxPlaylistFileSize)
            throw new InvalidDataException("The playlist file is larger than 10 MB.");
        var playlist = M3u.Parse(M3u.Decode(await File.ReadAllBytesAsync(file, cancellationToken)));

        var songs = await SongsByAddressAsync(cancellationToken);
        var folder = Path.GetDirectoryName(file)!;
        var found = new List<Guid>();
        var skipped = new List<string>();
        foreach (var entry in playlist.Entries)
        {
            if (Match(entry.Location, folder, songs) is { } id) found.Add(id);
            else skipped.Add(entry.Location);
        }

        if (found.Count == 0) return new PlaylistImport(null, 0, skipped);

        var name = playlist.Name ?? Path.GetFileNameWithoutExtension(file).Trim();
        if (name.Length == 0) name = Path.GetFileName(file); // a file called just ".m3u"
        if (name.Length > MaxPlaylistNameLength) name = name[..MaxPlaylistNameLength];
        return new PlaylistImport(await CreateAsync(name, found, cancellationToken), found.Count, skipped);
    }

    // Every address the library knows a song by, missing files included: their entries show as unavailable.
    private async Task<Dictionary<string, Guid>> SongsByAddressAsync(CancellationToken cancellationToken)
    {
        await using var db = new LibraryDbContext(_options);
        var sources = await db.MediaSources.AsNoTracking()
            .OrderBy(s => s.IsMissing).ThenBy(s => s.Uri)
            .Select(s => new { s.Uri, s.RecordingId })
            .ToListAsync(cancellationToken);

        // Windows does not tell file names apart by case; elsewhere two such names are two files.
        var songs = new Dictionary<string, Guid>(
            OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        foreach (var source in sources) songs.TryAdd(source.Uri, source.RecordingId); // a file that is there wins
        return songs;
    }

    private static Guid? Match(string location, string folder, Dictionary<string, Guid> songs)
    {
        IEnumerable<string> paths;
        if (location.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
        {
            if (!Uri.TryCreate(location, UriKind.Absolute, out var address) || !address.IsFile) return null;
            paths = [address.LocalPath];
        }
        else if (location.Contains("://")) return null; // a web address, or another kind this library cannot hold
        else
            // As written first: outside Windows a backslash may be part of a name. Else it separates folders, as in
            // playlists made on Windows.
            paths = [location, location.Replace('\\', '/')];

        foreach (var candidate in paths)
        {
            string uri;
            try
            {
                // Written the way the scanner writes addresses, whatever escaping the playlist used.
                uri = new Uri(Path.GetFullPath(candidate, folder)).AbsoluteUri;
            }
            catch (Exception ex) when (ex is ArgumentException or UriFormatException or PathTooLongException)
            {
                continue;
            }

            if (songs.TryGetValue(uri, out var id)) return id;
        }

        return null;
    }

    public async Task<PlaylistExport> ExportAsync(Guid playlistId, string path,
        CancellationToken cancellationToken = default)
    {
        var playlist = await GetPlaylistAsync(playlistId, cancellationToken)
                       ?? throw new InvalidOperationException("That playlist is not in the library.");
        var file = Path.GetFullPath(path);
        var folder = Path.GetDirectoryName(file)!;

        var entries = new List<M3uEntry>();
        var skipped = new List<string>();
        foreach (var track in playlist.Entries.Select(e => e.Track))
        {
            if (!Uri.TryCreate(track.MediaUri, UriKind.Absolute, out var address) || !address.IsFile
                || address.LocalPath.AsSpan().IndexOfAny('\r', '\n') >= 0)
            {
                skipped.Add(track.Title);
                continue;
            }

            var title = track.Artist is { } artist ? $"{artist} - {track.Title}" : track.Title;
            entries.Add(new M3uEntry(RelativeIfUnder(folder, address.LocalPath), title, track.Duration));
        }

        var text = M3u.Write(new M3uPlaylist(playlist.Summary.Name, entries));
        // Written beside and then moved over: a failed write never leaves half a playlist.
        var temporary = Path.Combine(folder, $".{Guid.NewGuid():N}.tmp");
        try
        {
            await File.WriteAllTextAsync(temporary, text, new UTF8Encoding(false), cancellationToken);
            File.Move(temporary, file, overwrite: true);
        }
        finally
        {
            File.Delete(temporary); // does nothing after the move
        }

        return new PlaylistExport(entries.Count, skipped);
    }

    // Relative paths keep working when the folder is copied elsewhere together with the playlist.
    private static string RelativeIfUnder(string folder, string path)
    {
        var relative = Path.GetRelativePath(folder, path);
        var outside = Path.IsPathRooted(relative) || relative == ".."
                                                  || relative.StartsWith(".." + Path.DirectorySeparatorChar);
        return outside ? path : relative;
    }
}