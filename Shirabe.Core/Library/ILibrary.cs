using System.Collections.ObjectModel;

using Shirabe.Metadata;

namespace Shirabe.Core.Library;

/// <summary>What the UI needs to know about a library. The local SQLite library is the only implementation so far.</summary>
public interface ILibrary
{
    /// <summary>All playable recordings, sorted by title. Recordings whose files are missing are left out.</summary>
    Task<IReadOnlyList<TrackSummary>> GetTracksAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Albums with at least one playable recording, in no particular order: the releases of the tags, plus what metadata
    /// documents name for songs that have none. Songs with neither are not in it.
    /// </summary>
    Task<IReadOnlyList<AlbumSummary>> GetAlbumsAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Everyone who is a main or featured artist of a playable recording, or the artist of an album, in no particular order.
    /// </summary>
    Task<IReadOnlyList<ArtistSummary>> GetArtistsAsync(CancellationToken cancellationToken = default);
}

/// <summary>An artist of the library, known by name.</summary>
/// <param name="Albums">The albums whose artist (or one of whose artists) this is.</param>
/// <param name="OtherSongs">The songs crediting this artist that are on none of those albums, sorted by title.</param>
public sealed record ArtistSummary(
    string Name,
    IReadOnlyList<AlbumSummary> Albums,
    IReadOnlyList<TrackSummary> OtherSongs)
{
    /// <summary>A cover to show for the artist: of an album, else of a song; null when there is none.</summary>
    public string? ArtworkPath => Albums.Select(a => a.ArtworkPath).Concat(OtherSongs.Select(t => t.ArtworkPath))
        .FirstOrDefault(path => path is not null);
}

/// <param name="Id">
/// The release's id; for an album only documents name, one derived from its name and artist, which changes with them and
/// so must not be stored.
/// </param>
/// <param name="Title">The metadata documents' album name when every song resolves to the same one, otherwise the tags'.</param>
/// <param name="Artist">The album artist: from the tags, or from the documents for an album only they name.</param>
/// <param name="Tracks">The playable songs in disc and track order; never empty.</param>
public sealed record AlbumSummary(
    Guid Id,
    string Title,
    string? Artist,
    int? Year,
    IReadOnlyList<AlbumTrack> Tracks)
{
    /// <summary>The artists <see cref="Artist"/> joins, one by one.</summary>
    public IReadOnlyList<CreditedArtist> Artists { get; init; } = [];

    /// <summary>The cover of the first song that has one.</summary>
    public string? ArtworkPath => Tracks.Select(t => t.Track.ArtworkPath).FirstOrDefault(path => path is not null);

    /// <summary>When its newest song was added; null when none has a date.</summary>
    public DateTimeOffset? AddedAt => Tracks.Max(t => t.Track.AddedAt);
}

public sealed record AlbumTrack(TrackSummary Track, int? DiscNumber, int? TrackNumber);

/// <param name="MediaUri">Where to open the audio from, e.g. <c>file:///C:/Music/a.flac</c>.</param>
/// <param name="ArtworkPath">Full path of the cover image, or null when the file has no embedded cover.</param>
/// <param name="CoverUrl">https address of the front cover named by a metadata document, or null.</param>
/// <param name="LinkUrl">https address of a page about the recording named by a metadata document, with its <paramref name="LinkLabel"/>.</param>
public sealed record TrackSummary(
    Guid RecordingId,
    string Title,
    string? Artist,
    string? Album,
    TimeSpan? Duration,
    string MediaUri,
    string? ArtworkPath = null,
    string? CoverUrl = null,
    string? LinkUrl = null,
    string? LinkLabel = null,
    string? CoverSha256 = null)
{
    private readonly ValueList<CreditedArtist> _artists = new([]);
    private readonly ValueList<VideoLink> _videos = new([]);

    /// <summary>The place on <see cref="Album"/>, if known.</summary>
    public int? DiscNumber { get; init; }

    public int? TrackNumber { get; init; }

    /// <summary>When the song came into the library; null when that was not stored, or outside the library.</summary>
    public DateTimeOffset? AddedAt { get; init; }

    /// <summary>The artists <see cref="Artist"/> joins, main and featured, one by one; empty for a song outside the library.</summary>
    public IReadOnlyList<CreditedArtist> Artists
    {
        get => _artists;
        init => _artists = new ValueList<CreditedArtist>(value);
    }

    /// <summary>The <c>https</c> videos a metadata document links to, best first.</summary>
    public IReadOnlyList<VideoLink> Videos
    {
        get => _videos;
        init => _videos = new ValueList<VideoLink>(value);
    }

    // Equal when the items are: an ordinary list would make two reads of one song differ.
    private sealed class ValueList<T>(IReadOnlyList<T> items) : ReadOnlyCollection<T>([.. items]), IEquatable<ValueList<T>>
    {
        public bool Equals(ValueList<T>? other) => other is not null && this.SequenceEqual(other);

        public override bool Equals(object? obj) => Equals(obj as ValueList<T>);

        public override int GetHashCode() => Count;
    }
}

/// <summary>Videos that metadata documents link to (standard, section 7). Downloading is always the caller's decision.</summary>
public interface IVideoLinks
{
    /// <summary>The path of the video at <paramref name="url"/> if it was downloaded before, else null. Nothing is fetched.</summary>
    string? Find(string url, string? sha256);

    /// <summary>
    /// The path of the video, downloading it first unless it was downloaded before; null when it cannot be had (no https,
    /// a failed or oversized download, a hash that does not match). Whether it can be played is not checked.
    /// </summary>
    /// <param name="progress">Told how much has arrived, 0 to 1, when the server says how much there is.</param>
    Task<string?> FetchAsync(string url, string? sha256, IProgress<double>? progress = null,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Covers that plugins found for songs with none of their own, remembered per song. The pictures themselves are fetched and
/// kept as linked ones are (<see cref="IArtworkLinks"/>).
/// </summary>
public interface IPluginCovers
{
    /// <summary>The path of the picture remembered for the song, or null when none is or it is no longer on this computer.</summary>
    Task<string?> FindCoverAsync(Guid recordingId, CancellationToken cancellationToken = default);

    /// <summary>Remembers where the song's cover came from, replacing what was remembered. A song outside the library is skipped.</summary>
    Task RememberCoverAsync(Guid recordingId, string pluginId, string url, string? sha256,
        CancellationToken cancellationToken = default);

    /// <summary>Forgets every cover this plugin gave.</summary>
    Task ForgetCoversAsync(string pluginId, CancellationToken cancellationToken = default);
}

/// <summary>Pictures that metadata documents link to (standard, section 7). Fetching is always the caller's decision.</summary>
public interface IArtworkLinks
{
    /// <summary>
    /// The path of the picture at <paramref name="url"/>, downloading it first unless it was downloaded before; null when it
    /// cannot be had (no https, a failed or oversized download, a hash that does not match, not an image).
    /// </summary>
    Task<string?> FetchAsync(string url, string? sha256, CancellationToken cancellationToken = default);
}