using Microsoft.EntityFrameworkCore;

using Shirabe.Core.Library;
using Shirabe.Core.Playlists;
using Shirabe.Library.Model;

namespace Shirabe.Library;

// The person's playlists. Like custom fields, these tables are never written by the scanner.
public sealed partial class LocalLibrary : IPlaylistStore
{
    private const int MaxPlaylistNameLength = 200;
    private const int MaxPlaylistDescriptionLength = 2000;
    private const int MaxPlaylistCoverSize = 10 * 1024 * 1024;

    public event EventHandler? PlaylistsChanged;

    public async Task<IReadOnlyList<PlaylistSummary>> GetPlaylistsAsync(CancellationToken cancellationToken = default)
    {
        await using var db = new LibraryDbContext(_options);
        var playlists = await db.Playlists.AsNoTracking().ToListAsync(cancellationToken);
        var entries = (await db.PlaylistEntries.AsNoTracking().ToListAsync(cancellationToken))
            .ToLookup(e => e.PlaylistId);
        var songs = await LoadPlaylistSongsAsync(db, db.PlaylistEntries, cancellationToken);
        // The whole library, so only read when there is a smart playlist to fill.
        var smart = playlists.Any(p => p.Rules is not null) ? await LoadSmartLibraryAsync(db, cancellationToken) : null;

        return
        [
            .. playlists.Select(p => p.Rules is null
                    ? Summarize(p, ToEntries(entries[p.Id], songs))
                    : FillSmart(p, smart!).Summary)
                .OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(p => p.Id),
        ];
    }

    public async Task<PlaylistDetails?> GetPlaylistAsync(Guid playlistId,
        CancellationToken cancellationToken = default)
    {
        await using var db = new LibraryDbContext(_options);
        var playlist = await db.Playlists.AsNoTracking()
            .SingleOrDefaultAsync(p => p.Id == playlistId, cancellationToken);
        if (playlist is null) return null;
        if (playlist.Rules is not null) return FillSmart(playlist, await LoadSmartLibraryAsync(db, cancellationToken));

        var own = db.PlaylistEntries.Where(e => e.PlaylistId == playlistId);
        var rows = await own.AsNoTracking().ToListAsync(cancellationToken);
        var entries = ToEntries(rows, await LoadPlaylistSongsAsync(db, own, cancellationToken));
        return new PlaylistDetails(Summarize(playlist, entries), entries);
    }

    public async Task<Guid> CreateAsync(string name, IReadOnlyList<Guid>? recordingIds = null,
        CancellationToken cancellationToken = default)
    {
        return await InsertPlaylistAsync(RequirePlaylistName(name), null, null, recordingIds, cancellationToken);
    }

    public async Task<Guid> CreateSmartAsync(string name, SmartRules rules,
        CancellationToken cancellationToken = default)
    {
        return await InsertPlaylistAsync(RequirePlaylistName(name), null, null, null, cancellationToken,
            rules.ToJson());
    }

    public async Task SetRulesAsync(Guid playlistId, SmartRules rules, CancellationToken cancellationToken = default)
    {
        await using var db = new LibraryDbContext(_options);
        var playlist = await FindSmartPlaylistAsync(db, playlistId, cancellationToken);
        playlist.Rules = rules.ToJson();
        playlist.ModifiedUtcTicks = DateTime.UtcNow.Ticks;
        await db.SaveChangesAsync(cancellationToken);

        OnPlaylistsChanged();
    }

    public async Task SetChoiceAsync(Guid playlistId, Guid recordingId, SongChoice choice,
        CancellationToken cancellationToken = default)
    {
        await using var db = new LibraryDbContext(_options);
        var playlist = await FindSmartPlaylistAsync(db, playlistId, cancellationToken);
        await RequireRecordingsAsync(db, [recordingId], cancellationToken);
        var row = await db.SmartPlaylistChoices.SingleOrDefaultAsync(
            c => c.PlaylistId == playlistId && c.RecordingId == recordingId, cancellationToken);
        var now = DateTime.UtcNow.Ticks;

        if (choice == SongChoice.None)
        {
            if (row is null) return;
            db.SmartPlaylistChoices.Remove(row);
        }
        else
        {
            var pinned = choice == SongChoice.Pinned;
            if (row?.IsPinned == pinned) return; // pinning again keeps its place
            if (row is null)
                db.SmartPlaylistChoices.Add(
                    row = new SmartPlaylistChoice { PlaylistId = playlistId, RecordingId = recordingId });
            row.IsPinned = pinned;
            row.ChosenUtcTicks = now;
        }

        playlist.ModifiedUtcTicks = now;
        await db.SaveChangesAsync(cancellationToken);

        OnPlaylistsChanged();
    }

