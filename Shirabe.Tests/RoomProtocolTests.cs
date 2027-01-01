using System.Net;
using System.Security.Cryptography;
using System.Text;

using Shirabe.Rooms;

using Xunit;

namespace Shirabe.Tests;

public class RoomProtocolTests
{
    private static readonly string Picture = new('a', 64);

    private static InviteLink Invite(RoomKeys room, params IPEndPoint[] addresses) =>
        new(room.Secret, room.Hash, addresses);

    private static (SecureChannel Member, SecureChannel Host, JoinRequest Request) Connect(RoomKeys room,
        InviteLink invite, ECDsa identity)
    {
        using var member = new Handshake.Member(invite);
        var host = Handshake.Host.Accept(room, member.Hello());
        var (channel, join) = member.Answer(host.Reply, identity, "Yuki", Picture, "1.0");
        return (channel, host.Channel, host.ReadJoin(join));
    }

    [Fact]
    public void Handshake_ProvesTheIdentity_AndMessagesCrossBothWays()
    {
        using var room = new RoomKeys();
        using var identity = ECDsa.Create(ECCurve.NamedCurves.nistP256);

        var (member, host, request) = Connect(room, Invite(room), identity);

        Assert.Equal("Yuki", request.Nickname);
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(identity.ExportSubjectPublicKeyInfo())), request.KeyId);
        for (var i = 0; i < 3; i++)
        {
            Assert.Equal(new Ping(i, 7), host.Open(member.Seal(new Ping(i, 7))));
            Assert.Equal(new Pong(i, 7, 9), member.Open(host.Seal(new Pong(i, 7, 9))));
        }
    }

    [Fact]
    public void Handshake_WithTheLinkOfAClosedRoom_IsRefused()
    {
        using var old = new RoomKeys();
        using var now = new RoomKeys();
        using var identity = ECDsa.Create(ECCurve.NamedCurves.nistP256);

        Assert.Throws<RoomProtocolException>(() => Connect(now, Invite(old), identity));
    }

    [Fact]
    public void Handshake_WithoutTheRoomSecret_CannotJoin()
    {
        using var room = new RoomKeys();
        using var identity = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var guessed = new InviteLink(new byte[InviteLink.SecretLength], room.Hash, []);

        Assert.Throws<RoomProtocolException>(() => Connect(room, guessed, identity));
    }

    [Fact]
    public void Handshake_RefusesAChangedReply_AndJunk()
    {
        using var room = new RoomKeys();
        using var identity = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var member = new Handshake.Member(Invite(room));
        var host = Handshake.Host.Accept(room, member.Hello());
        var changed = host.Reply.ToArray();
        changed[40] ^= 1; // inside the host's one-time key, which the room signed

        Assert.Throws<RoomProtocolException>(() => member.Answer(changed, identity, "a", null, "1"));
        Assert.Throws<RoomProtocolException>(() => member.Answer([1, 2, 3], identity, "a", null, "1"));
        Assert.Throws<RoomProtocolException>(() => Handshake.Host.Accept(room, new byte[92]));
        byte[] junkKey = [Handshake.Version, .. new byte[91]];
        Assert.Throws<RoomProtocolException>(() => Handshake.Host.Accept(room, junkKey));
    }

    [Fact]
    public void Channel_RefusesARepeatedOrChangedFrame()
    {
        using var room = new RoomKeys();
        using var identity = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var (member, host, _) = Connect(room, Invite(room), identity);
        var frame = member.Seal(new Leave());
        host.Open(frame);

        Assert.Throws<RoomProtocolException>(() => host.Open(frame));
        var next = member.Seal(new Leave());
        next[0] ^= 1;
        Assert.Throws<RoomProtocolException>(() => host.Open(next));
        Assert.Throws<RoomProtocolException>(() => host.Open([1]));
    }

    [Fact]
    public void Link_RoundTrips_AndFitsADiscordSecret()
    {
        using var room = new RoomKeys();
        IPEndPoint[] addresses =
        [
            new(IPAddress.Parse("2001:db8::1"), 65535), new(IPAddress.Parse("2001:db8::2"), 2),
            new(IPAddress.Parse("2001:db8::3"), 3),
        ];
        var link = Invite(room, addresses);

        Assert.True(link.Payload.Length <= 128);
        foreach (var text in new[] { link.ToString(), link.ToString() + "/", link.Payload })
        {
            Assert.True(InviteLink.TryParse(text, out var read));
            Assert.Equal(link.Secret, read.Secret);
            Assert.Equal(link.RoomHash, read.RoomHash);
            Assert.Equal(addresses, read.Addresses);
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("shirabe://room/")]
    [InlineData("shirabe://room/not base64!")]
    [InlineData("shirabe://room/AQID")]
    [InlineData("https://example.com")]
    public void Link_RefusesOtherText(string? text) => Assert.False(InviteLink.TryParse(text, out _));

    [Fact]
    public void Message_RoundTripsThroughItsType()
    {
        var queue = new Queue(3, null, [new QueueEntry(Guid.NewGuid(), new RoomTrack("調べ", null, "B", 1000), 1)]);

        var read = Assert.IsType<Queue>(RoomMessage.Parse(queue.ToBytes()));

        Assert.Equal(queue.Entries, read.Entries);
    }

    [Theory]
    [InlineData("""{"t":"nothing"}""")]
    [InlineData("""{"Id":1}""")]
    [InlineData("""{"t":"ping","Id":1}""")]
    [InlineData("""{"t":"members","Everyone":null}""")]
    [InlineData("""{"t":"members","Everyone":[null]}""")]
    [InlineData("""{"t":"queue","Revision":1,"Current":null,"Entries":[null]}""")]
    [InlineData("""{"t":"command","Id":1,"Kind":5}""")]
    [InlineData("""{"t":"command","Id":1,"Kind":99}""")]
    [InlineData("""{"t":"state","Sequence":1,"EntryId":null,"Playing":true,"PositionMs":-1,"HostTimeMs":0,"Speed":1}""")]
    [InlineData("""{"t":"pictureRequest","PictureHash":"../../secret"}""")]
    [InlineData("null")]
    [InlineData("junk")]
    public void Message_OutsideTheRules_IsRefused(string json) =>
        Assert.Throws<RoomProtocolException>(() => RoomMessage.Parse(Encoding.UTF8.GetBytes(json)));

    [Fact]
    public void Details_CrossWithinTheirLimits_AndOlderMessagesStillParse()
    {
        var tag = new RoomTag(new string('é', RoomLimits.MaxText), new string('é', RoomLimits.MaxTagValue));
        var full = new SongDetails([.. Enumerable.Repeat(tag, RoomLimits.MaxTags)],
            [new string('é', RoomLimits.MaxDocumentChars)]);
        var read = Assert.IsType<Details>(RoomMessage.Parse(new Details(Guid.NewGuid(), full).ToBytes()));
        Assert.Equal(full.Tags, read.Song.Tags);

        var over = full with { Documents = [.. full.Documents, "x"] };
        Assert.Throws<RoomProtocolException>(() => RoomMessage.Parse(new Details(Guid.NewGuid(), over).ToBytes()));

        // As 0.9.0-beta.1 writes it.
        var old = $$"""{"t":"have","EntryId":"{{Guid.NewGuid()}}","HasIt":false,"Compressed":false}""";
        Assert.False(Assert.IsType<Have>(RoomMessage.Parse(Encoding.UTF8.GetBytes(old))).WantsDetails);
    }

    [Fact]
    public void Message_LongerThanItsLimits_IsRefused()
    {
        var longName = new MemberInfo(1, new string('x', RoomLimits.MaxNickname + 1), null, RoomPermission.Listen);

        Assert.Throws<RoomProtocolException>(() => RoomMessage.Parse(new Members([longName]).ToBytes()));
        Assert.Throws<RoomProtocolException>(() =>
            RoomMessage.Parse(new Picture(Picture, new byte[RoomLimits.MaxPictureBytes + 1]).ToBytes()));
    }
}