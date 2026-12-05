using System.Buffers.Binary;

namespace Shirabe.PluginHost.Ipc;

/// <summary>The other side sent something that is not the protocol. The channel is closed and the runner is not trusted again.</summary>
internal sealed class ProtocolException(string message) : Exception(message);

/// <summary>A frame: the length as four bytes (little endian), then that many bytes.</summary>
internal static class Frames
{
    public static void Write(Stream stream, ReadOnlySpan<byte> body)
    {
        Span<byte> length = stackalloc byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(length, body.Length);
        stream.Write(length);
        stream.Write(body);
        stream.Flush();
    }

    /// <returns>The next frame, or null when the stream ended between two frames.</returns>
    /// <exception cref="ProtocolException">The frame is larger than <paramref name="maximum"/>, empty or cut off.</exception>
    public static byte[]? Read(Stream stream, int maximum)
    {
        Span<byte> length = stackalloc byte[4];
        var read = stream.ReadAtLeast(length, 4, throwOnEndOfStream: false);
        if (read == 0) return null;
        if (read < 4) throw new ProtocolException("A frame was cut off.");

        var size = BinaryPrimitives.ReadInt32LittleEndian(length);
        if (size <= 0 || size > maximum) throw new ProtocolException($"A frame of {size} bytes; at most {maximum} are allowed.");

        var body = new byte[size];
        if (stream.ReadAtLeast(body, size, throwOnEndOfStream: false) < size) throw new ProtocolException("A frame was cut off.");
        return body;
    }
}