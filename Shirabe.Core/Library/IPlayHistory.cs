namespace Shirabe.Core.Library;

/// <summary>One play that counted as a listen, by the rules of <see cref="Playback.ScrobbleTracker"/>.</summary>
/// <param name="StartedAt">With the person's offset from UTC at the time, so "at night" stays right after travelling.</param>
/// <param name="Listened">Real time spent listening; differs from <paramref name="Heard"/> at other than normal speed.</param>
/// <param name="Heard">How much of the song played.</param>
/// <param name="RecordingId">Null for a song that was never in the library: one sent into a room.</param>
/// <param name="Title">
/// As it was then, like the artist and album: a moved or renamed file gets a new recording id, and the text is what
/// still ties the two together.
/// </param>
public sealed record Play(
    Guid Id,
    Guid? RecordingId,
    DateTimeOffset StartedAt,
    TimeSpan Listened,
    TimeSpan Heard,
    string Title,
    string? Artist,
    string? Album,
    TimeSpan? Duration);

/// <summary>What the person has listened to. Kept on this computer only.</summary>
public interface IPlayHistory
{
    /// <summary>
    /// Stores a play. One that names a song the library does not have (a file dropped on the app) is not stored.
    /// </summary>
    Task AddAsync(Play play, CancellationToken cancellationToken = default);

    /// <summary>
    /// New times for a play still going on. Does nothing if it is not stored, so a cleared history stays cleared.
    /// </summary>
    Task UpdateAsync(Guid playId, TimeSpan listened, TimeSpan heard, CancellationToken cancellationToken = default);

    /// <summary>The plays that started at <paramref name="since"/> or later, oldest first.</summary>
    Task<IReadOnlyList<Play>> GetPlaysAsync(DateTimeOffset since, CancellationToken cancellationToken = default);

    /// <summary>The songs listened to, each once, the most recently played first.</summary>
    Task<IReadOnlyList<Guid>> GetRecentlyPlayedAsync(int count, CancellationToken cancellationToken = default);

    /// <summary>Erases the whole history, also from the copies of the database, so it cannot be read back.</summary>
    Task ClearAsync(CancellationToken cancellationToken = default);
}