using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;

using Shirabe.Rooms;

using Xunit;

namespace Shirabe.Tests;

public sealed class RoomStunTests
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [Fact]
    public async Task TheRoomLearnsItsPublicAddress_FromTheSocketMembersReach()
    {
        using var server = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        var answering = Task.Run(async () =>
        {
            var request = await server.ReceiveAsync(Cancel);
            var answer = new byte[32];
            answer[0] = 1;
            answer[1] = 1; // binding success
            answer[3] = 12;
            request.Buffer.AsSpan(4, 16).CopyTo(answer.AsSpan(4)); // cookie and id
            answer[21] = 0x20; // XOR-MAPPED-ADDRESS
            answer[23] = 8;
            answer[25] = 1; // IPv4
            BinaryPrimitives.WriteUInt16BigEndian(answer.AsSpan(26), 40000 ^ 0x2112);
            BinaryPrimitives.WriteUInt32BigEndian(answer.AsSpan(28), 0xCB007107 ^ 0x2112A442); // 203.0.113.7
            await server.SendAsync(answer, request.RemoteEndPoint, Cancel);
            return request.RemoteEndPoint.Port;
        }, Cancel);
        using var keys = new RoomKeys();
        await using var room = new RoomServer(keys);
        room.Start();

        var seen = await room.FindPublicAddressAsync([$"127.0.0.1:{((IPEndPoint)server.Client.LocalEndPoint!).Port}"]);

        Assert.Equal(IPEndPoint.Parse("203.0.113.7:40000"), seen);
        Assert.Equal(room.Port, await answering);
    }

    [Fact]
    public async Task NoAnswerIsNoAddress()
    {
        using var keys = new RoomKeys();
        await using var room = new RoomServer(keys);
        room.Start();

        Assert.Null(await room.FindPublicAddressAsync(["127.0.0.1:1"]));
    }

    [Fact]
    public void OwnServersReplaceTheBuiltInOnes_OnlyWhenTheyReadAsServers()
    {
        Assert.Equal(Stun.BuiltIn, Stun.Servers(""));
        Assert.Equal(Stun.BuiltIn, Stun.Servers("nonsense\nhost:0"));
        Assert.Equal(["a.example:3478", "b.example:5"], Stun.Servers(" a.example:3478\r\nb.example:5\nbad "));
    }

    [Fact]
    public void ThePublicAddressGoesFirstInTheLink()
    {
        var seen = IPEndPoint.Parse("203.0.113.7:40000");
        IReadOnlyList<IPEndPoint> picked =
        [
            IPEndPoint.Parse("[2001:db8::1]:5"), IPEndPoint.Parse("26.0.0.1:5"), IPEndPoint.Parse("192.168.0.2:5"),
        ];

        Assert.Equal([seen, picked[0], picked[1]], RoomAddresses.WithPublic(seen, picked));
        Assert.Same(picked, RoomAddresses.WithPublic(null, picked));
    }
}