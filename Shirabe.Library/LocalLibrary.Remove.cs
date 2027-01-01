using Microsoft.EntityFrameworkCore;

namespace Shirabe.Library;

public sealed partial class LocalLibrary
{
    public async Task RemoveAsync(IReadOnlyCollection<Guid> recordingIds,
        CancellationToken cancellationToken = default)
    {
        var ids = recordingIds.ToList();

        await using var db = new LibraryDbContext(_options);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        var entries = db.PlaylistEntries.Where(e => ids.Contains(e.RecordingId));
        var changed = await entries.Select(e => e.PlaylistId).Distinct().ToListAsync(cancellationToken);

        // The database refuses to delete a song that personal data hangs off; the person asked for both to go.
        await entries.ExecuteDeleteAsync(cancellationToken);
        await db.SmartPlaylistChoices.Where(c => ids.Contains(c.RecordingId)).ExecuteDeleteAsync(cancellationToken);
        await db.MetadataEntries.Where(m => ids.Contains(m.RecordingId)).ExecuteDeleteAsync(cancellationToken);
        await db.MetadataDocuments.Where(d => ids.Contains(d.RecordingId)).ExecuteDeleteAsync(cancellationToken);
        await db.Plays.Where(p => p.RecordingId != null && ids.Contains(p.RecordingId.Value))
            .ExecuteDeleteAsync(cancellationToken);
        await db.RecordingSections.Where(r => ids.Contains(r.RecordingId)).ExecuteDeleteAsync(cancellationToken);
        await db.ArtistCredits.Where(c => c.RecordingId != null && ids.Contains(c.RecordingId.Value))
            .ExecuteDeleteAsync(cancellationToken);
        // Its files, places on albums and plugin cover go with it (cascade).
        await db.Recordings.Where(r => ids.Contains(r.Id)).ExecuteDeleteAsync(cancellationToken);

        // Albums and artists that are left with no song. shortcut: their cover pictures stay in the artwork folder,
        // which other rows may share; clear unused ones when it grows enough to matter.
        await db.ArtistCredits
            .Where(c => c.ReleaseId != null && !db.ReleaseTracks.Any(t => t.ReleaseId == c.ReleaseId))
            .ExecuteDeleteAsync(cancellationToken);
        await db.Releases.Where(r => !r.Tracks.Any()).ExecuteDeleteAsync(cancellationToken);
        await db.Artists.Where(a => !db.ArtistCredits.Any(c => c.ArtistId == a.Id))
            .ExecuteDeleteAsync(cancellationToken);

        // Positions in a playlist have no gaps.
        var now = DateTime.UtcNow.Ticks;
        foreach (var playlist in await db.Playlists.Include(p => p.Entries).Where(p => changed.Contains(p.Id))
                     .ToListAsync(cancellationToken))
        {
            var position = 0;
            foreach (var entry in InOrder(playlist.Entries)) entry.Position = position++;
            playlist.ModifiedUtcTicks = now;
        }

        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        // Smart playlists have no entries to tell by, so any of them may have lost a song.
        if (changed.Count > 0 || await db.Playlists.AnyAsync(p => p.Rules != null, cancellationToken))
            OnPlaylistsChanged();
    }
}