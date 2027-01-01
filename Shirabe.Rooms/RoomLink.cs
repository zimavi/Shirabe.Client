using System.Diagnostics;
using System.Net;

using LiteNetLib;

namespace Shirabe.Rooms;

/// <summary>
/// The network end both sides share: LiteNetLib's reliable, ordered UDP, with every event and timer on one loop.
/// </summary>
internal sealed class RoomLink : IDisposable
{
    public const string Key = "shirabe-room-1";

    // How long a goodbye gets to arrive before the connection is cut.
    private static readonly TimeSpan Linger = TimeSpan.FromMilliseconds(300);

    private readonly CancellationTokenSource _stop = new();
    private readonly List<(long At, Action Run)> _later = [];
    private Task _loop = Task.CompletedTask;
    // Parts of a song waiting in a connection's queue; few, so that what else is said does not wait behind them.
    private const int QueuedParts = 48;
    private UdpMux? _mux;

    public RoomLink()
    {
        Manager = new NetManager(Events)
        {
            IPv6Enabled = false, // it only ever talks to the mux, on loopback
            DisconnectTimeout = 10_000,
            // A frame is at most MaxFrameBytes; this allows it at the smallest packet size, and no more.
            MaxFragmentsCount = 6000,
        };
    }

    public EventBasedNetListener Events { get; } = new();

    public NetManager Manager { get; }

    /// <summary>The socket others reach; only after <see cref="Start"/>.</summary>
    public UdpMux Mux => _mux!;

    public int Port => _mux?.Port ?? 0;

    /// <exception cref="IOException">The port is taken.</exception>
    public void Start(int port, bool takeStrangers)
    {
        var mux = new UdpMux(port, takeStrangers);
        if (!Manager.Start(IPAddress.Loopback, IPAddress.IPv6Loopback, 0))
        {
            mux.Dispose();
            throw new IOException("The room's transport could not be started.");
        }

        mux.Start(Manager.LocalPort);
        _mux = mux;
        _loop = Task.Run(RunAsync);
    }

    public void After(TimeSpan delay, Action run)
    {
        lock (_later) _later.Add((Environment.TickCount64 + (long)delay.TotalMilliseconds, run));
    }

    /// <summary>Run on every turn of the loop: feeds the songs being sent.</summary>
    public event Action? Turned;

    public static void Feed(NetPeer peer, SongSender songs, Action<RoomMessage> send)
    {
        // Reading the file takes a turn's time at most: a slow disk must not hold up what else is said and heard.
        var until = Environment.TickCount64 + 20;
        while (peer.ConnectionState == ConnectionState.Connected &&
               peer.GetPacketsCountInReliableQueue(0, true) < QueuedParts && songs.Next() is { } part)
        {
            send(part);
            if (Environment.TickCount64 >= until) break;
        }
    }

    public void CloseSoon(NetPeer peer) => After(Linger, () => peer.Disconnect());

    private async Task RunAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                Manager.PollEvents();
                (long At, Action Run)[] due;
                lock (_later)
                {
                    due = _later.Where(l => l.At <= Environment.TickCount64).ToArray();
                    _later.RemoveAll(due.Contains);
                }

                foreach (var (_, run) in due) run();
                Turned?.Invoke();
            }
            catch (Exception e) // one bad handler must not silence the room
            {
                Trace.WriteLine($"Room network: {e}");
            }

            await Task.Delay(15).ConfigureAwait(false);
        }
    }

    public void Dispose()
    {
        if (_stop.IsCancellationRequested) return;
        _stop.Cancel();
        _loop.Wait(TimeSpan.FromSeconds(1));
        Manager.Stop();
        _mux?.Dispose();
    }

    /// <summary>Lets goodbyes out, then stops.</summary>
    public async Task CloseAsync()
    {
        if (!_stop.IsCancellationRequested) await Task.Delay(Linger).ConfigureAwait(false);
        Dispose();
    }
}