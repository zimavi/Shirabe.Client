using System.Diagnostics;
using System.Net.Sockets;
using System.Text.Json;

using Avalonia;

namespace Shirabe.Client.Christmas.Motion;

/// <summary>
/// Asks a compositor over a Unix socket where the window of this process is: a few times a second while it rests, and
/// about as often as the snow moves for a while after it moved. For compositors without an event for a window being
/// dragged.
/// </summary>
/// <param name="compositor">Its name, for the log.</param>
/// <param name="socketPath">The socket to ask on.</param>
public abstract class PolledWindowMotion(string compositor, string socketPath) : IWindowMotionSource
{
    private static readonly TimeSpan Resting = TimeSpan.FromMilliseconds(200);
    private static readonly TimeSpan Moving = TimeSpan.FromMilliseconds(33);
    private static readonly TimeSpan StillMoving = TimeSpan.FromSeconds(1); // after the last change
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(1); // for one answer

    private CancellationTokenSource? _running;
    private volatile object? _position; // a boxed Point, so that it is replaced in one go
    private bool _failed;

    public Point? Position => (Point?)_position;

    public void Start()
    {
        // After a failure it stays quiet: the compositor is gone or speaks another language.
        if (_running is not null || _failed) return;

        _running = new CancellationTokenSource();
        var token = _running.Token;
        _ = Task.Run(() => FollowAsync(token), token);
    }

    public void Stop()
    {
        _running?.Cancel();
        _running = null;
        _position = null;
    }

    /// <summary>One question on a new connection, and the answer read from it.</summary>
    protected abstract Task<Point?> AskAsync(Socket socket, CancellationToken cancellationToken);

    private async Task FollowAsync(CancellationToken stop)
    {
        var changed = Stopwatch.GetTimestamp() - Stopwatch.Frequency * 10; // at rest to begin with
        Point? last = null;
        try
        {
            while (!stop.IsCancellationRequested)
            {
                Point? position;
                using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop))
                using (var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified))
                {
                    timeout.CancelAfter(Patience);
                    await socket.ConnectAsync(new UnixDomainSocketEndPoint(socketPath), timeout.Token)
                        .ConfigureAwait(false);
                    position = await AskAsync(socket, timeout.Token).ConfigureAwait(false);
                }

                if (stop.IsCancellationRequested) return; // an answer that came after Stop is not kept

                if (position != last) changed = Stopwatch.GetTimestamp();
                last = position;
                _position = position;

                var moving = Stopwatch.GetElapsedTime(changed) < StillMoving;
                await Task.Delay(moving ? Moving : Resting, stop).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            // Stopped on purpose.
        }
        catch (Exception ex) when (ex is SocketException or IOException or JsonException or OperationCanceledException
                                       or InvalidOperationException or KeyNotFoundException
                                       or IndexOutOfRangeException or FormatException)
        {
            _failed = true;
            _position = null;
            Trace.WriteLine($"{compositor} does not tell where the window is: {ex.Message}");
        }
    }
}