using System.Security.Cryptography;
using System.Text;

namespace Shirabe.Rooms;

/// <summary>
/// One opening of a room: its own key and secret, gone when it closes. A room opened again has new ones, so nothing
/// that let someone into the old one works.
/// </summary>
public sealed class RoomKeys : IDisposable
{
    internal ECDsa Key { get; } = ECDsa.Create(ECCurve.NamedCurves.nistP256);

    public byte[] Secret { get; } = RandomNumberGenerator.GetBytes(InviteLink.SecretLength);

    internal byte[] PublicKey => Key.ExportSubjectPublicKeyInfo();

    public byte[] Hash => Handshake.RoomHash(PublicKey);

    public void Dispose()
    {
        Key.Dispose();
        CryptographicOperations.ZeroMemory(Secret);
    }
}

/// <summary>Who asked to join, as proven by their identity key.</summary>
/// <param name="KeyId">SHA-256 of the key in hex: what a friend is remembered and blocked by.</param>
public sealed record JoinRequest(string KeyId, byte[] Key, string Nickname, string? PictureHash, string AppVersion);

/// <summary>
/// Three messages: the member's <c>hello</c> (version, one-time ECDH key); the host's reply (its one-time key, the room
/// key, a signature over both); the member's sealed <see cref="Join"/>, signed with their identity key. The session
/// keys come from the ECDH result and the room secret, so the link is needed to read anything.
/// </summary>
public static class Handshake
{
    public const byte Version = 1;

    private const int KeyLength = 91; // a P-256 SubjectPublicKeyInfo
    private const int SignatureLength = 64;
    private const int HelloLength = 1 + KeyLength;
    private const int ReplyLength = KeyLength + KeyLength + SignatureLength;

    internal static byte[] RoomHash(byte[] publicKey) => SHA256.HashData(publicKey)[..InviteLink.HashLength];

    /// <summary>The member's side, for one connection.</summary>
    public sealed class Member(InviteLink invite) : IDisposable
    {
        private readonly ECDiffieHellman _oneTime = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);

        public byte[] Hello() => [Version, .. _oneTime.PublicKey.ExportSubjectPublicKeyInfo()];

        /// <summary>Checks the host's reply, and makes the session and the sealed <see cref="Join"/> to send.</summary>
        /// <exception cref="RoomProtocolException">This is not the room of the link.</exception>
        public (SecureChannel Channel, byte[] Join) Answer(byte[] reply, ECDsa identity, string nickname,
            string? pictureHash, string appVersion)
        {
            if (reply.Length != ReplyLength) throw new RoomProtocolException("The host's reply has a wrong size.");

            var hostKey = reply[..KeyLength];
            var roomKey = reply[KeyLength..(2 * KeyLength)];
            var signature = reply[(2 * KeyLength)..];
            var hello = Hello();
            if (!CryptographicOperations.FixedTimeEquals(RoomHash(roomKey), invite.RoomHash))
                throw new RoomProtocolException("This is not the room of the link.");
            using var room = Import(roomKey);
            if (!room.VerifyHash(Digest("host", hello, hostKey, roomKey), signature))
                throw new RoomProtocolException("The room's signature does not match.");

            var transcript = Digest("transcript", hello, reply);
            var (toHost, toMember) = SessionKeys(_oneTime, hostKey, invite.Secret, transcript);
            var channel = new SecureChannel(toHost, toMember);
            var join = new Join(identity.ExportSubjectPublicKeyInfo(),
                identity.SignHash(Digest("member", transcript)), nickname, pictureHash, appVersion);
            return (channel, channel.Seal(join));
        }

        public void Dispose() => _oneTime.Dispose();
    }

    /// <summary>The host's side, for one connection.</summary>
    public sealed class Host
    {
        private readonly byte[] _transcript;

        private Host(byte[] reply, SecureChannel channel, byte[] transcript)
        {
            Reply = reply;
            Channel = channel;
            _transcript = transcript;
        }

        public byte[] Reply { get; }

        public SecureChannel Channel { get; }

        /// <exception cref="RoomProtocolException">Not a hello of this version.</exception>
        public static Host Accept(RoomKeys room, byte[] hello)
        {
            if (hello.Length != HelloLength || hello[0] != Version)
                throw new RoomProtocolException("Not a hello of this version.");

            using var oneTime = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
            var hostKey = oneTime.PublicKey.ExportSubjectPublicKeyInfo();
            var roomKey = room.PublicKey;
            byte[] reply = [.. hostKey, .. roomKey, .. room.Key.SignHash(Digest("host", hello, hostKey, roomKey))];
            var transcript = Digest("transcript", hello, reply);
            var (toHost, toMember) = SessionKeys(oneTime, hello[1..], room.Secret, transcript);
            return new Host(reply, new SecureChannel(toMember, toHost), transcript);
        }

        /// <summary>
        /// The member's first frame. It proves they have the link and own the identity key; whether to let them in is
        /// the caller's decision.
        /// </summary>
        /// <exception cref="RoomProtocolException">Wrong link, or a signature that does not match.</exception>
        public JoinRequest ReadJoin(byte[] frame)
        {
            if (Channel.Open(frame) is not Join join) throw new RoomProtocolException("A join was expected.");

            using var identity = Import(join.Key);
            if (!identity.VerifyHash(Digest("member", _transcript), join.Signature))
                throw new RoomProtocolException("The member's signature does not match.");

            return new JoinRequest(Convert.ToHexStringLower(SHA256.HashData(join.Key)), join.Key, join.Nickname,
                join.PictureHash, join.AppVersion);
        }
    }

    private static byte[] Digest(string label, params byte[][] parts)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(Encoding.ASCII.GetBytes("shirabe-room-1 " + label));
        foreach (var part in parts) hash.AppendData(part); // every part has a fixed length where it is used
        return hash.GetHashAndReset();
    }

    private static ECDsa Import(byte[] publicKey)
    {
        var key = ECDsa.Create();
        try
        {
            key.ImportSubjectPublicKeyInfo(publicKey, out var read);
            if (read == publicKey.Length && key.KeySize == 256) return key;
        }
        catch (CryptographicException e)
        {
            key.Dispose();
            throw new RoomProtocolException("Not a public key.", e);
        }

        key.Dispose();
        throw new RoomProtocolException("Not a P-256 public key.");
    }

    private static (byte[] ToHost, byte[] ToMember) SessionKeys(ECDiffieHellman mine, byte[] theirs, byte[] secret,
        byte[] transcript)
    {
        byte[] shared;
        try
        {
            using var other = ECDiffieHellman.Create();
            other.ImportSubjectPublicKeyInfo(theirs, out _);
            shared = mine.DeriveKeyFromHash(other.PublicKey, HashAlgorithmName.SHA256);
        }
        catch (Exception e) when (e is CryptographicException or ArgumentException)
        {
            throw new RoomProtocolException("Not a usable key exchange key.", e);
        }

        byte[] Key(string label) => HKDF.DeriveKey(HashAlgorithmName.SHA256, shared, 32, secret,
            [.. Encoding.ASCII.GetBytes("shirabe-room-1 " + label), .. transcript]);

        return (Key("to-host"), Key("to-member"));
    }
}