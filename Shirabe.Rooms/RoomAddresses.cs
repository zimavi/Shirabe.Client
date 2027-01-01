using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace Shirabe.Rooms;

/// <summary>One address of one network adapter.</summary>
public sealed record AdapterAddress(string Adapter, IPAddress Address, bool HasGateway);

/// <summary>Which of this computer's addresses go into an invite link, which holds only a few.</summary>
public static class RoomAddresses
{
    // Adapters that only reach this computer's own virtual machines and containers, unless they have a gateway:
    // inside a Hyper-V or Azure machine, or behind a Hyper-V external switch, that one is the real network.
    private static readonly string[] Virtual =
        ["vethernet", "virtualbox", "vmware", "hyper-v", "wsl", "docker", "veth", "virbr", "br-"];

    private static readonly string[] Vpn = ["radmin", "hamachi", "zerotier", "tailscale", "wireguard"];

    public static IReadOnlyList<AdapterAddress> Local()
    {
        var found = new List<AdapterAddress>();
        foreach (var adapter in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (adapter.OperationalStatus != OperationalStatus.Up ||
                adapter.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;

            var properties = adapter.GetIPProperties();
            var gateway = properties.GatewayAddresses.Count > 0;
            found.AddRange(properties.UnicastAddresses.Select(a =>
                new AdapterAddress($"{adapter.Name} {adapter.Description}", a.Address, gateway)));
        }

        return found;
    }

    /// <summary>How many a DHT entry lists; a link has room for fewer.</summary>
    public const int MaxListed = 8;

    /// <summary>
    /// Public addresses first (one of each family), then VPNs, then the home network, the one with a way out ahead.
    /// </summary>
    public static IReadOnlyList<IPEndPoint> Pick(IEnumerable<AdapterAddress> addresses, int port,
        int max = InviteLink.MaxAddresses)
    {
        var ranked = addresses
            .Where(a => Usable(a.Address) && (a.HasGateway || !Named(a.Adapter, Virtual)))
            .Select(a => (a.Address, a.HasGateway, Kind: IsVpn(a) ? 1 : IsHome(a.Address) ? 2 : 0))
            .OrderBy(a => a.Kind)
            .ThenBy(a => a.Kind == 2 && !a.HasGateway)
            .ThenBy(a => a.Address.AddressFamily == AddressFamily.InterNetworkV6)
            .ToList();

        return ranked
            // A computer often has several public IPv6 addresses for the same link.
            .DistinctBy(a => a.Kind == 0 ? (object)(a.Kind, a.Address.AddressFamily) : a.Address)
            .Take(max)
            .Select(a => new IPEndPoint(a.Address, port))
            .ToList();
    }

    /// <summary>
    /// The same list with the address the internet sees in front: it is the one a friend elsewhere needs.
    /// </summary>
    public static IReadOnlyList<IPEndPoint> WithPublic(IPEndPoint? seen, IReadOnlyList<IPEndPoint> picked,
        int max = InviteLink.MaxAddresses) =>
        seen is null ? picked : picked.Where(p => !p.Address.Equals(seen.Address)).Prepend(seen).Take(max).ToList();

    private static bool Usable(IPAddress a) =>
        !IPAddress.IsLoopback(a) && (a.AddressFamily == AddressFamily.InterNetwork
            ? a.GetAddressBytes() is not [169, 254, ..] and not [0, ..] and not [>= 224, ..]
            : !a.IsIPv6LinkLocal && !a.IsIPv6Multicast && !a.IsIPv6SiteLocal && !a.IsIPv4MappedToIPv6);

    // Hamachi (25/8), Radmin (26/8) and Tailscale (100.64/10) have their own ranges.
    private static bool IsVpn(AdapterAddress a) =>
        Named(a.Adapter, Vpn) || a.Address.GetAddressBytes() is [25 or 26, _, _, _] or [100, >= 64 and <= 127, _, _];

    /// <summary>
    /// Whether the internet can reach it. A router behind another router, or behind the provider's, has none.
    /// </summary>
    public static bool IsPublic(IPAddress a) => a.AddressFamily == AddressFamily.InterNetwork && Usable(a) &&
                                                !IsHome(a) && a.GetAddressBytes() is not [100, >= 64 and <= 127, _, _];

    private static bool IsHome(IPAddress a) => a.AddressFamily == AddressFamily.InterNetworkV6
        ? a.IsIPv6UniqueLocal
        : a.GetAddressBytes() is [10, ..] or [172, >= 16 and <= 31, ..] or [192, 168, ..];

    private static bool Named(string adapter, string[] names) =>
        names.Any(name => adapter.Contains(name, StringComparison.OrdinalIgnoreCase));
}