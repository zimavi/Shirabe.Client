using System.Buffers.Binary;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Shirabe.Rooms;

/// <summary>What a member may do. Each level includes the ones before it.</summary>
public enum RoomPermission
{
    Listen,

    /// <summary>Adds songs, and removes their own.</summary>
    Queue,

    /// <summary>Also play, pause, seek, skip and reorder.</summary>
    Control,
}

public enum RefusalReason
{
    WrongVersion,
    Full,
    Declined,
    Blocked,
}

public enum CommandKind
{
    Play,
    Pause,
    Seek,
    Next,
    Previous,
    Add,
    Remove,
    Move,
    Jump,
}

/// <summary>Why the host did not do what a member asked.</summary>
public enum CommandError
{
    NotAllowed,
    NoSuchEntry,
    QueueFull,
    SongMissing,

    /// <summary>The host holds as much sent music as it will.</summary>
    NoRoom,
}

/// <summary>What a member receives, and sends, of a song: the file, or a smaller copy.</summary>
public enum RoomQuality
{
    /// <summary>The file, until the connection turns out too slow for it.</summary>
    Automatic,
    Original,
    Compressed,
}

public static class RoomLimits
{
    public const int DefaultMembers = 5;
    public const int MaxMembers = 10;
    public const int MaxNickname = 32;
    public const int MaxText = 300;
    public const int MaxPictureBytes = 256 * 1024;
    public const int MaxQueue = 500;
    public const int MaxFrameBytes = 2 * 1024 * 1024;

    /// <summary>The largest file that is streamed.</summary>
    public const long MaxSongBytes = 500 * 1024 * 1024;

    /// <summary>All the songs members have sent that the host holds at once.</summary>
    public const long MaxHeldBytes = 1024 * 1024 * 1024;

    // A song's tags and metadata documents. All of it, escaped, still fits in one frame.
    public const int MaxTags = 100;
    public const int MaxTagValue = 1000;
    public const int MaxDocuments = 6;
    public const int MaxDocumentChars = 200_000;
}

/// <summary>The host is member 0.</summary>
public sealed record MemberInfo(int Id, string Nickname, string? PictureHash, RoomPermission Permission);

public sealed record RoomSettings(int Size, bool Streaming, RoomPermission DefaultPermission, long CrossfadeMs);

/// <summary>A song as the room knows it. Never a path: each side looks for its own file.</summary>
public sealed record RoomTrack(string Title, string? Artist, string? Album, long DurationMs);

public sealed record RoomTag(string Name, string Value);

/// <summary>What a song's file and metadata say, for those with no copy of it. Never the personal layer.</summary>
/// <param name="Documents">Shirabe Metadata documents, as their JSON.</param>
public sealed record SongDetails(IReadOnlyList<RoomTag> Tags, IReadOnlyList<string> Documents);

public sealed record QueueEntry(Guid Id, RoomTrack Track, int AddedBy);

[JsonPolymorphic(TypeDiscriminatorPropertyName = "t")]
[JsonDerivedType(typeof(Join), "join")]
[JsonDerivedType(typeof(Welcome), "welcome")]
[JsonDerivedType(typeof(Refused), "refused")]
[JsonDerivedType(typeof(Members), "members")]
[JsonDerivedType(typeof(Permission), "permission")]
[JsonDerivedType(typeof(PictureRequest), "pictureRequest")]
[JsonDerivedType(typeof(Picture), "picture")]
[JsonDerivedType(typeof(Queue), "queue")]
[JsonDerivedType(typeof(State), "state")]
[JsonDerivedType(typeof(Command), "command")]
[JsonDerivedType(typeof(Result), "result")]
[JsonDerivedType(typeof(Have), "have")]
[JsonDerivedType(typeof(Ping), "ping")]
[JsonDerivedType(typeof(Pong), "pong")]
[JsonDerivedType(typeof(Leave), "leave")]
[JsonDerivedType(typeof(Kick), "kick")]
[JsonDerivedType(typeof(Closed), "closed")]
[JsonDerivedType(typeof(Offer), "offer")]
[JsonDerivedType(typeof(Cancel), "cancel")]
[JsonDerivedType(typeof(Details), "details")]
public abstract record RoomMessage
{
    private static readonly JsonSerializerOptions Options = new()
    {
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
    };

