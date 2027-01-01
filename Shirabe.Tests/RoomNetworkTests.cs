using System.Net;
using System.Security.Cryptography;
using System.Threading.Channels;

using Shirabe.Client.Services;
using Shirabe.Rooms;

using Xunit;

namespace Shirabe.Tests;

public class RoomNetworkTests
{
    private static readonly RoomSettings Settings = new(5, false, RoomPermission.Listen, 0);

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private static Task<T> Soon<T>(Task<T> task) => task.WaitAsync(TimeSpan.FromSeconds(10), Cancel);

    private static Task<T> Next<T>(ChannelReader<T> reader) => Soon(reader.ReadAsync(Cancel).AsTask());

    private static Task<RoomClient> Join(RoomServer server, RoomKeys room, ECDsa identity, params IPAddress[] at) =>
        RoomClient.ConnectAsync(
            new InviteLink(room.Secret, room.Hash, at.Select(a => new IPEndPoint(a, server.Port)).ToList()),
            identity, "Yuki", null, "1.0", TimeSpan.FromSeconds(5), Cancel);

    private sealed class Host : IAsyncDisposable
    {
        public readonly RoomKeys Keys = new();
        public readonly RoomServer Server;
        public readonly Channel<RoomPeer> Joining = Channel.CreateUnbounded<RoomPeer>();
        public readonly Channel<RoomMessage> Received = Channel.CreateUnbounded<RoomMessage>();
        public readonly Channel<RoomPeer> Left = Channel.CreateUnbounded<RoomPeer>();

        public Host()
        {
            Server = new RoomServer(Keys);
            Server.Joining += peer => Joining.Writer.TryWrite(peer);
            Server.Received += (_, message) => Received.Writer.TryWrite(message);
            Server.Left += peer => Left.Writer.TryWrite(peer);
            Server.Start();
        }

        public async ValueTask DisposeAsync()
        {
            await Server.DisposeAsync();
            Keys.Dispose();
        }
    }

    [Fact]
    public async Task AdmittedMember_TalksBothWays_AndIsSeenToLeave()
    {
        await using var host = new Host();
        using var identity = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        // The first address leads nowhere: the other one wins.
        var client = await Join(host.Server, host.Keys, identity, IPAddress.Parse("192.0.2.1"), IPAddress.Loopback);
        var peer = await Next(host.Joining.Reader);
        Assert.Equal("Yuki", peer.Request!.Nickname);

        peer.Admit(new Welcome(1, [], Settings));
        Assert.IsType<Welcome>(await Next(client.Messages));

        // Large enough to be sent in pieces, then one behind it: both arrive, in order.
        var entries = Enumerable.Range(0, RoomLimits.MaxQueue)
            .Select(i => new QueueEntry(Guid.NewGuid(), new RoomTrack(new string('x', 200), "a", "b", i), 0)).ToList();
        peer.Send(new Queue(1, null, entries));
        peer.Send(new Pong(1, 2, 3));
        Assert.Equal(entries, Assert.IsType<Queue>(await Next(client.Messages)).Entries);
        Assert.IsType<Pong>(await Next(client.Messages));

        client.Send(new Ping(7, 8));
        Assert.Equal(new Ping(7, 8), await Next(host.Received.Reader));

        await client.DisposeAsync();
        Assert.Same(peer, await Next(host.Left.Reader));
    }

    [Fact]
    public async Task ClosingTheRoom_TellsTheMembersWhy()
    {
        var host = new Host();
        using var identity = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        await using var client = await Join(host.Server, host.Keys, identity, IPAddress.Loopback);
        (await Next(host.Joining.Reader)).Admit(new Welcome(1, [], Settings));
        Assert.IsType<Welcome>(await Next(client.Messages));

        await host.DisposeAsync();

        Assert.IsType<Closed>(await Next(client.Messages));
        await client.Messages.Completion.WaitAsync(TimeSpan.FromSeconds(10), Cancel);
    }

