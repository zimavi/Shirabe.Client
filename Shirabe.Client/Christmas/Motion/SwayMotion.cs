using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text.Json;

using Avalonia;

namespace Shirabe.Client.Christmas.Motion;

/// <summary>Asks Sway for its tree of windows over its IPC socket (see sway-ipc(7)).</summary>
/// <remarks>
/// <b>Untested against a running Sway</b>: written from the documented protocol. Whether the tree follows a window
/// during a drag, rather than only at its end, is not known.
/// </remarks>
/// <param name="socketPath">The IPC socket, as in <c>SWAYSOCK</c>.</param>
/// <param name="processId">Whose window is meant.</param>
public sealed class SwayMotion(string socketPath, int processId) : PolledWindowMotion("Sway", socketPath)
{
    private const uint GetTree = 4;
    private const int LongestAnswer = 16 * 1024 * 1024; // far above any real tree

    // Every message: this word, the length of the payload and the type, both in the machine's byte order.
    private static ReadOnlySpan<byte> Magic => "i3-ipc"u8;

    private static int HeaderLength => Magic.Length + 2 * sizeof(uint);

    /// <summary>The source for the running Sway, or null when its socket is not named.</summary>
    public static SwayMotion? FromEnvironment(Func<string, string?> variable) =>
        variable("SWAYSOCK") is { Length: > 0 } path ? new SwayMotion(path, Environment.ProcessId) : null;

    /// <summary>
    /// The place of the process's window in the answer to <c>GET_TREE</c>, tiled or floating; null when it has none.
    /// </summary>
    public static Point? Parse(ReadOnlyMemory<byte> tree, int processId)
    {
        // Windows nest in containers, deeper than the parser allows on its own when there are many splits.
        using var document = JsonDocument.Parse(tree, new JsonDocumentOptions { MaxDepth = 256 });
        return Find(document.RootElement, processId);
    }

    private static Point? Find(JsonElement node, int processId)
    {
        // Only a window has a process; outputs, workspaces and containers do not.
        if (node.TryGetProperty("pid", out var pid) && pid.ValueKind == JsonValueKind.Number
                                                    && pid.GetInt32() == processId)
        {
            var rect = node.GetProperty("rect");
            return new Point(rect.GetProperty("x").GetDouble(), rect.GetProperty("y").GetDouble());
        }

        foreach (var list in (ReadOnlySpan<string>)["nodes", "floating_nodes"])
        {
            if (!node.TryGetProperty(list, out var children)) continue;

            foreach (var child in children.EnumerateArray())
                if (Find(child, processId) is { } found)
                    return found;
        }

        return null;
    }

    protected override async Task<Point?> AskAsync(Socket socket, CancellationToken cancellationToken)
    {
        await using var stream = new NetworkStream(socket);

        var question = new byte[HeaderLength]; // no payload: its length stays 0
        Magic.CopyTo(question);
        var type = GetTree;
        MemoryMarshal.Write(question.AsSpan(Magic.Length + sizeof(uint)), in type);
        await stream.WriteAsync(question, cancellationToken).ConfigureAwait(false);

        var header = new byte[HeaderLength];
        await stream.ReadExactlyAsync(header, cancellationToken).ConfigureAwait(false);
        var length = MemoryMarshal.Read<uint>(header.AsSpan(Magic.Length));
        if (!header.AsSpan().StartsWith(Magic) || length > LongestAnswer)
            throw new IOException("The answer is not one of the IPC protocol.");

        var answer = new byte[length];
        await stream.ReadExactlyAsync(answer, cancellationToken).ConfigureAwait(false);
        return Parse(answer, processId);
    }
}