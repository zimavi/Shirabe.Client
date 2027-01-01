using System.Collections.Concurrent;

namespace Shirabe.Rooms;

/// <summary>
/// The order a song's bytes travel in: its last part first, because some formats (Ogg, many M4A) are read there
/// before they can start, then from the beginning.
/// </summary>
internal static class SongOrder
{
    public const int Tail = 64 * 1024;
    public const int Chunk = 32 * 1024;

    public static long TailStart(long length) => Math.Max(0, length - Tail);

    /// <summary>The part that follows after <paramref name="sent"/> bytes of it.</summary>
    public static (long Offset, int Count) Next(long length, long sent)
    {
        var tail = TailStart(length);
        var (offset, end) = sent < length - tail ? (tail + sent, length) : (sent - (length - tail), tail);
        return (offset, (int)Math.Min(Chunk, end - offset));
    }
}

/// <summary>A song on its way in, held in memory only.</summary>
public sealed class ArrivingSong
{
    /// <summary>Its tags and metadata, when its sender gave them.</summary>
    public SongDetails? Details { get; set; }

    private readonly object _gate = new(); // not a Lock: readers wait on it
    private readonly byte[] _bytes;
    // A decoder waiting here holds up seeking and closing, so it does not wait long.
    private readonly TimeSpan _patience;
    private long _received;
    private bool _cancelled;
    private volatile bool _starved;

    public ArrivingSong(long length, TimeSpan? patience = null)
    {
        _patience = patience ?? TimeSpan.FromSeconds(3);
        ArgumentOutOfRangeException.ThrowIfLessThan(length, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(length, RoomLimits.MaxSongBytes);
        _bytes = new byte[length];
    }

    public long Length => _bytes.Length;

    /// <summary>A smaller copy, not the file itself.</summary>
    public bool Compressed { get; init; }

    /// <summary>The sender has a smaller copy to send instead.</summary>
    public bool CanShrink { get; init; }

    /// <summary>A reader waited for a part and gave up: the line is slower than the playing.</summary>
    public bool Starved => _starved;

    public long Received
    {
        get
        {
            lock (_gate) return _received;
        }
    }

    public bool IsComplete => Received == Length;

    /// <summary>
    /// Whether playing can start at <paramref name="fraction"/> of the way through: the bytes up to there and a little
    /// more have come. Bytes and time do not run evenly, hence the margin.
    /// </summary>
    public bool CanStartAt(double fraction)
    {
        var tail = SongOrder.TailStart(Length);
        lock (_gate)
        {
            var head = _received - (Length - tail);
            return _received == Length ||
                   head >= Math.Min(tail, (long)(Math.Clamp(fraction, 0, 1) * Length) + Math.Max(Length / 20, 256 * 1024));
        }
    }

    /// <exception cref="RoomProtocolException">Not the part that comes next.</exception>
    internal void Add(long offset, byte[] data)
    {
        lock (_gate)
        {
            if (_cancelled) return;
            var next = SongOrder.Next(Length, _received);
            if (_received == Length || offset != next.Offset || data.Length != next.Count)
                throw new RoomProtocolException("A part of a song is out of place.");

            data.CopyTo(_bytes.AsSpan((int)offset));
            _received += data.Length;
            Monitor.PulseAll(_gate);
        }
    }

    /// <summary>No more is coming: whoever waits for it gets an error.</summary>
    public void Cancel()
    {
        lock (_gate)
        {
            _cancelled = true;
            Monitor.PulseAll(_gate);
        }
    }

    /// <summary>A stream of the song; reading what has not come yet waits for it.</summary>
    public Stream OpenRead() => new Reader(this);

    // How many bytes from there are in, waiting while there are none.
    private int Available(long position, int wanted)
    {
        var tail = SongOrder.TailStart(Length);
        lock (_gate)
        {
            while (true)
            {
                var inTail = Math.Min(_received, Length - tail);
                var end = position >= tail ? tail + inTail : _received - inTail;
                if (_received == Length) end = Length;
                // What has come can be read, also after the rest was called off.
                if (end > position) return (int)Math.Min(wanted, end - position);

                if (_cancelled) throw new IOException("The rest of the song is not coming.");
                if (!Monitor.Wait(_gate, _patience))
                {
                    _starved = true;
                    throw new IOException("The song is not arriving fast enough.");
                }
            }
        }
    }

    private sealed class Reader(ArrivingSong song) : Stream
    {
        private long _position;

        public override bool CanRead => true;
        public override bool CanSeek => true;
        public override bool CanWrite => false;
        public override long Length => song.Length;

        public override long Position
        {
            get => _position;
            set => _position = value >= 0 ? value : throw new IOException("Before the start.");
        }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            if (buffer.IsEmpty || _position >= song.Length) return 0;

            var count = song.Available(_position, buffer.Length);
            song._bytes.AsSpan((int)_position, count).CopyTo(buffer);
            _position += count;
            return count;
        }

        public override long Seek(long offset, SeekOrigin origin) => Position = origin switch
        {
            SeekOrigin.Begin => offset,
            SeekOrigin.Current => _position + offset,
            _ => song.Length + offset,
        };

        public override void Flush()
        {
        }

        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}

/// <summary>
/// The songs one side is sending over one connection, fed a part at a time as the connection takes them: everything
/// else the room says goes in between.
/// </summary>
internal sealed class SongSender
{
    private sealed class Outgoing(int transfer, long length, Func<long, byte[], int> read)
    {
        public readonly int Transfer = transfer;
        public readonly long Length = length;
        public readonly Func<long, byte[], int> Read = read;
        public long Sent;
    }

    private readonly ConcurrentQueue<Outgoing> _waiting = new();
    private readonly ConcurrentDictionary<int, bool> _cancelled = new();

    /// <param name="read">Fills the buffer from that place in the song; how much it filled.</param>
    public void Add(int transfer, long length, Func<long, byte[], int> read) =>
        _waiting.Enqueue(new Outgoing(transfer, length, read));

    public void Cancel(int transfer) => _cancelled[transfer] = true;

    /// <summary>The next part to send, first come first served; null when there is none.</summary>
    public RoomMessage? Next()
    {
        while (_waiting.TryPeek(out var song))
        {
            if (_cancelled.ContainsKey(song.Transfer) || song.Sent >= song.Length)
            {
                _waiting.TryDequeue(out _);
                continue;
            }

            var (offset, count) = SongOrder.Next(song.Length, song.Sent);
            var data = new byte[count];
            try
            {
                if (song.Read(offset, data) != count) throw new IOException("The file is shorter than it was.");
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                _waiting.TryDequeue(out _);
                return new Cancel(song.Transfer);
            }

            song.Sent += count;
            return new Chunk(song.Transfer, offset, data);
        }

        return null;
    }
}