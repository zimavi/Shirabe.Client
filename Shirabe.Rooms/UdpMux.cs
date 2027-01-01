using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;

namespace Shirabe.Rooms;

/// <summary>
/// The one UDP socket a room shows to the world. STUN and DHT are taken out here; everything else is carried to and
/// from the transport over this computer's loopback, through one local socket per remote address. One socket for all
/// of it, because a router's opening belongs to the port that made it.
/// </summary>
internal sealed class UdpMux : IDisposable
{
    // shortcut: a flood of made-up senders can fill these for a minute and keep new members out meanwhile
    private const int MaxRelays = 256;
    private const long IdleMs = 60_000;
    private const uint StunCookie = 0x2112A442;

    // Sent at an address to open this side's router for what comes back; it means nothing else.
    private static readonly byte[] PunchText = "SHRBPUNCH1"u8.ToArray();

    private sealed class Relay(Socket local)
    {
        public Socket Local { get; } = local;
        public long Used;
    }

    private readonly Socket _public;
    private readonly bool _takeStrangers;
    private readonly ConcurrentDictionary<IPEndPoint, Relay> _relays = new();
    private readonly ConcurrentDictionary<string, TaskCompletionSource<IPEndPoint?>> _asked = new();
    private readonly ConcurrentDictionary<string, (IPEndPoint From,
        TaskCompletionSource<Dictionary<string, object>?> Answer)> _dht = new();
    private IPEndPoint _transport = null!;
    private volatile bool _closed;

    /// <param name="port">The public port; 0 for a random one.</param>
    /// <param name="takeStrangers">Whether someone never written to may start talking: the host's side.</param>
    /// <exception cref="IOException">The port is taken.</exception>
    public UdpMux(int port, bool takeStrangers)
    {
        _takeStrangers = takeStrangers;
        var six = Socket.OSSupportsIPv6;
        _public = new Socket(six ? AddressFamily.InterNetworkV6 : AddressFamily.InterNetwork, SocketType.Dgram,
            ProtocolType.Udp)
        { ReceiveBufferSize = 1 << 20, SendBufferSize = 1 << 20 };
        try
        {
            if (six) _public.DualMode = true;
            _public.Bind(new IPEndPoint(six ? IPAddress.IPv6Any : IPAddress.Any, port));
        }
        catch (SocketException e)
        {
            _public.Dispose();
            throw new IOException($"UDP port {port} could not be opened.", e);
        }

        IgnoreResets(_public);
    }

    public int Port => ((IPEndPoint)_public.LocalEndPoint!).Port;

    /// <param name="transportPort">Where the transport listens on 127.0.0.1.</param>
    public void Start(int transportPort)
    {
        _transport = new IPEndPoint(IPAddress.Loopback, transportPort);
        _ = Task.Run(ReceiveAsync);
    }

    /// <summary>Where the transport sends to reach <paramref name="remote"/>; null when there is no room for one.</summary>
    public IPEndPoint? LocalFor(IPEndPoint remote) =>
        RelayFor(remote) is { } relay ? (IPEndPoint)relay.Local.LocalEndPoint! : null;

    /// <summary>How the internet sees this socket, by a STUN server's word; null when it does not answer.</summary>
    public async Task<IPEndPoint?> StunAsync(IPEndPoint server, TimeSpan timeout)
    {
        var request = new byte[20];
        request[1] = 1; // binding request
        BinaryPrimitives.WriteUInt32BigEndian(request.AsSpan(4), StunCookie);
        RandomNumberGenerator.Fill(request.AsSpan(8));

        var id = Convert.ToHexString(request, 8, 12);
        var answer = _asked[id] = new(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            Send(request, server);
            return await answer.Task.WaitAsync(timeout).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            return null;
        }
        finally
        {
            _asked.TryRemove(id, out _);
        }
    }

    /// <summary>Sends a DHT query and waits for that node's answer; null when none comes.</summary>
    public async Task<Dictionary<string, object>?> AskDhtAsync(byte[] transaction, byte[] packet, IPEndPoint node,
        TimeSpan timeout)
    {
        var id = Convert.ToHexString(transaction);
        var answer = new TaskCompletionSource<Dictionary<string, object>?>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        _dht[id] = (node, answer);
        try
        {
            Send(packet, node);
            return await answer.Task.WaitAsync(timeout).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            return null;
        }
        finally
        {
            _dht.TryRemove(id, out _);
        }
    }

    public void Punch(IPEndPoint to) => Send(PunchText, to);

    private void Send(ReadOnlySpan<byte> data, IPEndPoint to)
    {
        try
        {
            if (_public.AddressFamily == AddressFamily.InterNetworkV6 && to.AddressFamily == AddressFamily.InterNetwork)
                to = new IPEndPoint(to.Address.MapToIPv6(), to.Port);
            _public.SendTo(data, SocketFlags.None, to);
        }
        catch (Exception e) when (e is SocketException or ObjectDisposedException)
        {
            // No route to that address, or closing: UDP promises nothing anyway.
        }
    }

