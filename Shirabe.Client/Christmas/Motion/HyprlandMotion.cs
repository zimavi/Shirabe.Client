using System.Net.Sockets;
using System.Text.Json;

using Avalonia;

namespace Shirabe.Client.Christmas.Motion;

/// <summary>Asks Hyprland over its request socket.</summary>
/// <param name="socketPath">The request socket, <c>.socket.sock</c>.</param>
/// <param name="processId">Whose window is meant.</param>
public sealed class HyprlandMotion(string socketPath, int processId) : PolledWindowMotion("Hyprland", socketPath)
{
    /// <summary>The source for the running Hyprland, or null when its socket cannot be named.</summary>
    public static HyprlandMotion? FromEnvironment(Func<string, string?> variable) =>
        variable("XDG_RUNTIME_DIR") is { Length: > 0 } runtime
        && variable("HYPRLAND_INSTANCE_SIGNATURE") is { Length: > 0 } instance
            ? new HyprlandMotion(Path.Combine(runtime, "hypr", instance, ".socket.sock"), Environment.ProcessId)
            : null;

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

    // Hyprland closes the connection after its answer.
    protected override async Task<Point?> AskAsync(Socket socket, CancellationToken cancellationToken)
    {
        await socket.SendAsync("j/clients"u8.ToArray(), cancellationToken).ConfigureAwait(false);

        using var answer = new MemoryStream();
        await using var stream = new NetworkStream(socket);
        await stream.CopyToAsync(answer, cancellationToken).ConfigureAwait(false);
        return Parse(answer.ToArray(), processId);
    }
}