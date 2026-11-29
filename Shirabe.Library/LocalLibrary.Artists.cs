using Shirabe.Core.Library;

namespace Shirabe.Library;

public sealed partial class LocalLibrary
{
    public async Task<IReadOnlyList<ArtistSummary>> GetArtistsAsync(CancellationToken cancellationToken = default)
    {
        await using var db = new LibraryDbContext(_options);
        var documents = await ResolveDocumentsAsync(db, cancellationToken);
        var tracks = await LoadTracksAsync(db, documents, cancellationToken);
        var albums = await LoadAlbumsAsync(db, documents, tracks, cancellationToken);

        // By name, not by the id of a row: documents know artists by name only. Two artists of one name are one here.
        var artists = new Dictionary<string, ArtistDraft>(StringComparer.OrdinalIgnoreCase);

        ArtistDraft Draft(string name)
        {
            if (!artists.TryGetValue(name, out var draft)) artists[name] = draft = new ArtistDraft(name);
            return draft;
        }

        foreach (var album in albums)
            foreach (var credit in album.Artists)
            {
                var artist = Draft(credit.Name);
                artist.Albums.Add(album);
                artist.OnAlbums.UnionWith(album.Tracks.Select(t => t.Track.RecordingId));
            }

        foreach (var track in tracks) // already sorted by title
            foreach (var name in track.Artists.Select(a => a.Name).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                var artist = Draft(name);
                if (!artist.OnAlbums.Contains(track.RecordingId)) artist.OtherSongs.Add(track);
            }

        return [.. artists.Values.Select(a => new ArtistSummary(a.Name, [.. a.Albums.Distinct()], a.OtherSongs))];
    }

    /// <summary>An artist while their albums and songs are being collected.</summary>
    private sealed record ArtistDraft(string Name)
    {
        public List<AlbumSummary> Albums { get; } = [];

        public List<TrackSummary> OtherSongs { get; } = [];

        public HashSet<Guid> OnAlbums { get; } = [];
    }
}