using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

using Shirabe.Core.Library;
using Shirabe.Library.Model;

namespace Shirabe.Library;

// Covers plugins found. Only a convenience: when the database cannot answer, the song simply has none.
public sealed partial class LocalLibrary : IPluginCovers
{
    public async Task<string?> FindCoverAsync(Guid recordingId, CancellationToken cancellationToken = default)
    {
        try
        {
            await using var db = new LibraryDbContext(_options);
            var row = await db.PluginCovers.AsNoTracking()
                .FirstOrDefaultAsync(c => c.RecordingId == recordingId, cancellationToken);
            return row is null ? null : CachedCover(row);
        }
        catch (SqliteException)
        {
            return null;
        }
    }

    public async Task RememberCoverAsync(Guid recordingId, string pluginId, string url, string? sha256,
        CancellationToken cancellationToken = default)
    {
        try
        {
            await using var db = new LibraryDbContext(_options);
            if (!await db.Recordings.AnyAsync(r => r.Id == recordingId, cancellationToken)) return;

            var row = await db.PluginCovers.FirstOrDefaultAsync(c => c.RecordingId == recordingId, cancellationToken);
            if (row is null)
                db.PluginCovers.Add(new PluginCover { RecordingId = recordingId, PluginId = pluginId, Url = url, Sha256 = sha256 });
            else (row.PluginId, row.Url, row.Sha256) = (pluginId, url, sha256);
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is SqliteException or DbUpdateException)
        {
            // Not remembered: the plugin is asked again next time.
        }
    }

    public async Task ForgetCoversAsync(string pluginId, CancellationToken cancellationToken = default)
    {
        await using var db = new LibraryDbContext(_options);
        await db.PluginCovers.Where(c => c.PluginId == pluginId).ExecuteDeleteAsync(cancellationToken);
    }

    /// <summary>Gives songs with no cover of their own, and no linked one, the picture remembered for them.</summary>
    private async Task<List<TrackSummary>> WithPluginCoversAsync(LibraryDbContext db, List<TrackSummary> tracks,
        CancellationToken cancellationToken)
    {
        var rows = await db.PluginCovers.AsNoTracking().ToDictionaryAsync(c => c.RecordingId, cancellationToken);
        if (rows.Count == 0) return tracks;

        for (var i = 0; i < tracks.Count; i++)
            if (tracks[i] is { ArtworkPath: null, CoverUrl: null } track &&
                rows.TryGetValue(track.RecordingId, out var row) && CachedCover(row) is { } path)
                tracks[i] = track with { ArtworkPath = path };

        return tracks;
    }

    private string? CachedCover(PluginCover row) =>
        _artwork.Find(CoverKey(row.Url, row.Sha256)) is { } cached ? _artwork.PathOf(cached) : null;
}