using System.Text.Json;

using Microsoft.EntityFrameworkCore;

using Shirabe.Core.Library;
using Shirabe.Core.Playlists;
using Shirabe.Library.Model;
using Shirabe.Metadata;

namespace Shirabe.Library;

// Filling smart playlists: what their rules can test is read here, the matching is in Shirabe.Core.
public sealed partial class LocalLibrary
{
    private sealed record SmartLibrary(
        IReadOnlyList<SmartSong> Songs,
        IReadOnlyList<FieldDefinition> Definitions,
        ILookup<Guid, SmartPlaylistChoice> Choices);

    public event EventHandler? SmartSongsChanged;

    private void OnSmartSongsChanged() => SmartSongsChanged?.Invoke(this, EventArgs.Empty);

    public async Task<SmartPreview> PreviewAsync(Guid? playlistId, CancellationToken cancellationToken = default)
    {
        await using var db = new LibraryDbContext(_options);
        var library = await LoadSmartLibraryAsync(db, cancellationToken);
        return new SmartPreview(library.Definitions, rules =>
            [.. Select(rules, playlistId, library).Select(s => s.Track)]);
    }

    private static IReadOnlyList<SmartSong> Select(SmartRules rules, Guid? playlistId, SmartLibrary library)
    {
        var choices = playlistId is { } id
            ? library.Choices[id].OrderBy(c => c.ChosenUtcTicks).ThenBy(c => c.Id).ToList()
            : [];
        return SmartPlaylist.Songs(rules, library.Songs, library.Definitions,
            [.. choices.Where(c => c.IsPinned).Select(c => c.RecordingId)],
            choices.Where(c => !c.IsPinned).Select(c => c.RecordingId).ToHashSet(),
            DateTimeOffset.Now, playlistId?.GetHashCode() ?? 0);
    }

    private async Task<SmartLibrary> LoadSmartLibraryAsync(LibraryDbContext db, CancellationToken cancellationToken)
    {
        var documents = await ResolveDocumentsAsync(db, cancellationToken);
        var tracks = await LoadTracksAsync(db, documents, cancellationToken, db.Recordings);
        var available = (await db.Recordings.Where(r => r.Sources.Any(s => !s.IsMissing)).Select(r => r.Id)
            .ToListAsync(cancellationToken)).ToHashSet();
        // As on the Albums page: the year of the tags, else the one a document names.
        var years = (await db.ReleaseTracks.Where(t => t.Release.Year != null)
                .Select(t => new { t.RecordingId, t.Release.Year }).ToListAsync(cancellationToken))
            .DistinctBy(t => t.RecordingId).ToDictionary(t => t.RecordingId, t => t.Year);
        var plays = await db.Plays.Where(p => p.RecordingId != null).GroupBy(p => p.RecordingId!.Value)
            .Select(g => new { g.Key, Count = g.Count(), Last = g.Max(p => p.StartedUtcTicks) })
            .ToDictionaryAsync(p => p.Key, cancellationToken);
        var fields = (await db.MetadataEntries.AsNoTracking().Where(e => e.Layer == MetadataLayers.Personal)
                .ToListAsync(cancellationToken))
            .GroupBy(e => e.RecordingId)
            .ToDictionary(g => g.Key, g => (IReadOnlyDictionary<string, JsonElement>)g.ToDictionary(
                e => e.Key, e => JsonSerializer.Deserialize<JsonElement>(e.ValueJson)));

        var songs = tracks.Select(t =>
        {
            var played = plays.GetValueOrDefault(t.RecordingId);
            return new SmartSong(t,
                years.GetValueOrDefault(t.RecordingId) ?? documents.GetValueOrDefault(t.RecordingId)?.Year,
                played?.Count ?? 0,
                played is null ? null : new DateTimeOffset(played.Last, TimeSpan.Zero),
                fields.GetValueOrDefault(t.RecordingId),
                available.Contains(t.RecordingId));
        }).ToList();

        return new SmartLibrary(songs, await GetDefinitionsAsync(cancellationToken),
            (await db.SmartPlaylistChoices.AsNoTracking().ToListAsync(cancellationToken))
            .ToLookup(c => c.PlaylistId));
    }

    private PlaylistDetails FillSmart(Playlist playlist, SmartLibrary library)
    {
        SmartRules? rules = null;
        try
        {
            rules = SmartRules.FromJson(playlist.Rules!);
        }
        catch (InvalidDataException)
        {
            // Written by a newer version: shown empty, and left as it is stored.
        }

        var choices = library.Choices[playlist.Id].OrderBy(c => c.ChosenUtcTicks).ThenBy(c => c.Id).ToList();
        List<Guid> pinned = [.. choices.Where(c => c.IsPinned).Select(c => c.RecordingId)];
        var excluded = choices.Where(c => !c.IsPinned).Select(c => c.RecordingId).ToHashSet();

        List<PlaylistEntrySummary> entries = rules is null
            ? []
            :
            [
                .. Select(rules, playlist.Id, library)
                    .Select(s => new PlaylistEntrySummary(s.Track.RecordingId, s.Track, s.IsAvailable)),
            ];

        return new PlaylistDetails(Summarize(playlist, entries), entries)
        {
            Rules = rules,
            Pinned = pinned,
            Excluded = [.. library.Songs.Where(s => excluded.Contains(s.Track.RecordingId)).Select(s => s.Track)],
        };
    }
}