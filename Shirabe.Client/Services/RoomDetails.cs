using Shirabe.Core.Library;
using Shirabe.Core.Metadata;
using Shirabe.Rooms;

namespace Shirabe.Client.Services;

/// <summary>What a room tells of a song to those with no copy of it.</summary>
public static class RoomDetails
{
    /// <summary>
    /// The file's tags and the song's valid documents, never the personal layer; null when there is nothing to tell.
    /// </summary>
    public static async Task<SongDetails?> ReadAsync(IFileTags fileTags, IDocumentStore documents, TrackSummary track)
    {
        var tags = new List<RoomTag>();
        var kept = new List<string>();
        try
        {
            tags.AddRange((await fileTags.ReadFileTagsAsync(track.RecordingId))
                // The embedded document holds every layer, the personal one too: documents go one by one below.
                .Where(t => t.Group == FileTag.TagsGroup &&
                            !t.Name.Contains("SHIRABE_METADATA", StringComparison.OrdinalIgnoreCase))
                .Take(RoomLimits.MaxTags)
                .Select(t => new RoomTag(Cut(t.Name, RoomLimits.MaxText), Cut(t.Value, RoomLimits.MaxTagValue))));
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            // No file, or one that can no longer be read: the song goes without.
        }

        try
        {
            var room = RoomLimits.MaxDocumentChars;
            foreach (var document in await documents.GetDocumentsAsync(track.RecordingId))
            {
                if (!document.IsValid || document.Layer == "personal" || document.Json.Length > room ||
                    kept.Count == RoomLimits.MaxDocuments) continue;
                kept.Add(document.Json);
                room -= document.Json.Length;
            }
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            // A broken database must not stop the room.
        }

        return tags.Count == 0 && kept.Count == 0 ? null : new SongDetails(tags, kept);
    }

    private static string Cut(string text, int max) => text.Length > max ? text[..max] : text;
}