    // Everything at once, so that a new playlist is never seen half made.
    private async Task<Guid> InsertPlaylistAsync(string name, string? description, string? coverFile,
        IReadOnlyList<Guid>? recordingIds, CancellationToken cancellationToken, string? rules = null)
    {
        var now = DateTime.UtcNow.Ticks;
        var playlist = new Playlist
        {
            Name = name,
            Description = description,
            CoverFile = coverFile,
            Rules = rules,
            CreatedUtcTicks = now,
            ModifiedUtcTicks = now,
        };

        await using var db = new LibraryDbContext(_options);
        await RequireRecordingsAsync(db, recordingIds ?? [], cancellationToken);
        playlist.Entries.AddRange((recordingIds ?? []).Select((id, position) =>
            new PlaylistEntry { RecordingId = id, Position = position }));
        db.Playlists.Add(playlist);
        await db.SaveChangesAsync(cancellationToken);

        OnPlaylistsChanged();
        return playlist.Id;
    }

    public async Task UpdateAsync(Guid playlistId, string name, string? description,
        CancellationToken cancellationToken = default)
    {
        var newName = RequirePlaylistName(name);
        var newDescription = string.IsNullOrWhiteSpace(description) ? null : description.Trim();
        if (newDescription is { Length: > MaxPlaylistDescriptionLength })
            throw new ArgumentException("The description is too long.", nameof(description));

        await using var db = new LibraryDbContext(_options);
        var playlist = await FindPlaylistAsync(db, playlistId, cancellationToken);
        playlist.Name = newName;
        playlist.Description = newDescription;
        playlist.ModifiedUtcTicks = DateTime.UtcNow.Ticks;
        await db.SaveChangesAsync(cancellationToken);

        OnPlaylistsChanged();
    }

    public async Task SetCoverAsync(Guid playlistId, string? imagePath,
        CancellationToken cancellationToken = default)
    {
        await using var db = new LibraryDbContext(_options);
        var playlist = await FindPlaylistAsync(db, playlistId, cancellationToken);
        playlist.CoverFile = imagePath is null ? null : await StoreCoverAsync(imagePath, cancellationToken);
        playlist.ModifiedUtcTicks = DateTime.UtcNow.Ticks;
        await db.SaveChangesAsync(cancellationToken);

        OnPlaylistsChanged();
    }

    private async Task<string> StoreCoverAsync(string path, CancellationToken cancellationToken)
    {
        if (new FileInfo(path).Length > MaxPlaylistCoverSize)
            throw new InvalidDataException("The picture is larger than 10 MB.");

        return StoreCover(await File.ReadAllBytesAsync(path, cancellationToken));
    }

    private string StoreCover(byte[] image)
    {
        if (image.Length > MaxPlaylistCoverSize) throw new InvalidDataException("The picture is larger than 10 MB.");

        return _artwork.Save(image) ?? throw new InvalidDataException("The file is not a picture that can be shown.");
    }

    public async Task DeleteAsync(Guid playlistId, CancellationToken cancellationToken = default)
    {
        await using var db = new LibraryDbContext(_options);
        // The database removes the entries with it (cascade).
        if (await db.Playlists.Where(p => p.Id == playlistId).ExecuteDeleteAsync(cancellationToken) > 0)
            OnPlaylistsChanged();
    }

    public async Task<IReadOnlyList<Guid>> AddAsync(Guid playlistId, IReadOnlyList<Guid> recordingIds,
        bool allowDuplicates, CancellationToken cancellationToken = default)
    {
        await using var db = new LibraryDbContext(_options);
        var playlist = await FindPlaylistAsync(db, playlistId, cancellationToken, withEntries: true);
        RefuseSmart(playlist);
        await RequireRecordingsAsync(db, recordingIds, cancellationToken);

        var present = playlist.Entries.Select(e => e.RecordingId).ToHashSet();
        var position = playlist.Entries.Count == 0 ? 0 : playlist.Entries.Max(e => e.Position) + 1;
        var skipped = new List<Guid>();
        var added = 0;
        foreach (var id in recordingIds)
        {
            // Also catches a song given twice in one call.
            if (!present.Add(id) && !allowDuplicates)
            {
                skipped.Add(id);
                continue;
            }

            db.PlaylistEntries.Add(new PlaylistEntry
            {
                PlaylistId = playlistId,
                RecordingId = id,
                Position = position++,
            });
            added++;
        }

        if (added > 0)
        {
            playlist.ModifiedUtcTicks = DateTime.UtcNow.Ticks;
            await db.SaveChangesAsync(cancellationToken);
            OnPlaylistsChanged();
        }

        return skipped;
    }

    public async Task RemoveEntryAsync(Guid playlistId, Guid entryId, CancellationToken cancellationToken = default)
    {
        await using var db = new LibraryDbContext(_options);
        var playlist = await db.Playlists.Include(p => p.Entries)
            .SingleOrDefaultAsync(p => p.Id == playlistId, cancellationToken);
        if (playlist is not null) RefuseSmart(playlist);
        var entry = playlist?.Entries.SingleOrDefault(e => e.Id == entryId);
        if (playlist is null || entry is null) return;

        var remaining = InOrder(playlist.Entries);
        remaining.Remove(entry);
        db.PlaylistEntries.Remove(entry);
        await SaveOrderAsync(db, playlist, remaining, cancellationToken);
    }

