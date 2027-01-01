using System.Net;
using System.Net.Sockets;

namespace Shirabe.Rooms;

/// <summary>Which servers are asked how this computer looks from the internet.</summary>
public static class Stun
{
    public static IReadOnlyList<string> BuiltIn { get; } = ["stun.l.google.com:19302", "stun.cloudflare.com:3478"];

    // Enough for a spare or two; a long list would make opening a room slow.
    private const int MaxServers = 6;
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(2);

    /// <summary>The user's list, one <c>name:port</c> per line; the built-in one when there is none.</summary>
    public static IReadOnlyList<string> Servers(string typed) => Own(typed, BuiltIn);

    /// <summary>Like <see cref="Servers"/>, for the DHT's starting nodes.</summary>
    public static IReadOnlyList<string> DhtNodes(string typed) => Own(typed, Dht.BuiltIn);

    private static IReadOnlyList<string> Own(string typed, IReadOnlyList<string> builtIn)
    {
        var own = typed.Split(['\n', '\r', ' ', ','], StringSplitOptions.RemoveEmptyEntries)
            .Where(line => Parse(line) is not null).Take(MaxServers).ToList();
        return own.Count > 0 ? own : builtIn;
    }

    internal static (string Host, int Port)? Parse(string text)
    {
        var colon = text.LastIndexOf(':');
        return colon > 0 && int.TryParse(text[(colon + 1)..], out var port) && port is > 0 and <= ushort.MaxValue
            ? (text[..colon], port)
            : null;
    }

    // All at once: the first answer wins, and a server that is down costs no time.
    internal static async Task<(IPEndPoint? Server, IPEndPoint? Seen)> FindAsync(UdpMux mux,
        IReadOnlyList<string> servers)
    {
        var asking = servers.Select(name => AskAsync(mux, name)).ToList();
        while (asking.Count > 0)
        {
            var done = await Task.WhenAny(asking).ConfigureAwait(false);
            asking.Remove(done);
            var answer = await done.ConfigureAwait(false);
            if (answer.Seen is not null) return answer;
        }

        return default;
    }

    private static async Task<(IPEndPoint? Server, IPEndPoint? Seen)> AskAsync(UdpMux mux, string name)
    {
        if (Parse(name) is not var (host, port)) return default;

        try
        {
            var addresses = await Dns.GetHostAddressesAsync(host, AddressFamily.InterNetwork)
                .WaitAsync(Patience).ConfigureAwait(false);
            if (addresses.Length == 0) return default;

            var server = new IPEndPoint(addresses[0], port);
            return (server, await mux.StunAsync(server, Patience).ConfigureAwait(false));
        }
        catch (Exception e) when (e is SocketException or TimeoutException or ArgumentException)
        {
            return default;
        }
    }
}