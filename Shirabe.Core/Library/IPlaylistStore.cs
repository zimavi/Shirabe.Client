using Shirabe.Core.Playlists;
using Shirabe.Metadata;

namespace Shirabe.Core.Library;

/// <summary>
/// The person's playlists. A song stays in a playlist when its file goes missing; it is only reported as unavailable.
/// Entries are addressed by their own ids, because a song can be in a playlist more than once.
/// </summary>
public interface IPlaylistStore
{
    /// <summary>Raised after a playlist was created, changed or deleted, possibly not on the UI thread.</summary>
    event EventHandler? PlaylistsChanged;

    /// <summary>
    /// Raised when something rules test changed (history, custom fields, a scan), so that smart playlists may hold other
    /// songs now; possibly not on the UI thread.
    /// </summary>
    event EventHandler? SmartSongsChanged;

    /// <summary>All playlists, sorted by name.</summary>
    Task<IReadOnlyList<PlaylistSummary>> GetPlaylistsAsync(CancellationToken cancellationToken = default);

    /// <returns>The playlist with its entries in order, or null if there is no such playlist.</returns>
    Task<PlaylistDetails?> GetPlaylistAsync(Guid playlistId, CancellationToken cancellationToken = default);

    /// <summary>Creates a playlist holding <paramref name="recordingIds"/> in their order, repeats included.</summary>
    /// <returns>The id of the new playlist. Names do not have to be unique.</returns>
    /// <exception cref="ArgumentException">The name is empty or too long.</exception>
    /// <exception cref="InvalidOperationException">A song is not in the library.</exception>
    Task<Guid> CreateAsync(string name, IReadOnlyList<Guid>? recordingIds = null,
        CancellationToken cancellationToken = default);

    /// <summary>Creates a smart playlist, whose songs are whatever matches its rules when it is read.</summary>
    /// <exception cref="ArgumentException">The name is empty or too long.</exception>
    Task<Guid> CreateSmartAsync(string name, SmartRules rules, CancellationToken cancellationToken = default);

    /// <summary>Replaces the rules of a smart playlist; pins and exclusions stay.</summary>
    /// <exception cref="InvalidOperationException">There is no such smart playlist.</exception>
    Task SetRulesAsync(Guid playlistId, SmartRules rules, CancellationToken cancellationToken = default);

    /// <summary>Pins a song to a smart playlist, excludes it from it, or takes either back.</summary>
    /// <exception cref="InvalidOperationException">There is no such smart playlist, or the song is not in the library.</exception>
    Task SetChoiceAsync(Guid playlistId, Guid recordingId, SongChoice choice,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// What rules would give, for an editor to show as they are typed. The library is read once, here.
    /// </summary>
    /// <param name="playlistId">The smart playlist being edited, whose pins and exclusions count; null for a new one.</param>
    Task<SmartPreview> PreviewAsync(Guid? playlistId, CancellationToken cancellationToken = default);

    /// <summary>Renames a playlist and replaces its description; a blank description removes it.</summary>
    /// <exception cref="ArgumentException">The name is empty, or the name or description is too long.</exception>
    /// <exception cref="InvalidOperationException">There is no such playlist.</exception>
    Task UpdateAsync(Guid playlistId, string name, string? description, CancellationToken cancellationToken = default);

    /// <summary>
    /// Sets the cover the person chose, keeping a copy of the picture, so the file may be moved or deleted afterwards.
    /// Null removes it, and the cover of a song is shown again.
    /// </summary>
    /// <exception cref="InvalidDataException">The file is not a picture that can be shown, or is larger than 10 MB.</exception>
    /// <exception cref="IOException">The file could not be read, or the copy could not be written.</exception>
    /// <exception cref="InvalidOperationException">There is no such playlist.</exception>
    Task SetCoverAsync(Guid playlistId, string? imagePath, CancellationToken cancellationToken = default);

    /// <summary>Deletes a playlist and its entries; the songs stay. Does nothing if there is no such playlist.</summary>
    Task DeleteAsync(Guid playlistId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Appends songs to the end of a playlist. This, removing and moving are refused for a smart playlist, with an
    /// <see cref="InvalidOperationException"/>.
    /// </summary>
    /// <param name="allowDuplicates">False: songs the playlist already has are left out.</param>
    /// <returns>The songs left out as already present, in the order given.</returns>
    /// <exception cref="InvalidOperationException">There is no such playlist, or a song is not in the library.</exception>
    Task<IReadOnlyList<Guid>> AddAsync(Guid playlistId, IReadOnlyList<Guid> recordingIds, bool allowDuplicates,
        CancellationToken cancellationToken = default);

    /// <summary>Takes one entry out. Does nothing if it is not there.</summary>
    Task RemoveEntryAsync(Guid playlistId, Guid entryId, CancellationToken cancellationToken = default);

    /// <summary>Moves an entry so that it ends up at <paramref name="newIndex"/>, limited to the ends of the playlist.</summary>
    /// <exception cref="InvalidOperationException">The playlist has no such entry.</exception>
    Task MoveEntryAsync(Guid playlistId, Guid entryId, int newIndex, CancellationToken cancellationToken = default);
}

/// <param name="ArtworkPath">
/// Full path of the cover: the one the person chose, otherwise that of the first available song that has one; or null.
/// </param>
/// <param name="HasCustomCover">The person chose a cover for this playlist.</param>
/// <param name="SongCount">Every entry, unavailable ones and repeats included.</param>
/// <param name="Duration">The sum of the known durations of every entry.</param>
public sealed record PlaylistSummary(
    Guid Id,
    string Name,
    string? Description,
    string? ArtworkPath,
    int SongCount,
    TimeSpan Duration,
    bool HasCustomCover = false,
    bool IsSmart = false);

/// <param name="Definitions">The custom fields rules can test.</param>
/// <param name="Songs">The songs some rules select, in their order.</param>
public sealed record SmartPreview(
    IReadOnlyList<FieldDefinition> Definitions,
    Func<SmartRules, IReadOnlyList<TrackSummary>> Songs);

public enum SongChoice { None, Pinned, Excluded }

/// <param name="Entries">For a smart playlist, the songs that match now; an entry's id is its recording id.</param>
public sealed record PlaylistDetails(PlaylistSummary Summary, IReadOnlyList<PlaylistEntrySummary> Entries)
{
    /// <summary>Null for an ordinary playlist, and for rules that cannot be read (written by a newer version).</summary>
    public SmartRules? Rules { get; init; }

    /// <summary>The pinned songs of a smart playlist, in the order they were pinned.</summary>
    public IReadOnlyList<Guid> Pinned { get; init; } = [];

    public IReadOnlyList<TrackSummary> Excluded { get; init; } = [];
}

/// <param name="IsAvailable">False when the song has no file at present; it cannot be played then.</param>
public sealed record PlaylistEntrySummary(Guid EntryId, TrackSummary Track, bool IsAvailable);