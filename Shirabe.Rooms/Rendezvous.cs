using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;

namespace Shirabe.Rooms;

/// <summary>Which outside services a room may use, each a list of <c>name:port</c>.</summary>
public sealed record InternetLookup(IReadOnlyList<string> Stun, IReadOnlyList<string> Dht);

/// <summary>
/// Host and member finding each other through the DHT. The host writes its addresses in the slot <c>host</c>, a member
/// theirs in one of <c>join0</c> to <c>join9</c>. The host then sends to the member while the member dials the host,
/// which opens both routers.
/// </summary>
internal static class Rendezvous
{
    private const string HostSlot = "host";
    private const int JoinSlots = 10;
    private const int MaxListed = 8;

    private static readonly TimeSpan HostPutsEvery = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan HostLooksEvery = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan NodesKeptFor = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan PunchFor = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan PunchEvery = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan MemberLooksEvery = TimeSpan.FromSeconds(2);

    /// <summary>Runs until the room closes: keeps the host's entry there and answers whoever writes a join entry.</summary>
    public static Task HostAsync(UdpMux mux, Dht dht, IReadOnlyList<IPEndPoint> addresses, CancellationToken stop) =>
        Task.WhenAll(
            Quietly(async () =>
            {
                while (true)
                {
                    var stored = await dht.PutAsync(HostSlot, List(addresses), stop).ConfigureAwait(false);
                    // Nowhere yet: soon again, not in ten minutes.
                    await Task.Delay(stored > 0 ? HostPutsEvery : HostLooksEvery, stop).ConfigureAwait(false);
                }
            }),
            Task.WhenAll(Enumerable.Range(0, JoinSlots).Select(n => Quietly(() => WatchAsync(mux, dht, n, stop)))));

    private static async Task WatchAsync(UdpMux mux, Dht dht, int number, CancellationToken stop)
    {
        var slot = $"join{number}";
        var nodes = new List<Dht.Node>();
        var found = Stopwatch.StartNew();
        var seen = 0L;
        while (true)
        {
            // Asking the same nodes again is a few packets; finding them is many.
            if (nodes.Count == 0 || found.Elapsed > NodesKeptFor)
            {
                nodes = await dht.LookupAsync(slot, stop).ConfigureAwait(false);
                found.Restart();
            }

            if (await dht.ReadAsync(slot, nodes).ConfigureAwait(false) is { } entry && entry.Sequence > seen)
            {
                seen = entry.Sequence;
                _ = Quietly(() => PunchAsync(mux, Addresses(entry.Text), stop));
            }

            await Task.Delay(HostLooksEvery, stop).ConfigureAwait(false);
        }
    }

    private static async Task PunchAsync(UdpMux mux, IReadOnlyList<IPEndPoint> to, CancellationToken stop)
    {
        for (var passed = Stopwatch.StartNew(); passed.Elapsed < PunchFor;)
        {
            foreach (var address in to) mux.Punch(address);
            await Task.Delay(PunchEvery, stop).ConfigureAwait(false);
        }
    }

    /// <summary>Runs until connected: says where this member is, and dials every address the host lists.</summary>
    public static Task MemberAsync(Dht dht, IReadOnlyList<IPEndPoint> addresses, Action<IPEndPoint> dial,
        CancellationToken stop)
    {
        // Two members joining at once may pick the same one; the host still sees one of them, then the other.
        var slot = $"join{Random.Shared.Next(JoinSlots)}";
        var dialled = new ConcurrentDictionary<IPEndPoint, bool>();
        return Task.WhenAll(
            Quietly(async () =>
            {
                while (true)
                {
                    await dht.PutAsync(slot, List(addresses), stop).ConfigureAwait(false);
                    await Task.Delay(MemberLooksEvery * 4, stop).ConfigureAwait(false);
                }
            }),
            Quietly(async () =>
            {
                while (true)
                {
                    var nodes = await dht.LookupAsync(HostSlot, stop).ConfigureAwait(false);
                    if (await dht.ReadAsync(HostSlot, nodes).ConfigureAwait(false) is { } entry)
                        foreach (var address in Addresses(entry.Text))
                            if (dialled.TryAdd(address, true))
                                dial(address);
                    await Task.Delay(MemberLooksEvery, stop).ConfigureAwait(false);
                }
            }));
    }

    private static string List(IReadOnlyList<IPEndPoint> addresses) => string.Join(' ', addresses.Take(MaxListed));

    // From whoever has the link: a few ordinary addresses and no more.
    private static List<IPEndPoint> Addresses(string text) => text.Split(' ', StringSplitOptions.RemoveEmptyEntries)
        .Select(part => IPEndPoint.TryParse(part, out var address) ? address : null)
        .OfType<IPEndPoint>()
        .Where(a => a.Port > 0 && !a.Address.Equals(IPAddress.Any) && !a.Address.Equals(IPAddress.IPv6Any) &&
                    !a.Address.Equals(IPAddress.Broadcast) && !a.Address.IsIPv6Multicast &&
                    a.Address.GetAddressBytes() is not [>= 224 and <= 239, _, _, _])
        .Take(MaxListed)
        .ToList();

    private static async Task Quietly(Func<Task> run)
    {
        try
        {
            await Task.Run(run).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception e) // the link's own addresses still work
        {
            Trace.WriteLine($"Room lookup: {e}");
        }
    }
}