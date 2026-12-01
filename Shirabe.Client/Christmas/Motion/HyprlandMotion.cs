using System.Diagnostics;
using System.Net.Sockets;
using System.Text.Json;

using Avalonia;

namespace Shirabe.Client.Christmas.Motion;

/// <summary>
/// Asks Hyprland over its request socket where the window of this process is: a few times a second while it rests, and
/// about as often as the snow moves for a while after it moved. Hyprland has no event for a window being dragged.
/// </summary>
/// <param name="socketPath">The request socket, <c>.socket.sock</c>.</param>
/// <param name="processId">Whose window is meant.</param>
public sealed class HyprlandMotion(string socketPath, int processId) : IWindowMotionSource
{
    private static readonly TimeSpan Resting = TimeSpan.FromMilliseconds(200);
    private static readonly TimeSpan Moving = TimeSpan.FromMilliseconds(33);
    private static readonly TimeSpan StillMoving = TimeSpan.FromSeconds(1); // after the last change
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(1); // for one answer

    private CancellationTokenSource? _running;
    private volatile object? _position; // a boxed Point, so that it is replaced in one go
    private bool _failed;

    public Point? Position => (Point?)_position;

    /// <summary>The source for the running Hyprland, or null when its socket cannot be named.</summary>
    public static HyprlandMotion? FromEnvironment(Func<string, string?> variable) =>
        variable("XDG_RUNTIME_DIR") is { Length: > 0 } runtime
        && variable("HYPRLAND_INSTANCE_SIGNATURE") is { Length: > 0 } instance
            ? new HyprlandMotion(Path.Combine(runtime, "hypr", instance, ".socket.sock"), Environment.ProcessId)
            : null;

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

    /// <summary>The place of the process's window in the answer to <c>j/clients</c>; null when it has none.</summary>
    public static Point? Parse(ReadOnlyMemory<byte> clients, int processId)
    {
        using var document = JsonDocument.Parse(clients);
        foreach (var client in document.RootElement.EnumerateArray())
        {
            if (client.GetProperty("pid").GetInt32() != processId) continue;

            var at = client.GetProperty("at");
            return new Point(at[0].GetDouble(), at[1].GetDouble());
        }

        return null;
    }

    private async Task FollowAsync(CancellationToken stop)
    {
        var changed = Stopwatch.GetTimestamp() - Stopwatch.Frequency * 10; // at rest to begin with
        Point? last = null;
        try
        {
            while (!stop.IsCancellationRequested)
            {
                var position = Parse(await AskAsync(stop).ConfigureAwait(false), processId);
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
            Trace.WriteLine($"Hyprland does not tell where the window is: {ex.Message}");
        }
    }

    // One question, one connection: Hyprland closes it after the answer.
    private async Task<byte[]> AskAsync(CancellationToken stop)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop);
        timeout.CancelAfter(Patience);

        using var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        await socket.ConnectAsync(new UnixDomainSocketEndPoint(socketPath), timeout.Token).ConfigureAwait(false);
        await socket.SendAsync("j/clients"u8.ToArray(), timeout.Token).ConfigureAwait(false);

        using var answer = new MemoryStream();
        await using var stream = new NetworkStream(socket);
        await stream.CopyToAsync(answer, timeout.Token).ConfigureAwait(false);
        return answer.ToArray();
    }
}