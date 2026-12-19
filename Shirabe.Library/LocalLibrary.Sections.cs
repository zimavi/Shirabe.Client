using Microsoft.EntityFrameworkCore;

using Shirabe.Core.Library;
using Shirabe.Core.Playback;
using Shirabe.Library.Model;

namespace Shirabe.Library;

public sealed partial class LocalLibrary : ISectionStore
{
    public async Task<PlaybackSection?> GetSectionAsync(Guid recordingId, CancellationToken cancellationToken = default)
    {
        await using var db = new LibraryDbContext(_options);
        var row = await db.RecordingSections.AsNoTracking()
            .FirstOrDefaultAsync(s => s.RecordingId == recordingId, cancellationToken);
        return row is null
            ? null
            : new PlaybackSection(TimeSpan.FromMilliseconds(row.StartMs), TimeSpan.FromMilliseconds(row.EndMs), row.Enabled);
    }

    public async Task SetSectionAsync(Guid recordingId, PlaybackSection section,
        CancellationToken cancellationToken = default)
    {
        var (start, end) = ((long)section.Start.TotalMilliseconds, (long)section.End.TotalMilliseconds);

        await using var db = new LibraryDbContext(_options);
        if (!await db.Recordings.AnyAsync(r => r.Id == recordingId, cancellationToken)) return;

        var row = await db.RecordingSections.FirstOrDefaultAsync(s => s.RecordingId == recordingId, cancellationToken);
        if (row is null)
        {
            row = new RecordingSection { RecordingId = recordingId };
            db.RecordingSections.Add(row);
        }

        (row.StartMs, row.EndMs, row.Enabled) = (start, end, section.Enabled);
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task ClearSectionAsync(Guid recordingId, CancellationToken cancellationToken = default)
    {
        await using var db = new LibraryDbContext(_options);
        await db.RecordingSections.Where(s => s.RecordingId == recordingId).ExecuteDeleteAsync(cancellationToken);
    }
}