    public async Task MoveEntryAsync(Guid playlistId, Guid entryId, int newIndex,
        CancellationToken cancellationToken = default)
    {
        await using var db = new LibraryDbContext(_options);
        var playlist = await FindPlaylistAsync(db, playlistId, cancellationToken, withEntries: true);
        RefuseSmart(playlist);
        var order = InOrder(playlist.Entries);
        var entry = order.SingleOrDefault(e => e.Id == entryId)
                    ?? throw new InvalidOperationException("That song is not in the playlist.");

        var target = Math.Clamp(newIndex, 0, order.Count - 1);
        if (order.IndexOf(entry) == target) return;

        order.Remove(entry);
        order.Insert(target, entry);
        await SaveOrderAsync(db, playlist, order, cancellationToken);
    }

    private async Task SaveOrderAsync(LibraryDbContext db, Playlist playlist, List<PlaylistEntry> order,
        CancellationToken cancellationToken)
    {
        for (var i = 0; i < order.Count; i++) order[i].Position = i;
        playlist.ModifiedUtcTicks = DateTime.UtcNow.Ticks;
        await db.SaveChangesAsync(cancellationToken);
        OnPlaylistsChanged();
    }

    private static List<PlaylistEntry> InOrder(IEnumerable<PlaylistEntry> entries) =>
        [.. entries.OrderBy(e => e.Position).ThenBy(e => e.Id)];

    // The songs of these entries by recording id, whether their files are there or not.
    private async Task<Dictionary<Guid, (TrackSummary Track, bool IsAvailable)>> LoadPlaylistSongsAsync(
        LibraryDbContext db, IQueryable<PlaylistEntry> entries, CancellationToken cancellationToken)
    {
        var recordings = db.Recordings.Where(r => entries.Any(e => e.RecordingId == r.Id));
        var available = (await recordings.Where(r => r.Sources.Any(s => !s.IsMissing)).Select(r => r.Id)
            .ToListAsync(cancellationToken)).ToHashSet();
        var tracks = await LoadTracksAsync(db, await ResolveDocumentsAsync(db, cancellationToken), cancellationToken,
            recordings);
        return tracks.ToDictionary(t => t.RecordingId, t => (t, available.Contains(t.RecordingId)));
    }

    private static List<PlaylistEntrySummary> ToEntries(IEnumerable<PlaylistEntry> rows,
        Dictionary<Guid, (TrackSummary Track, bool IsAvailable)> songs) =>
    [
        .. InOrder(rows).Select(e =>
            new PlaylistEntrySummary(e.Id, songs[e.RecordingId].Track, songs[e.RecordingId].IsAvailable)),
    ];

    private PlaylistSummary Summarize(Playlist playlist, List<PlaylistEntrySummary> entries) => new(
        playlist.Id,
        playlist.Name,
        playlist.Description,
        playlist.CoverFile is { } cover
            ? _artwork.PathOf(cover)
            : entries.Where(e => e.IsAvailable).Select(e => e.Track.ArtworkPath).FirstOrDefault(p => p is not null),
        entries.Count,
        entries.Aggregate(TimeSpan.Zero, (sum, e) => sum + (e.Track.Duration ?? TimeSpan.Zero)),
        playlist.CoverFile is not null,
        playlist.Rules is not null);

    private static async Task<Playlist> FindPlaylistAsync(LibraryDbContext db, Guid playlistId,
        CancellationToken cancellationToken, bool withEntries = false)
    {
        IQueryable<Playlist> playlists = withEntries ? db.Playlists.Include(p => p.Entries) : db.Playlists;
        return await playlists.SingleOrDefaultAsync(p => p.Id == playlistId, cancellationToken)
               ?? throw new InvalidOperationException("That playlist is not in the library.");
    }

    private static async Task<Playlist> FindSmartPlaylistAsync(LibraryDbContext db, Guid playlistId,
        CancellationToken cancellationToken)
    {
        var playlist = await FindPlaylistAsync(db, playlistId, cancellationToken);
        return playlist.Rules is not null
            ? playlist
            : throw new InvalidOperationException("That is not a smart playlist.");
    }

    private static void RefuseSmart(Playlist playlist)
    {
        if (playlist.Rules is not null)
            throw new InvalidOperationException("The songs of a smart playlist come from its rules.");
    }

    private static async Task RequireRecordingsAsync(LibraryDbContext db, IReadOnlyList<Guid> recordingIds,
        CancellationToken cancellationToken)
    {
        var wanted = recordingIds.Distinct().ToList();
        if (await db.Recordings.CountAsync(r => wanted.Contains(r.Id), cancellationToken) != wanted.Count)
            throw new InvalidOperationException("That song is not in the library.");
    }

    private static string RequirePlaylistName(string name)
    {
        var trimmed = name.Trim();
        return trimmed.Length is > 0 and <= MaxPlaylistNameLength
            ? trimmed
            : throw new ArgumentException("A playlist needs a name that is not too long.", nameof(name));
    }

    private void OnPlaylistsChanged() => PlaylistsChanged?.Invoke(this, EventArgs.Empty);
}