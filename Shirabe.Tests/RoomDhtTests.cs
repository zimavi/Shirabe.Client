using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

using Shirabe.Rooms;

using Xunit;

namespace Shirabe.Tests;

public sealed class RoomDhtTests
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ALinkWithNoAddressStillFindsTheRoom_ThroughTheDht()
    {
        using var node = new FakeNode(Cancel);
        using var keys = new RoomKeys();
        await using var room = new RoomServer(keys);
        var joined = new TaskCompletionSource<string>();
        room.Joining += peer => joined.TrySetResult(peer.Request!.Nickname);
        room.Start();
        _ = room.AdvertiseAsync(keys.Secret, [new IPEndPoint(IPAddress.Loopback, room.Port)], [node.Name]);

        using var identity = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        await using var member = await RoomClient.ConnectAsync(new InviteLink(keys.Secret, keys.Hash, []), identity,
            "Yuki", null, "1", TimeSpan.FromSeconds(20), Cancel, new InternetLookup([], [node.Name]));

        Assert.Equal("Yuki", await joined.Task.WaitAsync(TimeSpan.FromSeconds(5), Cancel));
        Assert.Contains(node.Stored.Values, item => item.ContainsKey("sig"));
        // What is stored is encrypted.
        Assert.DoesNotContain(node.Stored.Values,
            item => Encoding.Latin1.GetString((byte[])item["v"]).Contains("127.0.0.1"));
    }

    [Theory]
    [InlineData("d1:ai1ee", true)]
    [InlineData("d1:ad1:bl3:abceee", true)]
    [InlineData("de", true)]
    [InlineData("i1e", false)]
    [InlineData("d1:a99:xe", false)]
    [InlineData("d1:ai99999999999999999999ee", false)]
    [InlineData("di1ei1ee", false)]
    [InlineData("d1:a", false)]
    [InlineData("deejunke", false)]
    [InlineData("d1:alllllllllllllllllllleeeeeeeeeeeeeeeeeeeee", false)]
    public void OnlyWellFormedDhtPacketsAreRead(string packet, bool readable) =>
        Assert.Equal(readable, Bencode.TryDecode(Encoding.ASCII.GetBytes(packet)) is not null);

    /// <summary>A whole DHT of one node: it stores what is put and gives it back.</summary>
    private sealed class FakeNode : IDisposable
    {
        private readonly UdpClient _socket = new(new IPEndPoint(IPAddress.Loopback, 0));
        private readonly byte[] _id = RandomNumberGenerator.GetBytes(20);

        public FakeNode(CancellationToken stop) => _ = Task.Run(() => RunAsync(stop), stop);

        public string Name => $"127.0.0.1:{((IPEndPoint)_socket.Client.LocalEndPoint!).Port}";

        public ConcurrentDictionary<string, Dictionary<string, object>> Stored { get; } = new();

        private async Task RunAsync(CancellationToken stop)
        {
            try
            {
                while (true)
                {
                    var got = await _socket.ReceiveAsync(stop);
                    if (Bencode.TryDecode(got.Buffer) is not { } query) continue;

                    var name = Encoding.ASCII.GetString((byte[])query["q"]);
                    var arguments = (Dictionary<string, object>)query["a"];
                    var reply = new Dictionary<string, object> { ["id"] = _id };
                    if (name == "get")
                    {
                        reply["token"] = "token"u8.ToArray();
                        if (Stored.TryGetValue(Convert.ToHexString((byte[])arguments["target"]), out var item))
                            foreach (var key in new[] { "v", "sig", "seq", "k" })
                                reply[key] = item[key];
                    }
                    else
                    {
                        byte[] keyed = [.. (byte[])arguments["k"], .. (byte[])arguments["salt"]];
                        Stored[Convert.ToHexString(SHA1.HashData(keyed))] = arguments;
                    }

                    var answer = Bencode.Encode(new Dictionary<string, object>
                    {
                        ["r"] = reply,
                        ["t"] = query["t"],
                        ["y"] = "r",
                    });
                    await _socket.SendAsync(answer, got.RemoteEndPoint, stop);
                }
            }
            catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException or SocketException)
            {
            }
        }

        public void Dispose() => _socket.Dispose();
    }
}