    // A part of a song travels as it is: written as text it would take a third more of the sender's line.
    private const byte BinaryChunk = 1; // JSON starts with '{'
    private const int ChunkHead = 1 + 4 + 8;

    public byte[] ToBytes()
    {
        if (this is not Chunk chunk) return JsonSerializer.SerializeToUtf8Bytes(this, Options);

        var bytes = new byte[ChunkHead + chunk.Data.Length];
        bytes[0] = BinaryChunk;
        BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(1), chunk.Transfer);
        BinaryPrimitives.WriteInt64BigEndian(bytes.AsSpan(5), chunk.Offset);
        chunk.Data.CopyTo(bytes.AsSpan(ChunkHead));
        return bytes;
    }

    /// <exception cref="RoomProtocolException">Not a message, or one outside the limits.</exception>
    public static RoomMessage Parse(ReadOnlySpan<byte> bytes)
    {
        RoomMessage? message;
        if (bytes is [BinaryChunk, ..])
        {
            message = bytes.Length < ChunkHead || bytes.Length > ChunkHead + SongOrder.Chunk
                ? null
                : new Chunk(BinaryPrimitives.ReadInt32BigEndian(bytes[1..]),
                    BinaryPrimitives.ReadInt64BigEndian(bytes[5..]), bytes[ChunkHead..].ToArray());
        }
        else
            try
            {
                message = bytes.Length > RoomLimits.MaxFrameBytes
                    ? null
                    : JsonSerializer.Deserialize<RoomMessage>(bytes, Options);
            }
            catch (Exception e) when (e is JsonException or NotSupportedException) // the latter: no "t" in it
            {
                throw new RoomProtocolException("Not a room message.", e);
            }

        return message is not null && message.IsValid()
            ? message
            : throw new RoomProtocolException("A room message is outside the limits.");
    }

    /// <summary>The limits the type itself does not say.</summary>
    private protected virtual bool IsValid() => true;

    private protected static bool Text(string? text, int max = RoomLimits.MaxText) =>
        text is null || text.Length <= max;

    private protected static bool Name(string name) =>
        !string.IsNullOrWhiteSpace(name) && name.Length <= RoomLimits.MaxNickname && !name.Any(char.IsControl);

    /// <summary>A SHA-256 in hex. It may name a cache file, so nothing else is let through.</summary>
    private protected static bool Hash(string? hash) => hash is null || hash.Length == 64 && hash.All(char.IsAsciiHexDigit);

    private protected static bool Member(MemberInfo? m) =>
        m is { Id: >= 0 } && Name(m.Nickname) && Hash(m.PictureHash) && Enum.IsDefined(m.Permission);

    private protected static bool ValidTrack(RoomTrack? t) =>
        t is { DurationMs: >= 0 } && Text(t.Title) && Text(t.Artist) && Text(t.Album);

    private protected static bool List(IReadOnlyList<MemberInfo> members) =>
        members.Count <= RoomLimits.MaxMembers && members.All(Member);
}

/// <summary>A member's first sealed message. The signature is checked by the handshake.</summary>
public sealed record Join(byte[] Key, byte[] Signature, string Nickname, string? PictureHash, string AppVersion)
    : RoomMessage
{
    private protected override bool IsValid() =>
        Key.Length == 91 && Signature.Length == 64 && Name(Nickname) && Hash(PictureHash) && Text(AppVersion, 64);
}

/// <param name="TakesDetails">The host understands <see cref="Details"/>; 0.9.0-beta.1 drops who sends it one.</param>
public sealed record Welcome(
    int You,
    IReadOnlyList<MemberInfo> Everyone,
    RoomSettings Settings,
    bool TakesDetails = false) : RoomMessage
{
    private protected override bool IsValid() =>
        You > 0 && List(Everyone) && Settings.Size is >= 2 and <= RoomLimits.MaxMembers &&
        Enum.IsDefined(Settings.DefaultPermission) && Settings.CrossfadeMs is >= 0 and <= 60_000;
}

public sealed record Refused(RefusalReason Reason) : RoomMessage
{
    private protected override bool IsValid() => Enum.IsDefined(Reason);
}

public sealed record Members(IReadOnlyList<MemberInfo> Everyone) : RoomMessage
{
    private protected override bool IsValid() => List(Everyone);
}

