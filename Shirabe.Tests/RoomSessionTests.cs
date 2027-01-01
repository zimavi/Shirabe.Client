using System.Net;
using System.Security.Cryptography;

using Shirabe.Rooms;

using Xunit;

namespace Shirabe.Tests;

public sealed class RoomSessionTests : IAsyncDisposable
{
    private static readonly RoomTrack One = new("One", "A", "B", 200_000);
    private static readonly RoomTrack Two = new("Two", "A", "B", 200_000);
    private static readonly RoomTrack Rare = new("Rare", "A", "B", 200_000);

    private readonly Lock _gate = new();
    private readonly string _folder = Directory.CreateTempSubdirectory("shirabe-rooms-").FullName;
    private readonly List<IAsyncDisposable> _open = [];
    private readonly FakeHost _host = new();

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    // One thing at a time, as the app's dispatcher does it.
    private void Post(Action action)
    {
        lock (_gate) action();
    }

    private void Do(Action action) => Post(action);

    private async Task Until(Func<bool> done)
    {
        for (var i = 0; i < 500; i++)
        {
            lock (_gate)
                if (done())
                    return;
            await Task.Delay(20, Cancel);
        }

        Assert.Fail("Never happened.");
    }

    private FriendList Friends(string name) => new(Path.Combine(_folder, name));

    private RoomHostSession Open(FriendList? friends = null, int size = 5,
        RoomPermission level = RoomPermission.Listen)
    {
        var room = new RoomHostSession(_host, friends ?? Friends("host"), new RoomProfile("Host", [1, 2, 3]),
            new RoomSettings(size, false, level, 0), Post);
        room.Start();
        _open.Add(room);
        return room;
    }

    private async Task<(RoomMemberSession Session, FakeMember Player, List<RoomMessage?> Ended)> Join(
        RoomHostSession room, ECDsa identity, string name = "Yuki", FriendList? friends = null)
    {
        var profile = new RoomProfile(name, [4, 5, 6]);
        var client = await RoomClient.ConnectAsync(room.Invite([new(IPAddress.Loopback, room.Port)]), identity, name,
            profile.PictureHash, "1", TimeSpan.FromSeconds(5), Cancel);
        var player = new FakeMember();
        var session = new RoomMemberSession(client, player, friends ?? Friends(name), profile, Post);
        var ended = new List<RoomMessage?>();
        session.Ended += ended.Add;
        _ = session.RunAsync();
        _open.Add(session);
        return (session, player, ended);
    }

    private static ECDsa Identity() => ECDsa.Create(ECCurve.NamedCurves.nistP256);

