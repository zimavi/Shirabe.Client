using System.Collections.Concurrent;
using System.Globalization;
using System.Runtime.InteropServices;

namespace Shirabe.Audio.Mpv;

/// <summary>One libmpv instance: its options, properties, commands, event thread and the .NET streams it reads.</summary>
internal sealed class MpvCore : IDisposable
{
    private const string Protocol = "shirabe";

    private readonly IntPtr _handle;
    private readonly ConcurrentDictionary<long, MpvStream> _streams = new();
    private readonly Action<LibMpv.Event>? _onEvent;
    private readonly Thread _events;
    // Held in fields: libmpv keeps the function pointers for as long as it lives.
    private readonly LibMpv.OpenCallback _open;
    private readonly LibMpv.ReadCallback _read;
    private readonly LibMpv.SeekCallback _seek;
    private readonly LibMpv.SizeCallback _size;
    private readonly LibMpv.CloseCallback _close;
    private long _lastStream;
    private volatile bool _disposing;

    /// <param name="onEvent">Called on the event thread, which must not be made to wait for another event.</param>
    public MpvCore(IReadOnlyDictionary<string, string> options, Action<LibMpv.Event>? onEvent = null)
    {
        LibMpv.UseCNumbers();
        _handle = LibMpv.mpv_create();
        if (_handle == IntPtr.Zero) throw new InvalidOperationException("libmpv could not be created.");

        _open = Open;
        _read = (cookie, buffer, length) => Find(cookie)?.Read(buffer, length) ?? LibMpv.ErrorGeneric;
        _seek = (cookie, offset) => Find(cookie)?.Seek(offset) ?? LibMpv.ErrorGeneric;
        _size = cookie => Find(cookie)?.Size() ?? LibMpv.ErrorUnsupported;
        _close = _ => { }; // the owner closes the stream, see Remove

        try
        {
            foreach (var (name, value) in options) Check(LibMpv.mpv_set_option_string(_handle, name, value), name);
            Check(LibMpv.mpv_initialize(_handle), "initialize");
            Check(LibMpv.mpv_stream_cb_add_ro(_handle, Protocol, IntPtr.Zero, _open), "stream protocol");
        }
        catch
        {
            LibMpv.mpv_terminate_destroy(_handle);
            throw;
        }

        _onEvent = onEvent;
        _events = new Thread(Listen) { IsBackground = true, Name = "libmpv events" };
        _events.Start();
    }

    /// <summary>Makes a stream loadable by libmpv, at <see cref="Url"/> of the returned number (never 0), until
    /// <see cref="Remove"/>.</summary>
    public long Add(Stream stream)
    {
        var id = Interlocked.Increment(ref _lastStream);
        _streams[id] = new MpvStream(stream);
        return id;
    }

    public static string Url(long id) => $"{Protocol}://{id}";

    /// <summary>Closes the stream now, even if libmpv has not finished with it: it then reads errors.</summary>
    public void Remove(long id)
    {
        if (_streams.TryRemove(id, out var stream)) stream.Dispose();
    }

    public bool Set(string name, string value) => LibMpv.mpv_set_property_string(_handle, name, value) >= 0;

    public bool Set(string name, double value) => Set(name, value.ToString("R", CultureInfo.InvariantCulture));

    public bool Set(string name, bool value) => Set(name, value ? "yes" : "no");

    /// <summary>Null when the property is not available now.</summary>
    public string? GetString(string name)
    {
        var pointer = LibMpv.mpv_get_property_string(_handle, name);
        if (pointer == IntPtr.Zero) return null;
        try
        {
            return Marshal.PtrToStringUTF8(pointer);
        }
        finally
        {
            LibMpv.mpv_free(pointer);
        }
    }

    public double? GetDouble(string name) =>
        LibMpv.mpv_get_property(_handle, name, LibMpv.FormatDouble, out var value) >= 0 ? value : null;

    /// <param name="command">As in input.conf. Only our own words and numbers go in here, so nothing needs quoting.</param>
    public bool Command(string command) => LibMpv.mpv_command_string(_handle, command) >= 0;

    public void Observe(string flagProperty) =>
        Check(LibMpv.mpv_observe_property(_handle, 0, flagProperty, LibMpv.FormatFlag), flagProperty);

    public void Dispose()
    {
        if (_disposing) return;
        _disposing = true;
        LibMpv.mpv_wakeup(_handle);
        _events.Join();
        LibMpv.mpv_terminate_destroy(_handle);
        foreach (var id in _streams.Keys) Remove(id);
    }

    private void Listen()
    {
        while (!_disposing)
        {
            var next = Marshal.PtrToStructure<LibMpv.Event>(LibMpv.mpv_wait_event(_handle, 1));
            if (next.Id == LibMpv.EventShutdown) return;
            if (next.Id != 0) _onEvent?.Invoke(next);
        }
    }

    private MpvStream? Find(IntPtr cookie) => _streams.GetValueOrDefault(cookie);

    private int Open(IntPtr userData, IntPtr uri, IntPtr info)
    {
        var address = Marshal.PtrToStringUTF8(uri);
        if (address is null || !long.TryParse(address.AsSpan(Protocol.Length + 3), out var id) ||
            !_streams.TryGetValue(id, out var stream) || stream.Seek(0) < 0)
            return (int)LibMpv.ErrorLoadingFailed;

        Marshal.StructureToPtr(new LibMpv.StreamInfo
        {
            Cookie = (IntPtr)id,
            Read = Marshal.GetFunctionPointerForDelegate(_read),
            Seek = Marshal.GetFunctionPointerForDelegate(_seek),
            Size = Marshal.GetFunctionPointerForDelegate(_size),
            Close = Marshal.GetFunctionPointerForDelegate(_close),
        }, info, false);
        return 0;
    }

    private static void Check(int result, string what)
    {
        if (result < 0)
            throw new InvalidOperationException(
                $"libmpv refused {what}: {Marshal.PtrToStringUTF8(LibMpv.mpv_error_string(result))}");
    }

    // These run on libmpv's threads; an exception escaping into native code would crash the process,
    // so a failing stream just returns an error.
    private sealed class MpvStream(Stream stream) : IDisposable
    {
        private byte[] _buffer = [];
        private bool _closed;

        public long Read(IntPtr destination, ulong length) => Guarded(() =>
        {
            var wanted = (int)Math.Min(length, 1 << 20);
            if (wanted > _buffer.Length) _buffer = new byte[wanted];
            var read = stream.Read(_buffer, 0, wanted);
            Marshal.Copy(_buffer, 0, destination, read);
            return read;
        }, LibMpv.ErrorGeneric);

        public long Seek(long offset) => Guarded(() => stream.Position = offset, LibMpv.ErrorGeneric);

        public long Size() => Guarded(() => stream.Length, LibMpv.ErrorUnsupported);

        public void Dispose()
        {
            lock (stream)
            {
                _closed = true;
                stream.Dispose();
            }
        }

        private long Guarded(Func<long> action, long fallback)
        {
            try
            {
                lock (stream) return _closed ? fallback : action();
            }
            catch (Exception)
            {
                return fallback;
            }
        }
    }
}