    // Windows turns "port unreachable" from the other side into an error on the next receive.
    private static void IgnoreResets(Socket socket)
    {
        if (OperatingSystem.IsWindows()) socket.IOControl(unchecked((int)0x9800000C), [0], null);
    }

    private Relay? RelayFor(IPEndPoint remote)
    {
        if (_relays.TryGetValue(remote, out var known)) return known;

        if (_relays.Count >= MaxRelays)
            foreach (var (address, idle) in _relays)
                if (Environment.TickCount64 - Interlocked.Read(ref idle.Used) > IdleMs &&
                    _relays.TryRemove(address, out _))
                    idle.Local.Dispose();
        if (_relays.Count >= MaxRelays || _closed) return null;

        var local = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp)
        { ReceiveBufferSize = 1 << 20 };
        local.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        IgnoreResets(local);

        var relay = new Relay(local) { Used = Environment.TickCount64 };
        var kept = _relays.GetOrAdd(remote, relay);
        if (kept != relay) local.Dispose();
        else _ = Task.Run(() => CarryOutAsync(relay, remote));
        return kept;
    }

    // From the transport to the world.
    private async Task CarryOutAsync(Relay relay, IPEndPoint remote)
    {
        var buffer = new byte[65536];
        var any = new IPEndPoint(IPAddress.Loopback, 0);
        try
        {
            while (!_closed)
            {
                var got = await relay.Local.ReceiveFromAsync(buffer, SocketFlags.None, any).ConfigureAwait(false);
                // Anything else on this computer could write to that port too.
                if (!got.RemoteEndPoint.Equals(_transport)) continue;
                Interlocked.Exchange(ref relay.Used, Environment.TickCount64);
                Send(buffer.AsSpan(0, got.ReceivedBytes), remote);
            }
        }
        catch (Exception e) when (e is SocketException or ObjectDisposedException)
        {
        }
    }

    // From the world to the transport.
    private async Task ReceiveAsync()
    {
        var buffer = new byte[65536];
        var any = new IPEndPoint(
            _public.AddressFamily == AddressFamily.InterNetworkV6 ? IPAddress.IPv6Any : IPAddress.Any, 0);
        while (!_closed)
        {
            try
            {
                var got = await _public.ReceiveFromAsync(buffer, SocketFlags.None, any).ConfigureAwait(false);
                var from = (IPEndPoint)got.RemoteEndPoint;
                if (from.Address.IsIPv4MappedToIPv6) from = new IPEndPoint(from.Address.MapToIPv4(), from.Port);

                var data = buffer.AsSpan(0, got.ReceivedBytes);
                if (data.Length >= 20 && BinaryPrimitives.ReadUInt32BigEndian(data[4..]) == StunCookie &&
                    _asked.TryGetValue(Convert.ToHexString(data.Slice(8, 12)), out var answer))
                {
                    answer.TrySetResult(MappedAddress(data));
                    continue;
                }

                if (data.SequenceEqual(PunchText)) continue;
                // A DHT packet, asked for or not: never the transport's, whose packets do not read as one.
                if (Bencode.TryDecode(data) is { } message && message.ContainsKey("y"))
                {
                    if (message.GetValueOrDefault("t") is byte[] t &&
                        _dht.TryGetValue(Convert.ToHexString(t), out var query) && query.From.Equals(from))
                        query.Answer.TrySetResult(message);
                    continue;
                }

                var relay = _takeStrangers ? RelayFor(from) : _relays.GetValueOrDefault(from);
                if (relay is null) continue;
                Interlocked.Exchange(ref relay.Used, Environment.TickCount64);
                relay.Local.SendTo(data, SocketFlags.None, _transport);
            }
            catch (Exception e) when (e is SocketException or ObjectDisposedException)
            {
                // One bad datagram or one relay just closed; a closed public socket ends the loop above.
                if (!_closed) await Task.Delay(15).ConfigureAwait(false);
            }
        }
    }

    // XOR-MAPPED-ADDRESS, IPv4. An IPv6 address needs no STUN: the adapter has it.
    private static IPEndPoint? MappedAddress(ReadOnlySpan<byte> answer)
    {
        for (var i = 20; i + 4 <= answer.Length;)
        {
            var type = BinaryPrimitives.ReadUInt16BigEndian(answer[i..]);
            var length = BinaryPrimitives.ReadUInt16BigEndian(answer[(i + 2)..]);
            if (type == 0x0020 && length >= 8 && i + 12 <= answer.Length && answer[i + 5] == 1)
            {
                var port = BinaryPrimitives.ReadUInt16BigEndian(answer[(i + 6)..]) ^ (int)(StunCookie >> 16);
                var address = new byte[4];
                BinaryPrimitives.WriteUInt32BigEndian(address,
                    BinaryPrimitives.ReadUInt32BigEndian(answer[(i + 8)..]) ^ StunCookie);
                return port == 0 ? null : new IPEndPoint(new IPAddress(address), port);
            }

            i += 4 + ((length + 3) & ~3);
        }

        return null;
    }

    public void Dispose()
    {
        _closed = true;
        _public.Dispose();
        foreach (var relay in _relays.Values) relay.Local.Dispose();
        _relays.Clear();
    }
}