    [Fact]
    public async Task Refusal_ArrivesBeforeTheConnectionEnds_OverIpv6()
    {
        await using var host = new Host();
        using var identity = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        await using var client = await Join(host.Server, host.Keys, identity, IPAddress.IPv6Loopback);

        (await Next(host.Joining.Reader)).Close(new Refused(RefusalReason.Declined));

        Assert.Equal(new Refused(RefusalReason.Declined), await Next(client.Messages));
        await client.Messages.Completion.WaitAsync(TimeSpan.FromSeconds(10), Cancel);
    }

    [Fact]
    public async Task SpeakingBeforeBeingAdmitted_EndsTheConnection()
    {
        await using var host = new Host();
        using var identity = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        await using var client = await Join(host.Server, host.Keys, identity, IPAddress.Loopback);
        var peer = await Next(host.Joining.Reader);

        client.Send(new Command(1, CommandKind.Pause));

        Assert.Same(peer, await Next(host.Left.Reader));
        Assert.False(host.Received.Reader.TryRead(out _));
    }

    [Fact]
    public async Task LinkToAnotherRoom_DoesNotConnect()
    {
        await using var host = new Host();
        using var closed = new RoomKeys();
        using var identity = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var invite = new InviteLink(closed.Secret, closed.Hash, [new(IPAddress.Loopback, host.Server.Port)]);

        await Assert.ThrowsAsync<TimeoutException>(() =>
            RoomClient.ConnectAsync(invite, identity, "a", null, "1", TimeSpan.FromSeconds(1), Cancel));
        Assert.False(host.Joining.Reader.TryRead(out _));
    }

    [Fact]
    public void Addresses_PublicThenVpnThenHome_WithoutVirtualMachines()
    {
        AdapterAddress[] found =
        [
            new("vEthernet (WSL)", IPAddress.Parse("172.20.16.1"), false),
            new("Ethernet 3 VirtualBox Host-Only", IPAddress.Parse("192.168.56.1"), false),
            new("Direct cable", IPAddress.Parse("192.168.5.1"), false),
            new("Wi-Fi", IPAddress.Parse("192.168.0.49"), true),
            new("Wi-Fi", IPAddress.Parse("fe80::1"), true),
            new("Wi-Fi", IPAddress.Parse("169.254.1.1"), true),
            new("Radmin VPN", IPAddress.Parse("26.60.1.1"), true),
        ];

        Assert.Equal(["26.60.1.1:7", "192.168.0.49:7", "192.168.5.1:7"],
            RoomAddresses.Pick(found, 7).Select(e => e.ToString()));

        var withPublic = found.Append(new("Wi-Fi", IPAddress.Parse("2001:db8::2"), true))
            .Append(new("Wi-Fi", IPAddress.Parse("2001:db8::3"), true))
            .Append(new("Hamachi", IPAddress.Parse("25.6.1.1"), false));
        Assert.Equal(["[2001:db8::2]:7", "26.60.1.1:7", "25.6.1.1:7"],
            RoomAddresses.Pick(withPublic, 7).Select(e => e.ToString()));

        // A virtual-sounding adapter with a way out is the real network, as inside an Azure machine.
        Assert.Equal(["10.1.0.4:7"], RoomAddresses.Pick(
            [new("Ethernet Microsoft Hyper-V Network Adapter", IPAddress.Parse("10.1.0.4"), true)], 7)
            .Select(e => e.ToString()));
    }

    [Fact]
    public async Task SecondStart_HandsItsArgumentsToTheFirst()
    {
        var folder = Directory.CreateTempSubdirectory("shirabe-instance-").FullName;
        try
        {
            using var first = SingleInstance.Claim(folder, [])!;
            var got = Channel.CreateUnbounded<string[]>();

            Assert.Null(SingleInstance.Claim(folder, ["song.mp3", "--no-plugins", "shirabe://room/x"]));
            first.Listen(args => got.Writer.TryWrite(args));
            Assert.Equal([Path.GetFullPath("song.mp3"), "--no-plugins", "shirabe://room/x"], await Next(got.Reader));

            Assert.Null(SingleInstance.Claim(folder, []));
            Assert.Empty(await Next(got.Reader));
        }
        finally
        {
            try
            {
                Directory.Delete(folder, true);
            }
            catch (IOException)
            {
            }
        }
    }
}