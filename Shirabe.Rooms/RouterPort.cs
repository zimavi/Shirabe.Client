using System.Diagnostics;
using System.Net;
using System.Net.Sockets;

using Mono.Nat;

namespace Shirabe.Rooms;

/// <summary>A port the home router forwards to this computer, asked for over UPnP, until closed.</summary>
/// <param name="outside">Where the internet reaches it; null when the router's own address is not a public one.</param>
public sealed class RouterPort(IPEndPoint? outside, Func<Task> close)
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(5);

    public IPEndPoint? Outside { get; } = outside;

    /// <summary>Takes the forwarding off the router; safe to call more than once.</summary>
    public Task CloseAsync() => Interlocked.Exchange(ref close!, null)?.Invoke() ?? Task.CompletedTask;

    /// <summary>
    /// Asks the first router that answers to forward this UDP port; null when none does within five seconds.
    /// </summary>
    public static async Task<RouterPort?> OpenAsync(int port)
    {
        var found = new TaskCompletionSource<RouterPort>(TaskCreationOptions.RunContinuationsAsynchronously);
        var late = false;

        async void OnFound(object? sender, DeviceEventArgs e)
        {
            try
            {
                // shortcut: no expiry, so a crash leaves it on the router; renew a timed one if that bothers anyone
                var router = e.Device;
                var mapping = await router.CreatePortMapAsync(
                    new Mapping(Protocol.Udp, port, port, 0, "Shirabe room"));
                var opened = await ForwardedAsync(router.GetExternalIPAsync, mapping.PublicPort,
                    () => RemoveAsync(router, mapping));
                // A second router, or an answer nobody waits for any more, keeps nothing open.
                if (Volatile.Read(ref late) || !found.TrySetResult(opened)) await opened.CloseAsync();
            }
            catch (Exception ex) // a router's own idea of UPnP must not break the room
            {
                Trace.WriteLine($"UPnP: {ex.Message}");
            }
        }

        NatUtility.DeviceFound += OnFound;
        try
        {
            NatUtility.StartDiscovery(NatProtocol.Upnp);
            return await found.Task.WaitAsync(Patience).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is TimeoutException or SocketException)
        {
            Volatile.Write(ref late, true);
            // It may have come just as the wait ran out.
            return found.Task.IsCompletedSuccessfully ? found.Task.Result : null;
        }
        finally
        {
            NatUtility.DeviceFound -= OnFound;
            NatUtility.StopDiscovery();
        }
    }

    // The forwarding is there by now, so nothing here may fail: it would be left on the router, with no one to remove it.
    internal static async Task<RouterPort> ForwardedAsync(Func<Task<IPAddress>> address, int port, Func<Task> remove)
    {
        IPEndPoint? outside = null;
        try
        {
            var seen = await address().ConfigureAwait(false);
            if (RoomAddresses.IsPublic(seen)) outside = new IPEndPoint(seen, port);
        }
        catch (Exception ex) // some routers answer with an empty address
        {
            Trace.WriteLine($"UPnP: {ex.Message}");
        }

        return new RouterPort(outside, remove);
    }

    private static async Task RemoveAsync(INatDevice router, Mapping mapping)
    {
        try
        {
            await router.DeletePortMapAsync(mapping).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"UPnP: {ex.Message}");
        }
    }
}