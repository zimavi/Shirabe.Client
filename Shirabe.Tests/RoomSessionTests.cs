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
        RoomPermission level = RoomPermission.Listen, bool streaming = false)
    {
        var room = new RoomHostSession(_host, friends ?? Friends("host"), new RoomProfile("Host", [1, 2, 3]),
            new RoomSettings(size, streaming, level, 0), Post);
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

    private static byte[] Song(int length)
    {
        var song = new byte[length];
        new Random(length).NextBytes(song);
        return song;
    }

    private static byte[] Read(ArrivingSong song)
    {
        using var stream = song.OpenRead();
        var all = new MemoryStream();
        stream.CopyTo(all);
        return all.ToArray();
    }

    private async Task<(RoomMemberSession Session, FakeMember Player, List<RoomMessage?> Ended)> Enter(
        RoomHostSession room, ECDsa identity)
    {
        var member = await Join(room, identity);
        await Until(() => room.Pending.Count == 1);
        Do(() => room.Accept(room.Pending[0]));
        await Until(() => member.Session.Me > 0);
        return member;
    }

    [Fact]
    public async Task MissingSongs_AreSentByTheHost_TheCurrentAndTheNext()
    {
        var room = Open(streaming: true);
        using var identity = Identity();
        var member = await Enter(room, identity);
        var first = Song(300_000);
        var second = Song(200_000);
        var third = Song(100_000);

        Do(() =>
        {
            _host.Enqueue(Rare, first);
            _host.Enqueue(Rare, second);
            _host.Enqueue(Rare, third);
        });

        await Until(() => member.Player.Streamed is { IsComplete: true } &&
                          member.Player.NextStreamed is { IsComplete: true });
        Assert.False(member.Session.IsMissing);
        Assert.Equal(first, Read(member.Player.Streamed!));
        Assert.Equal(second, Read(member.Player.NextStreamed!));
        lock (_gate) Assert.Equal(2, _host.Opened.Count); // not the third: only now and next
    }

    [Fact]
    public async Task StreamingOff_SendsNothing_UntilTheHostTurnsItOn()
    {
        var room = Open();
        using var identity = Identity();
        var member = await Enter(room, identity);
        var song = Song(100_000);

        Do(() => _host.Enqueue(Rare, song));
        await Until(() => member.Session.IsMissing);
        await Task.Delay(200, Cancel);
        lock (_gate) Assert.Empty(_host.Opened);

        Do(() => room.ChangeSettings(room.Settings with { Streaming = true }));

        await Until(() => !member.Session.IsMissing);
        Assert.Equal(song, Read(member.Player.Streamed!));
    }

    [Fact]
    public async Task AMember_CannotAskForTheRestOfTheQueue()
    {
        var room = Open(streaming: true);
        using var identity = Identity();
        var ids = new List<Guid>();
        Do(() =>
        {
            for (var i = 0; i < 3; i++) ids.Add(_host.Enqueue(Rare, Song(1000)));
        });

        await using var client = await RoomClient.ConnectAsync(room.Invite([new(IPAddress.Loopback, room.Port)]),
            identity, "Greedy", null, "1", TimeSpan.FromSeconds(5), Cancel);
        await Until(() => room.Pending.Count == 1);
        Do(() => room.Accept(room.Pending[0]));
        client.Send(new Have(ids[2], false));
        client.Send(new Have(ids[0], false));

        var offered = new List<Guid>();
        await foreach (var message in client.Messages.ReadAllAsync(Cancel))
        {
            if (message is Offer offer) offered.Add(offer.EntryId);
            if (message is Chunk) break;
        }

        Assert.Equal([ids[0]], offered);
    }

    private static HostSong FileOf(byte[] song) => new(song.Length, (offset, buffer) =>
    {
        var count = (int)Math.Min(buffer.Length, song.Length - offset);
        song.AsSpan((int)offset, count).CopyTo(buffer);
        return count;
    });

    [Fact]
    public async Task ASlowLine_GetsTheSmallerCopy()
    {
        var room = Open(streaming: true);
        using var identity = Identity();
        var member = await Enter(room, identity);
        _host.Smaller = Song(50_000);
        _host.Delay = 100; // 19 s for the whole file
        _host.At = TimeSpan.FromSeconds(195); // and the song is nearly over

        Do(() => _host.Enqueue(Rare, Song(6_000_000)));

        await Until(() =>
        {
            member.Session.Tick();
            return member.Session.IsCompressed && member.Player.Streamed is { IsComplete: true };
        });
        Assert.Equal(_host.Smaller, Read(member.Player.Streamed!));
    }

    [Theory]
    [InlineData(RoomQuality.Compressed, true)]
    [InlineData(RoomQuality.Original, false)]
    public async Task TheMembersChoice_DecidesWhatIsSentEachWay(RoomQuality quality, bool small)
    {
        var room = Open(level: RoomPermission.Queue, streaming: true);
        using var identity = Identity();
        var member = await Enter(room, identity);
        member.Session.Quality = quality;
        var down = Song(200_000);
        var up = Song(100_000);
        _host.Smaller = Song(1000);
        var upSmall = Song(2000);

        Do(() => _host.Enqueue(Rare, down));
        await Until(() => member.Player.Streamed is { IsComplete: true });
        Assert.Equal(small ? _host.Smaller : down, Read(member.Player.Streamed!));

        Task<CommandError?> sent = null!;
        Do(() => sent = member.Session.UploadAsync(Rare, false, FileOf(up),
            () => Task.FromResult<HostSong?>(new HostSong(upSmall.Length, FileOf(upSmall).Read, Compressed: true))));
        Assert.Null(await sent.WaitAsync(TimeSpan.FromSeconds(10), Cancel));
        lock (_gate) Assert.Equal(small ? upSmall : up, _host.Files[_host.Entries[^1].Id]);
    }

    [Fact]
    public async Task AMembersSong_IsSentToTheHost_AndAdded()
    {
        var room = Open(level: RoomPermission.Queue, streaming: true);
        using var identity = Identity();
        var member = await Enter(room, identity);
        var song = Song(300_000);
        var other = Song(1000);

        Task<CommandError?> first = null!, second = null!;
        Do(() =>
        {
            first = member.Session.UploadAsync(Rare, false, FileOf(song));
            second = member.Session.UploadAsync(Rare, false, FileOf(other)); // waits its turn
        });

        Assert.Null(await first.WaitAsync(TimeSpan.FromSeconds(10), Cancel));
        Assert.Null(await second.WaitAsync(TimeSpan.FromSeconds(10), Cancel));
        lock (_gate) Assert.Equal([song, other], _host.Entries.Select(e => _host.Files[e.Id]));
    }

    [Theory]
    [InlineData(RoomPermission.Listen, true, 0, CommandError.NotAllowed)]
    [InlineData(RoomPermission.Queue, false, 0, CommandError.SongMissing)]
    [InlineData(RoomPermission.Queue, true, RoomLimits.MaxHeldBytes - 100, CommandError.NoRoom)]
    public async Task AMembersSong_IsRefused(RoomPermission level, bool streaming, long held, CommandError why)
    {
        var room = Open(level: level, streaming: streaming);
        _host.HeldBytes = held;
        using var identity = Identity();
        var member = await Enter(room, identity);

        Task<CommandError?> sent = null!;
        Do(() => sent = member.Session.UploadAsync(Rare, false, FileOf(Song(1000))));

        Assert.Equal(why, await sent.WaitAsync(TimeSpan.FromSeconds(10), Cancel));
        lock (_gate) Assert.Empty(_host.Entries);
    }

    [Fact]
    public async Task AHalfSentSong_IsDroppedWithTheMember()
    {
        var room = Open(level: RoomPermission.Queue, streaming: true);
        using var identity = Identity();
        var client = await RoomClient.ConnectAsync(room.Invite([new(IPAddress.Loopback, room.Port)]), identity,
            "Gone", null, "1", TimeSpan.FromSeconds(5), Cancel);
        await Until(() => room.Pending.Count == 1);
        Do(() => room.Accept(room.Pending[0]));
        var id = Guid.NewGuid();
        client.Send(new Offer(-1, id, 1000));
        client.Send(new Chunk(-1, 0, new byte[10]));
        client.Send(new Command(1, CommandKind.Add, id, Rare));

        await client.DisposeAsync();

        await Until(() => room.Members.Count == 1);
        lock (_gate) Assert.Empty(_host.Entries);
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
        public readonly Dictionary<Guid, byte[]> Files = [];
        public readonly List<Guid> Opened = [];

        public Task<SongDetails?> DetailsAsync(Guid id) => Task.FromResult<SongDetails?>(null);

        public HostSong? Open(Guid id)
        {
            Opened.Add(id);
            if (!Files.TryGetValue(id, out var file)) return null;
            var canShrink = Smaller is not null;
            return new HostSong(file.Length, (offset, buffer) =>
            {
                Thread.Sleep(Delay);
                var count = (int)Math.Min(buffer.Length, file.Length - offset);
                file.AsSpan((int)offset, count).CopyTo(buffer);
                return count;
            }, CanShrink: canShrink);
        }

        public Guid Enqueue(RoomTrack track, byte[] file)
        {
            var id = Guid.NewGuid();
            Files[id] = file;
            Set(() =>
            {
                Entries.Add(new HostEntry(id, track));
                Index = Math.Max(Index, 0);
            });
            return id;
        }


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

        public long HeldBytes { get; set; }

        public byte[]? Smaller;
        public int Delay; // per part, for a line that is slow

        public Task<HostSong?> CompressAsync(Guid id) => Task.FromResult(Smaller is { } small
            ? new HostSong(small.Length, FileOf(small).Read, Compressed: true)
            : null);

        public Task<Guid?> AddAsync(RoomTrack track, bool playNext, ArrivingSong? sent = null)
        {
            if (sent is null && !Library.Any(mine => SongMatch.Same(mine, track))) return Task.FromResult<Guid?>(null);
            var id = Guid.NewGuid();
            if (sent is not null) Files[id] = RoomSessionTests.Read(sent);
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

        public Task<bool> HasAsync(RoomTrack track) => Task.FromResult(track.Title != Rare.Title);

        public ArrivingSong? Streamed;
        public ArrivingSong? NextStreamed;

        public Task<bool> LoadAsync(RoomTrack track, ArrivingSong? streamed = null)
        {
            if (track.Title == Rare.Title && streamed is null) return Task.FromResult(false);
            Streamed = streamed;
            Loads++;
            (Loaded, IsPlaying, Position) = (track.Title, false, TimeSpan.Zero);
            return Task.FromResult(true);
        }

        public void Unload() => (Loaded, IsPlaying) = (null, false);
        public Task PrepareNextAsync(RoomTrack? next, TimeSpan crossfade, ArrivingSong? streamed = null)
        {
            Next = next?.Title;
            NextStreamed = streamed;
            return Task.CompletedTask;
        }
        public void Play() => IsPlaying = true;
        public void Pause() => IsPlaying = false;
        public void Seek(TimeSpan position) => Position = position;
    }
}