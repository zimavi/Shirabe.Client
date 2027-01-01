using System.Net;

using Shirabe.Client.Services;
using Shirabe.Client.ViewModels;
using Shirabe.Core.Library;
using Shirabe.Rooms;

using Xunit;

namespace Shirabe.Tests;

/// <summary>The Room page of a host and of a friend, talking over this computer's own addresses.</summary>
public sealed class RoomViewModelTests : IAsyncDisposable
{
    private readonly Lock _gate = new();
    private readonly string _folder = Directory.CreateTempSubdirectory("shirabe-roompage-").FullName;
    private readonly List<ConfirmViewModel> _hostAsked = [];
    private readonly List<ConfirmViewModel> _friendAsked = [];
    private readonly AppSettings _hostSettings = new() { RoomNickname = "Host", RoomUseInternet = false };
    private readonly AppSettings _friendSettings = new() { RoomNickname = "Yuki", RoomUseInternet = false };
    private readonly RoomViewModel _host;
    private readonly RoomViewModel _friend;

    public RoomViewModelTests()
    {
        _host = Page(_hostSettings, "host", _hostAsked);
        _friend = Page(_friendSettings, "friend", _friendAsked);
    }

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private sealed class Secrets : ISecretStore
    {
        private string? _saved;
        public string? Read(string name) => _saved;
        public void Write(string name, string secret) => _saved = secret;
        public void Delete(string name) => _saved = null;
    }

    // A router that only says what it was asked.
    private readonly List<string> _router = [];

    private Task<RouterPort?> OpenPort(int port)
    {
        _router.Add("open");
        return Task.FromResult<RouterPort?>(new RouterPort(new IPEndPoint(IPAddress.Parse("203.0.113.9"), port), () =>
        {
            _router.Add("close");
            return Task.CompletedTask;
        }));
    }

    [Fact]
    public async Task ARouterPortIsInTheLink_AndClosedWithTheRoom()
    {
        _hostSettings.RoomOpenPort = true;

        await _host.OpenRoomCommand.ExecuteAsync(null);
        Assert.StartsWith("203.0.113.9:", Parse(_host.Invite!).Addresses[0].ToString());

        await _host.LeaveAsync();
        Assert.Equal(["open", "close"], _router);
    }

    [Fact]
    public async Task AHostedRoomIsOfferedToDiscord_UnlessSwitchedOff()
    {
        Assert.Null(_host.DiscordOffer);
        await _host.OpenRoomCommand.ExecuteAsync(null);

        var offer = _host.DiscordOffer!;
        Assert.Equal(Parse(_host.Invite!).Payload, offer.Secret);
        Assert.NotEqual(offer.Secret, offer.PartyId);
        Assert.Equal((1, _hostSettings.RoomSize), (offer.Count, offer.Max));

        _hostSettings.RoomDiscordInvite = false;
        Assert.Null(_host.DiscordOffer);
        _hostSettings.RoomDiscordInvite = true;
        Assert.Equal(offer, _host.DiscordOffer);

        await _host.LeaveAsync();
        Assert.Null(_host.DiscordOffer);
    }

    [Theory]
    [InlineData("203.0.113.9", true)]
    [InlineData("192.168.1.2", false)]
    [InlineData("10.0.0.1", false)]
    [InlineData("100.64.0.1", false)]
    [InlineData("0.0.0.0", false)]
    public void OnlyAPublicRouterAddressIsPassedOn(string address, bool usable) =>
        Assert.Equal(usable, RoomAddresses.IsPublic(IPAddress.Parse(address)));

    [Fact]
    public async Task ARouterThatCannotSayItsAddress_StillGetsThePortRemoved()
    {
        var removed = false;

        var port = await RouterPort.ForwardedAsync(() => throw new FormatException("empty address"), 5000, () =>
        {
            removed = true;
            return Task.CompletedTask;
        });
        await port.CloseAsync();

        Assert.Null(port.Outside);
        Assert.True(removed);
    }

    private RoomViewModel Page(AppSettings settings, string name, List<ConfirmViewModel> asked)
    {
        var page = new RoomViewModel(new PlayerViewModel(new FakeAudioPlayer()), settings,
            new SongIndex(() => Task.FromResult<IReadOnlyList<TrackSummary>>([])), Path.Combine(_folder, name),
            new Secrets(), null, Post, OpenPort);
        page.Asked += asked.Add;
        return page;
    }