    public async ValueTask DisposeAsync()
    {
        foreach (var open in Enumerable.Reverse(_open)) await open.DisposeAsync();
        try
        {
            Directory.Delete(_folder, true);
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public async Task NewFriend_IsAskedAbout_ThenRemembered_AndPicturesCross()
    {
        var friends = Friends("host");
        var room = Open(friends);
        var memberFriends = Friends("member");
        using var identity = Identity();
        var first = await Join(room, identity, friends: memberFriends);
        await Until(() => room.Pending.Count == 1);
        Assert.Equal(0, first.Session.Me);

        Do(() => room.Accept(room.Pending[0]));

        await Until(() => first.Session.Me == 1 && first.Session.Members.Count == 2);
        await Until(() => friends.Picture(FriendList.HashOf([4, 5, 6])) is not null &&
                          memberFriends.Picture(FriendList.HashOf([1, 2, 3])) is not null);
        await first.Session.DisposeAsync();
        await Until(() => room.Members.Count == 1);

        var again = await Join(room, identity);
        await Until(() => again.Session.Me > 0);
        Assert.Empty(room.Pending);
    }

    [Fact]
    public async Task DeclinedBlockedAndFull_AreRefused_AndKickIsTold()
    {
        var room = Open(size: 2);
        using var a = Identity();
        using var b = Identity();

        var declined = await Join(room, a);
        await Until(() => room.Pending.Count == 1);
        Do(() => room.Decline(room.Pending[0]));
        await Until(() => declined.Ended.Count == 1);
        Assert.Equal(new Refused(RefusalReason.Declined), declined.Ended[0]);

        var member = await Join(room, a);
        await Until(() => room.Pending.Count == 1);
        Do(() => room.Accept(room.Pending[0]));
        await Until(() => member.Session.Me > 0);

        var late = await Join(room, b, "Late");
        await Until(() => late.Ended.Count == 1);
        Assert.Equal(new Refused(RefusalReason.Full), late.Ended[0]);

        Do(() => room.Block(member.Session.Me));
        await Until(() => member.Ended.Count == 1);
        Assert.IsType<Kick>(member.Ended[0]);

        var back = await Join(room, a);
        await Until(() => back.Ended.Count == 1);
        Assert.Equal(new Refused(RefusalReason.Blocked), back.Ended[0]);
    }

    [Fact]
    public async Task Permissions_DecideWhatAMemberMayDo()
    {
        var mine = Guid.NewGuid();
        _host.Entries.Add(new(mine, One));
        _host.Index = 0;
        var room = Open();
        using var identity = Identity();
        var member = await Join(room, identity);
        await Until(() => room.Pending.Count == 1);
        Do(() => room.Accept(room.Pending[0]));
        await Until(() => member.Session.Me > 0 && member.Session.Queue.Entries.Count == 1);

        async Task<CommandError?> Ask(CommandKind kind, Guid? entry = null, RoomTrack? track = null)
        {
            Task<CommandError?> answer = null!;
            Do(() => answer = member.Session.SendAsync(kind, entry, track));
            return await answer.WaitAsync(TimeSpan.FromSeconds(10), Cancel);
        }

        Assert.Equal(CommandError.NotAllowed, await Ask(CommandKind.Add, track: Two));
        Assert.Equal(CommandError.NotAllowed, await Ask(CommandKind.Pause));

        Do(() => room.SetPermission(member.Session.Me, RoomPermission.Queue));
        await Until(() => member.Session.Permission == RoomPermission.Queue);
        Assert.Equal(CommandError.SongMissing, await Ask(CommandKind.Add, track: Rare));
        Assert.Null(await Ask(CommandKind.Add, track: Two));
        await Until(() => member.Session.Queue.Entries.Count == 2 &&
                          member.Session.Queue.Entries[1].AddedBy == member.Session.Me);
        Assert.Equal(CommandError.NotAllowed, await Ask(CommandKind.Remove, mine));
        Assert.Equal(CommandError.NotAllowed, await Ask(CommandKind.Pause));
        Assert.Null(await Ask(CommandKind.Remove, member.Session.Queue.Entries[1].Id));

        Do(() => room.SetPermission(member.Session.Me, RoomPermission.Control));
        await Until(() => member.Session.Permission == RoomPermission.Control);
        Assert.Null(await Ask(CommandKind.Pause));
        Assert.Null(await Ask(CommandKind.Remove, mine));
        Assert.Empty(_host.Entries);
    }

    [Fact]
    public async Task APermissionSetForAFriend_IsKeptForTheirNextRoom()
    {
        var first = Open(Friends("host"));
        using var identity = Identity();
        var member = await Join(first, identity);
        await Until(() => first.Pending.Count == 1);
        Do(() => first.Accept(first.Pending[0]));
        await Until(() => member.Session.Me > 0);
        Do(() => first.SetPermission(member.Session.Me, RoomPermission.Control));
        await first.DisposeAsync();

        var second = Open(Friends("host"));
        var again = await Join(second, identity);

        await Until(() => again.Session.Permission == RoomPermission.Control);
        Assert.Empty(second.Pending);
    }

    [Fact]
    public async Task MemberPlaysWhatTheHostPlays_AndIsSilentForAMissingSong()
    {
        _host.Entries.AddRange([new(Guid.NewGuid(), One), new(Guid.NewGuid(), Rare)]);
        _host.Index = 0;
        _host.Playing = true;
        _host.At = TimeSpan.FromSeconds(30);
        var room = Open();
        using var identity = Identity();
        var member = await Join(room, identity);
        await Until(() => room.Pending.Count == 1);
        Do(() => room.Accept(room.Pending[0]));

        await Until(() => member.Player is { Loaded: "One", IsPlaying: true });
        Assert.InRange(member.Player.Position.TotalSeconds, 30, 36);

        Do(() => _host.Seek(TimeSpan.FromSeconds(100)));
        await Until(() => member.Player.Position.TotalSeconds >= 100);

        Do(() => _host.Pause());
        await Until(() => !member.Player.IsPlaying);

        Do(() => _host.Seek(TimeSpan.FromSeconds(10)));
        await Until(() => member.Player.Position.TotalSeconds == 10);

        Do(() => _host.Next());
        await Until(() => member.Session.IsMissing && member.Player.Loaded is null);
    }

    [Fact]
    public async Task MemberWhoFadedOnFirst_IsNotPulledBack()
    {
        _host.Entries.AddRange([new(Guid.NewGuid(), One), new(Guid.NewGuid(), Two)]);
        _host.Index = 0;
        _host.Playing = true;
        var room = Open();
        using var identity = Identity();
        var member = await Join(room, identity);
        await Until(() => room.Pending.Count == 1);
        Do(() => room.Accept(room.Pending[0]));
        await Until(() => member.Player is { Loaded: "One", IsPlaying: true } && member.Player.Next == "Two");

        Do(member.Player.Advance);
        Do(() => _host.Seek(TimeSpan.FromSeconds(190))); // the host is still on the first song
        Do(() => _host.Next());

        await Until(() => member.Session.Queue.Current == _host.Entries[1].Id);
        await Task.Delay(200, Cancel);
        Assert.Equal("Two", member.Player.Loaded);
        Assert.Equal(1, member.Player.Loads);
    }

    [Fact]
    public async Task ClosingTheRoom_EndsTheMembersSession()
    {
        var room = Open();
        using var identity = Identity();
        var member = await Join(room, identity);
        await Until(() => room.Pending.Count == 1);
        Do(() => room.Accept(room.Pending[0]));
        await Until(() => member.Session.Me > 0);

        await room.DisposeAsync();

        await Until(() => member.Ended.Count == 1);
        Assert.IsType<Closed>(member.Ended[0]);
    }

    [Fact]
    public async Task LongQueue_IsSentAroundTheCurrentSong()
    {
        _host.Entries.AddRange(Enumerable.Range(0, 2000).Select(i => new HostEntry(Guid.NewGuid(), One)));
        _host.Index = 1000;
        var room = Open();
        using var identity = Identity();
        var member = await Join(room, identity);
        await Until(() => room.Pending.Count == 1);
        Do(() => room.Accept(room.Pending[0]));

        await Until(() => member.Session.Queue.Entries.Count == RoomLimits.MaxQueue);

        Assert.Equal(_host.Entries[980].Id, member.Session.Queue.Entries[0].Id);
        Assert.Equal(_host.Entries[1000].Id, member.Session.Queue.Current);
    }

    [Fact]
    public void Songs_MatchByTagsAndLength()
    {
        Assert.True(SongMatch.Same(One, new(" one ", "a", "b", 201_900)));
        Assert.False(SongMatch.Same(One, One with { DurationMs = 202_100 }));
        Assert.False(SongMatch.Same(One, One with { Album = null }));
    }

    [Fact]
    public void Friends_SurviveARestart_AndRefuseAForeignPicture()
    {
        var friends = Friends("keep");
        friends.Remember("key", "Yuki", null);
        friends.Block("key");

        Assert.Equal(new Friend("Yuki", null, true), Friends("keep").Find("key"));
        Assert.False(friends.SavePicture(FriendList.HashOf([1]), [2]));
        Assert.False(friends.SavePicture("../outside", [2]));
    }

    private sealed class FakeHost : IHostPlayer
    {
        private static readonly RoomTrack[] Library = [One, Two];

        public readonly List<HostEntry> Entries = [];
        public int Index = -1;
        public bool Playing;
        public TimeSpan At;

        public IReadOnlyList<HostEntry> Queue => Entries.ToList();
        public int CurrentIndex => Index;
        public bool IsPlaying => Playing;
        public TimeSpan Position => At;
        public double Speed => 1;
        public event Action? Changed;

        public void Play() => Set(() => Playing = true);
        public void Pause() => Set(() => Playing = false);
        public void Seek(TimeSpan position) => Set(() => At = position);
        public void Next() => Set(() => Index++);
        public void Previous() => Set(() => Index--);

        public Task<Guid?> AddAsync(RoomTrack track, bool playNext)
        {
            if (!Library.Any(mine => SongMatch.Same(mine, track))) return Task.FromResult<Guid?>(null);
            var id = Guid.NewGuid();
            Set(() => Entries.Add(new HostEntry(id, track)));
            return Task.FromResult<Guid?>(id);
        }

        public bool Remove(Guid id)
        {
            var removed = Entries.RemoveAll(e => e.Id == id) > 0;
            Changed?.Invoke();
            return removed;
        }

        public bool Move(Guid id, int index) => false;
        public bool Jump(Guid id) => false;

        private void Set(Action change)
        {
            change();
            Changed?.Invoke();
        }
    }

    private sealed class FakeMember : IMemberPlayer
    {
        public string? Loaded;
        public TimeSpan Position { get; private set; }
        public bool IsPlaying { get; private set; }
        public double Speed { get; set; }

        public int Loads;
        public string? Next;
        public event Action? Advanced;

        public void Advance()
        {
            Loaded = Next;
            Advanced?.Invoke();
        }

        public Task<bool> LoadAsync(RoomTrack track)
        {
            if (track.Title == Rare.Title) return Task.FromResult(false);
            Loads++;
            (Loaded, IsPlaying, Position) = (track.Title, false, TimeSpan.Zero);
            return Task.FromResult(true);
        }

        public void Unload() => (Loaded, IsPlaying) = (null, false);
        public Task PrepareNextAsync(RoomTrack? next, TimeSpan crossfade)
        {
            Next = next?.Title;
            return Task.CompletedTask;
        }
        public void Play() => IsPlaying = true;
        public void Pause() => IsPlaying = false;
        public void Seek(TimeSpan position) => Position = position;
    }
}