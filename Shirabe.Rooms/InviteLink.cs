using System.Buffers.Binary;
using System.Buffers.Text;
using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Net.Sockets;

namespace Shirabe.Rooms;

/// <summary>
/// What it takes to join one room: <c>shirabe://room/&lt;payload&gt;</c>. The payload alone is Discord's join secret,
/// which is why it stays under 128 characters. Whoever has it can ask to join, so it is a password.
/// </summary>
public sealed class InviteLink
{
    public const string Prefix = "shirabe://room/";
    public const int SecretLength = 16;
    public const int HashLength = 16;
    public const int MaxAddresses = 3;
    private const byte Version = 1;

    public InviteLink(byte[] secret, byte[] roomHash, IReadOnlyList<IPEndPoint> addresses)
    {
        ArgumentOutOfRangeException.ThrowIfNotEqual(secret.Length, SecretLength);
        ArgumentOutOfRangeException.ThrowIfNotEqual(roomHash.Length, HashLength);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(addresses.Count, MaxAddresses);
        Secret = secret;
        RoomHash = roomHash;
        Addresses = addresses;
    }

    public byte[] Secret { get; }

    /// <summary>The start of the SHA-256 of the room's public key: how a member knows the host is the right one.</summary>
    public byte[] RoomHash { get; }

    public IReadOnlyList<IPEndPoint> Addresses { get; }

    public string Payload
    {
        get
        {
            var bytes = new List<byte> { Version };
            bytes.AddRange(Secret);
            bytes.AddRange(RoomHash);
            foreach (var address in Addresses)
            {
                bytes.Add(address.AddressFamily == AddressFamily.InterNetworkV6 ? (byte)6 : (byte)4);
                bytes.AddRange(address.Address.GetAddressBytes());
                bytes.Add((byte)(address.Port >> 8));
                bytes.Add((byte)address.Port);
            }

            return Base64Url.EncodeToString(bytes.ToArray());
        }
    }

    public override string ToString() => Prefix + Payload;

    /// <summary>Reads a link or a bare payload. False for anything else, including a newer version.</summary>
    public static bool TryParse(string? text, [NotNullWhen(true)] out InviteLink? link)
    {
        link = null;
        text = text?.Trim();
        if (text is null) return false;
        if (text.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase)) text = text[Prefix.Length..];
        text = text.TrimEnd('/'); // some systems add one when they open a link
        if (text.Length > 128 || !Base64Url.IsValid(text)) return false;

        var data = Base64Url.DecodeFromChars(text).AsSpan();
        const int head = 1 + SecretLength + HashLength;
        if (data.Length < head || data[0] != Version) return false;

        var addresses = new List<IPEndPoint>();
        for (var rest = data[head..]; !rest.IsEmpty;)
        {
            var length = rest[0] switch { 4 => 4, 6 => 16, _ => 0 };
            if (length == 0 || rest.Length < 1 + length + 2 || addresses.Count == MaxAddresses) return false;

            var port = BinaryPrimitives.ReadUInt16BigEndian(rest[(1 + length)..]);
            if (port == 0) return false;
            addresses.Add(new IPEndPoint(new IPAddress(rest.Slice(1, length)), port));
            rest = rest[(1 + length + 2)..];
        }

        link = new InviteLink(data.Slice(1, SecretLength).ToArray(),
            data.Slice(1 + SecretLength, HashLength).ToArray(), addresses);
        return true;
    }
}