using System.Diagnostics;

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

    public RoomLink()
    {
        Manager = new NetManager(Events)
        {
            IPv6Enabled = true,
            DisconnectTimeout = 10_000,
            // A frame is at most MaxFrameBytes; this allows it at the smallest packet size, and no more.
            MaxFragmentsCount = 6000,
        };
    }

    public EventBasedNetListener Events { get; } = new();

    public NetManager Manager { get; }

    public void Start(int port)
    {
        if (!Manager.Start(port)) throw new IOException($"UDP port {port} could not be opened.");
        _loop = Task.Run(RunAsync);
    }

    public void After(TimeSpan delay, Action run)
    {
        lock (_later) _later.Add((Environment.TickCount64 + (long)delay.TotalMilliseconds, run));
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
    }

    /// <summary>Lets goodbyes out, then stops.</summary>
    public async Task CloseAsync()
    {
        if (!_stop.IsCancellationRequested) await Task.Delay(Linger).ConfigureAwait(false);
        Dispose();
    }
}