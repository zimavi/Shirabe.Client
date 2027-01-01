namespace Shirabe.Rooms;

/// <summary>A song of the host's queue. The id stays with that entry while it is in the queue.</summary>
public sealed record HostEntry(Guid Id, RoomTrack Track);

/// <summary>The host's file of a song, to send on.</summary>
/// <param name="Read">Fills the buffer from that place in the file; how much it filled. Called on a network thread.</param>
public sealed record HostSong(
    long Length,
    Func<long, byte[], int> Read,
    bool Compressed = false,
    bool CanShrink = false);

/// <summary>The host's own player, whose queue is the room's.</summary>
public interface IHostPlayer
{
    IReadOnlyList<HostEntry> Queue { get; }

    /// <summary>Where <see cref="Queue"/> is, or -1.</summary>
    int CurrentIndex { get; }

    bool IsPlaying { get; }
    TimeSpan Position { get; }
    double Speed { get; }

    /// <summary>The queue, the song, playing or paused, a seek or the speed changed.</summary>
    event Action Changed;

    void Play();
    void Pause();
    void Seek(TimeSpan position);
    void Next();
    void Previous();

    /// <summary>Plays that entry.</summary>
    bool Jump(Guid id);

    /// <summary>The new entry's id, or null when the host has no such song.</summary>
    /// <param name="sent">The song itself, all of it, from a member: the host has no file of it.</param>
    Task<Guid?> AddAsync(RoomTrack track, bool playNext, ArrivingSong? sent = null);

    /// <summary>The size of the sent songs still in the queue.</summary>
    long HeldBytes { get; }

    /// <summary>That entry's file; null when it has none that may be streamed.</summary>
    HostSong? Open(Guid id);

    /// <summary>That entry's tags and metadata; null when there are none.</summary>
    Task<SongDetails?> DetailsAsync(Guid id);

    /// <summary>A smaller copy of it; null when there is none to be had, or none that would be smaller.</summary>
    Task<HostSong?> CompressAsync(Guid id);

    bool Remove(Guid id);
    bool Move(Guid id, int index);
}

/// <summary>A member's player, which does what the host's does with the member's own files.</summary>
public interface IMemberPlayer
{
    /// <summary>
    /// Loads the member's own copy, paused, or what has come of the host's; false, and silent, when there is neither.
    /// </summary>
    Task<bool> LoadAsync(RoomTrack track, ArrivingSong? streamed = null);

    /// <summary>Whether the member has a copy of their own.</summary>
    Task<bool> HasAsync(RoomTrack track);

    /// <summary>Falls silent.</summary>
    void Unload();

    /// <summary>What follows without a gap or with a fade, or nothing.</summary>
    /// <param name="streamed">The host's copy, all of it here, for a member with none of their own.</param>
    Task PrepareNextAsync(RoomTrack? next, TimeSpan crossfade, ArrivingSong? streamed = null);

    /// <summary>The player went on by itself to what it was told follows.</summary>
    event Action Advanced;

    TimeSpan Position { get; }
    bool IsPlaying { get; }
    double Speed { set; }

    void Play();
    void Pause();
    void Seek(TimeSpan position);
}

public static class SongMatch
{
    private static readonly long Slack = 2000;

    /// <summary>Same title, artist and album, and lengths within two seconds.</summary>
    public static bool Same(RoomTrack a, RoomTrack b) =>
        Text(a.Title, b.Title) && Text(a.Artist, b.Artist) && Text(a.Album, b.Album) &&
        Math.Abs(a.DurationMs - b.DurationMs) <= Slack;

    private static bool Text(string? a, string? b) =>
        string.Equals(a?.Trim() ?? "", b?.Trim() ?? "", StringComparison.OrdinalIgnoreCase);
}