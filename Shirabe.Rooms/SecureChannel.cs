using System.Buffers.Binary;
using System.Security.Cryptography;

namespace Shirabe.Rooms;

/// <summary>
/// One session's encryption: AES-256-GCM with a key for each direction and a counter as the nonce. The counter is not
/// sent, so frames must arrive complete and in order; a lost, repeated or changed one fails to open.
/// </summary>
public sealed class SecureChannel : IDisposable
{
    private const int TagLength = 16;

    private readonly AesGcm _send;
    private readonly AesGcm _receive;
    private readonly Lock _sending = new(); // a nonce used twice would give the key away
    private readonly Lock _receiving = new();
    private ulong _sent;
    private ulong _received;

    internal SecureChannel(byte[] sendKey, byte[] receiveKey)
    {
        _send = new AesGcm(sendKey, TagLength);
        _receive = new AesGcm(receiveKey, TagLength);
    }

    public byte[] Seal(RoomMessage message)
    {
        var plain = message.ToBytes();
        var frame = new byte[plain.Length + TagLength];
        lock (_sending)
            _send.Encrypt(Nonce(_sent++), plain, frame.AsSpan(0, plain.Length), frame.AsSpan(plain.Length));
        return frame;
    }

    /// <exception cref="RoomProtocolException">The frame is not the next one the other side sealed.</exception>
    public RoomMessage Open(ReadOnlySpan<byte> frame)
    {
        var length = frame.Length - TagLength;
        if (length is < 0 or > RoomLimits.MaxFrameBytes) throw new RoomProtocolException("A frame has a wrong size.");

        var plain = new byte[length];
        lock (_receiving)
        {
            try
            {
                _receive.Decrypt(Nonce(_received), frame[..length], frame[length..], plain);
            }
            catch (CryptographicException e)
            {
                throw new RoomProtocolException("A frame does not open.", e);
            }

            _received++;
        }

        return RoomMessage.Parse(plain);
    }

    private static byte[] Nonce(ulong counter)
    {
        var nonce = new byte[12];
        BinaryPrimitives.WriteUInt64BigEndian(nonce.AsSpan(4), counter);
        return nonce;
    }

    public void Dispose()
    {
        _send.Dispose();
        _receive.Dispose();
    }
}