public sealed record Permission(int MemberId, RoomPermission Level) : RoomMessage
{
    private protected override bool IsValid() => MemberId > 0 && Enum.IsDefined(Level);
}

public sealed record PictureRequest(string PictureHash) : RoomMessage
{
    private protected override bool IsValid() => Hash(PictureHash);
}

public sealed record Picture(string PictureHash, byte[] Image) : RoomMessage
{
    private protected override bool IsValid() => Hash(PictureHash) && Image.Length <= RoomLimits.MaxPictureBytes;
}

public sealed record Queue(long Revision, Guid? Current, IReadOnlyList<QueueEntry> Entries) : RoomMessage
{
    private protected override bool IsValid() =>
        Entries.Count <= RoomLimits.MaxQueue && Entries.All(e => e is { AddedBy: >= 0 } && ValidTrack(e.Track));
}

/// <summary>Where playback was at <paramref name="HostTimeMs"/> on the host's clock.</summary>
public sealed record State(long Sequence, Guid? EntryId, bool Playing, long PositionMs, long HostTimeMs, double Speed)
    : RoomMessage
{
    private protected override bool IsValid() => PositionMs >= 0 && Speed is >= 0.5 and <= 2;
}

/// <summary>
/// A member's request. Seek uses the position; Add the track and next; Remove, Move and Jump the entry; Move the index,
/// counted in the queue as the member was sent it.
/// </summary>
public sealed record Command(
    int Id,
    CommandKind Kind,
    Guid? EntryId = null,
    RoomTrack? Track = null,
    long PositionMs = 0,
    bool PlayNext = false,
    int Index = 0) : RoomMessage
{
    private protected override bool IsValid() => PositionMs >= 0 && Index >= 0 && Kind switch
    {
        CommandKind.Add => ValidTrack(Track),
        CommandKind.Remove or CommandKind.Move or CommandKind.Jump => EntryId is not null,
        _ => Enum.IsDefined(Kind),
    };
}

/// <summary>The answer to a <see cref="Command"/>; no error means it was done.</summary>
public sealed record Result(int Id, CommandError? Error = null) : RoomMessage
{
    private protected override bool IsValid() => Error is not { } error || Enum.IsDefined(error);
}

/// <param name="Compressed">Without it: send the smaller copy.</param>
/// <param name="WantsDetails">Send <see cref="Details"/> too.</param>
public sealed record Have(Guid EntryId, bool HasIt, bool Compressed = false, bool WantsDetails = false) : RoomMessage;

/// <summary>A queue entry's tags and metadata, or with a command's song, the command's. Only sent when asked for.</summary>
public sealed record Details(Guid EntryId, SongDetails Song) : RoomMessage
{
    private protected override bool IsValid() =>
        Song is { Tags.Count: <= RoomLimits.MaxTags, Documents.Count: <= RoomLimits.MaxDocuments } &&
        Song.Tags.All(t => t is not null && Text(t.Name) && Text(t.Value, RoomLimits.MaxTagValue)) &&
        Song.Documents.All(d => d is not null) &&
        Song.Documents.Sum(d => (long)d.Length) <= RoomLimits.MaxDocumentChars;
}

public sealed record Ping(int Id, long SentMs) : RoomMessage;

public sealed record Pong(int Id, long SentMs, long HostTimeMs) : RoomMessage;

public sealed record Leave : RoomMessage;

public sealed record Kick : RoomMessage;

public sealed record Closed : RoomMessage;

/// <summary>A song follows in <see cref="Chunk"/>s: the queue entry's, or with a command's song, the command's.</summary>
public sealed record Offer(int Transfer, Guid EntryId, long Length, bool Compressed = false, bool CanShrink = false)
    : RoomMessage
{
    private protected override bool IsValid() => Length is > 0 and <= RoomLimits.MaxSongBytes;
}

/// <summary>A part of an offered song. Never JSON: see <see cref="RoomMessage.ToBytes"/>.</summary>
public sealed record Chunk(int Transfer, long Offset, byte[] Data) : RoomMessage
{
    private protected override bool IsValid() => Offset >= 0 && Data.Length > 0;
}

/// <summary>The sender stops, or asks the sender to stop.</summary>
public sealed record Cancel(int Transfer) : RoomMessage;