    private void Post(Action action)
    {
        lock (_gate) action();
    }

    private async Task Until(Func<bool> done)
    {
        for (var i = 0; i < 500; i++)
        {
            lock (_gate)
                if (done())
                    return;
            await Task.Delay(20, Cancel);
        }

        Assert.Fail($"Never happened. Host: {_host.Problem}. Friend: {_friend.Problem}");
    }

    public async ValueTask DisposeAsync()
    {
        await _friend.LeaveAsync();
        await _host.LeaveAsync();
        try
        {
            Directory.Delete(_folder, true);
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public async Task AFriendIsAskedFor_LetIn_AndToldWhenTheRoomCloses()
    {
        await _host.OpenRoomCommand.ExecuteAsync(null);
        Assert.True(_host.IsHost);

        _friend.OpenInvite(_host.Invite!);
        Assert.True(_friend.IsOut); // nothing before the answer
        Post(() => Assert.Single(_friendAsked).AcceptCommand.Execute(null));
        await Until(() => _hostAsked.Count == 1);
        Assert.True(_friend.IsJoining);
        Assert.False(_host.HasFriends);

        Post(() => _hostAsked[0].AcceptCommand.Execute(null));
        await Until(() => _friend.IsMember && _friend.Members.Count == 2);
        Assert.True(_host.HasFriends);
        Assert.Equal(["Host", "Yuki"], _friend.Members.Select(m => m.Name));
        Assert.False(_friend.Members[1].CanManage);
        Assert.True(_host.Members[1].CanManage);
        Assert.False(_host.Members[0].CanManage);

        // Quitting with a friend in the room asks first.
        var quit = false;
        Post(() => _host.AskToQuit(() => quit = true));
        Post(() => _hostAsked[^1].CancelCommand.Execute(null));
        Assert.False(quit);

        Post(() => _host.Members[1].Permission = _host.Permissions[2]);
        await Until(() => _friend.Members[1].Permission.Level == RoomPermission.Control);

        await _host.LeaveAsync();
        await Until(() => _friend.IsOut && _friend.Problem is not null);
        Assert.Empty(_friend.Members);
    }

    [Fact]
    public async Task ADeclinedFriendIsOutAgain()
    {
        await _host.OpenRoomCommand.ExecuteAsync(null);
        var join = _friend.JoinAsync(Parse(_host.Invite!));
        await Until(() => _hostAsked.Count == 1);

        Post(() => _hostAsked[0].CancelCommand.Execute(null));

        await join;
        await Until(() => _friend.IsOut && _friend.Problem is not null);
        Assert.False(_host.HasFriends);
    }

    [Fact]
    public async Task ARoomNeedsANickname()
    {
        _hostSettings.RoomNickname = "";

        await _host.OpenRoomCommand.ExecuteAsync(null);

        Assert.True(_host.IsOut);
        Assert.NotNull(_host.Problem);
    }

    [Fact]
    public void AQuestionWaitsBehindAnOpenDialog()
    {
        var shell = new MainViewModel(null, null, null) { Room = _host };
        var link = new InviteLink(new byte[16], new byte[16], []).ToString();

        _host.OpenInvite(link);
        var first = shell.Dialog;
        _host.OpenInvite(link);

        Assert.NotNull(first);
        Assert.Same(first, shell.Dialog);
        first.CancelCommand.Execute(null);
        Assert.NotNull(shell.Dialog);
        Assert.NotSame(first, shell.Dialog);
    }

    [Theory]
    [InlineData(256, 256, true)]
    [InlineData(1, 1, true)]
    [InlineData(30000, 30000, false)]
    [InlineData(257, 10, false)]
    [InlineData(0, 0, false)]
    public void OnlySmallPngPicturesAreDecoded(int width, int height, bool safe)
    {
        byte[] header =
        [
            0x89, 0x50, 0x4E, 0x47, 13, 10, 26, 10, 0, 0, 0, 13, (byte)'I', (byte)'H', (byte)'D', (byte)'R',
            0, 0, (byte)(width >> 8), (byte)width, 0, 0, (byte)(height >> 8), (byte)height,
        ];

        Assert.Equal(safe, ProfilePicture.IsSafe(header));
        Assert.False(ProfilePicture.IsSafe(header.AsSpan(0, 20)));
    }

    private static InviteLink Parse(string link)
    {
        Assert.True(InviteLink.TryParse(link, out var invite));
        return invite;
    }
}