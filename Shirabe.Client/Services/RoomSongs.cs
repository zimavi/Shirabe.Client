using Shirabe.Rooms;

namespace Shirabe.Client.Services;

/// <summary>Makes the smaller copy of a song a room sends.</summary>
public static class RoomSongs
{
    // Above this a file is lossless, or near enough; below it, encoding again would lose sound for little gain.
    private const int LossyUpToKbit = 400;

    /// <summary>Whether a smaller copy is to be had: a lossy file is sent as it is.</summary>
    // Bits per millisecond are kilobits per second.
    public static bool CanShrink(HostSong song, long durationMs) =>
        !song.Compressed && durationMs > 0 && song.Length * 8 > durationMs * LossyUpToKbit;

    /// <param name="compress">Decodes what it is given and returns it as Ogg Opus.</param>
    /// <returns>Null for a file that is to be sent as it is.</returns>
    public static async Task<HostSong?> SmallerAsync(HostSong song, long durationMs,
        Func<Stream, CancellationToken, byte[]> compress)
    {
        if (!CanShrink(song, durationMs)) return null;

        var bytes = await Task.Run(() =>
        {
            try
            {
                // shortcut: the whole file is in memory while it is encoded (500 MB at most); stream it if that hurts
                var whole = new byte[song.Length];
                var part = new byte[64 * 1024];
                for (long at = 0; at < whole.Length;)
                {
                    var read = song.Read(at, part);
                    if (read <= 0) return null;
                    part.AsSpan(0, (int)Math.Min(read, whole.Length - at)).CopyTo(whole.AsSpan((int)at));
                    at += read;
                }

                return compress(new MemoryStream(whole, writable: false), CancellationToken.None);
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                // A decoder given a strange file can fail in many ways; the original is sent then.
                return null;
            }
        }).ConfigureAwait(false);

        if (bytes is null || bytes.Length >= song.Length) return null;

        return new HostSong(bytes.Length, (offset, buffer) =>
        {
            var count = (int)Math.Min(buffer.Length, bytes.Length - offset);
            bytes.AsSpan((int)offset, count).CopyTo(buffer);
            return count;
        }, Compressed: true);
    }
}