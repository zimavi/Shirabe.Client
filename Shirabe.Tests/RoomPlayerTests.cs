using System.Net;
using System.Security.Cryptography;

using Shirabe.Client.Immersive;
using Shirabe.Client.Services;
using Shirabe.Client.ViewModels;
using Shirabe.Core.Library;
using Shirabe.Core.Playback;
using Shirabe.Rooms;

using Xunit;

namespace Shirabe.Tests;

/// <summary>A host and a member, each with the app's real player view model and a stand-in engine.</summary>
public sealed class RoomPlayerTests : IAsyncDisposable
{
    private readonly Lock _gate = new();
    private readonly string _folder = Directory.CreateTempSubdirectory("shirabe-roomplayer-").FullName;
    private readonly FakeAudioPlayer _hostEngine = new();
    private readonly FakeAudioPlayer _memberEngine = new();
    private readonly PlayerViewModel _host;
    private readonly PlayerViewModel _member;
    private readonly List<string> _told = [];
    private RoomHostSession? _room;
    private RoomHostPlayer? _hostPlayer;
    private RoomMemberSession? _session;

    // The host has One, Two and Three; the member One, Two and a song of their own, under another folder.
    private readonly TrackSummary[] _hostSongs = [Song("h", "One"), Song("h", "Two"), Song("h", "Three")];
    private readonly TrackSummary[] _memberSongs = [Song("m", "One"), Song("m", "Two"), Song("m", "Mine")];

    public RoomPlayerTests()
    {
        _host = new PlayerViewModel(_hostEngine);
        _member = new PlayerViewModel(_memberEngine);
    }

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private static TrackSummary Song(string folder, string title) => new(Guid.NewGuid(), title, "A", "B",
        TimeSpan.FromSeconds(120), $"file:///C:/{folder}/{title}.flac");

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

        Assert.Fail("Never happened. Told: " + string.Join(" | ", _told));
    }


    private static SongIndex Index(TrackSummary[] songs) =>
        new(() => Task.FromResult<IReadOnlyList<TrackSummary>>(songs));

    private const string Document = """
        { "shirabe": "1.0", "type": "recording", "id": "0192f3a4-5b6c-7d8e-9f01-23456789abcd", "layer": "canonical",
          "source": { "kind": "artist", "created": "2026-03-02T09:00:00Z" }, "revision": 1,
          "fields": { "title": "From the document" } }
        """;

    private static Task<SongDetails?> Details(TrackSummary track) =>
        Task.FromResult<SongDetails?>(new([new RoomTag("Genre", track.Title)], [Document]));

    private async Task OpenAndJoin(RoomPermission level, bool streaming = false)
    {
        _hostPlayer = new RoomHostPlayer(_host, Index(_hostSongs), details: Details);
        _room = new RoomHostSession(_hostPlayer,
            new FriendList(Path.Combine(_folder, "host")), new RoomProfile("Host", null),
            new RoomSettings(5, streaming, level, 0), Post);
        _room.Start();

        var identity = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var client = await RoomClient.ConnectAsync(_room.Invite([new(IPAddress.Loopback, _room.Port)]), identity,
            "Yuki", null, "1", TimeSpan.FromSeconds(5), Cancel);
        var player = new RoomMemberPlayer(_member, Index(_memberSongs), _told.Add, details: Details);
        _session = new RoomMemberSession(client, player, new FriendList(Path.Combine(_folder, "member")),
            new RoomProfile("Yuki", null), Post);
        Post(() => player.Join(_session));
        _session.Ended += why => _ = player.LeaveAsync();
        _ = _session.RunAsync();
        await Until(() => _room.Pending.Count == 1);
        Post(() => _room.Accept(_room.Pending[0]));
        await Until(() => _session.Me > 0);
    }

    public async ValueTask DisposeAsync()
    {
        if (_session is not null) await _session.DisposeAsync();
        if (_room is not null) await _room.DisposeAsync();
        try
        {
            Directory.Delete(_folder, true);
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public async Task MemberFollowsTheHost_AndGetsTheirOwnQueueBackAfterwards()
    {
        await _member.PlayTracksAsync(_memberSongs, 2);
        await _host.PlayTracksAsync(_hostSongs, 0);
        await OpenAndJoin(RoomPermission.Listen);

        await Until(() => _member is { IsPlaying: true, Title: "One" } && _member.QueueItems.Count == 3);
        Assert.Equal(_memberSongs[0], _member.CurrentTrack); // their own file
        Assert.Equal("", _member.QueueItems[2].Track.MediaUri); // Three: they lack it
        Assert.False(_member.CanControlPlayback);
        Assert.False(_member.NextCommand.CanExecute(null));
        Assert.False(_member.ToggleShuffleCommand.CanExecute(null));

        // Pausing is for them only; playing joins in again.
        Post(() => _member.TogglePlayPauseCommand.Execute(null));
        Assert.False(_member.IsPlaying);
        Assert.True(_host.IsPlaying);
        Post(() => _member.TogglePlayPauseCommand.Execute(null));
        await Until(() => _member.IsPlaying);

        Post(() => _host.PlayQueueItemCommand.Execute(_host.QueueItems[2]));
        await Until(() => _member is { HasMedia: false, Title: "Three" });

        Post(() => _member.Forget([Guid.NewGuid()])); // the library changes meanwhile
        Assert.Equal("Three", _member.QueueItems[2].Track.Title);

        await _room!.DisposeAsync();
        await Until(() => !_member.IsRoomMember && _member.CurrentTrack == _memberSongs[2]);
        Assert.False(_member.IsPlaying);
        Assert.Equal(_memberSongs, _member.QueueItems.Select(i => i.Track));
    }

    [Fact]
    public async Task MemberWithControl_PlaysFromTheirLibraryOnTheHost()
    {
        await _host.PlayTracksAsync([_hostSongs[0]], 0);
        await OpenAndJoin(RoomPermission.Control);
        await Until(() => _member.Title == "One" && _member.CanControlPlayback);

        Task play = null!;
        Post(() => play = _member.PlayTracksAsync(_memberSongs, 1)); // presses "Two"
        await play.WaitAsync(TimeSpan.FromSeconds(10), Cancel);
        await Until(() => _host.Title == "Two" && _member.Title == "Two");
        Assert.Equal(2, _host.QueueItems.Count);

        Post(() => play = _member.EnqueueAsync(_memberSongs[2])); // the host lacks it
        await play.WaitAsync(TimeSpan.FromSeconds(10), Cancel);
        Assert.Contains(_told, text => text.Contains("Mine"));
        Assert.Equal(2, _host.QueueItems.Count);

        Post(() => _member.TogglePlayPauseCommand.Execute(null));
        await Until(() => !_host.IsPlaying && !_member.IsPlaying);

        Post(() => _member.PreviousCommand.Execute(null));
        await Until(() => _host.Title == "One" && _member.Title == "One");
    }

    [Fact]
    public async Task ASongTheMemberLacks_IsPlayedFromTheHostsFile()
    {
        var path = Path.Combine(_folder, "Three.flac");
        var file = RandomNumberGenerator.GetBytes(300_000);
        await File.WriteAllBytesAsync(path, file, Cancel);
        _hostSongs[2] = _hostSongs[2] with { MediaUri = new Uri(path).AbsoluteUri };
        await _host.PlayTracksAsync(_hostSongs, 2);
        await OpenAndJoin(RoomPermission.Listen, streaming: true);

        await Until(() => _member is { IsPlaying: true, Title: "Three" });
        await using var played = await _memberEngine.Loaded!.OpenReadAsync(Cancel);
        var heard = new MemoryStream();
        await played.CopyToAsync(heard, Cancel);
        Assert.Equal(file, heard.ToArray());
        File.Delete(path); // not held open by the room

        var panel = new SongDetailsViewModel(_member, null) { IsActive = true };
        await Until(() => panel is { HasTags: true, HasMetadata: true });
        Assert.Equal("Three", panel.Tags[0].Values[0].Text);
        Assert.Equal("From the document", panel.Metadata[0].Values[0].Text);

        Post(() => _host.PlayQueueItemCommand.Execute(_host.QueueItems[0])); // one the member has
        await Until(() => _member.Title == "One" && !panel.HasTags && !panel.HasMetadata);
    }

    [Fact]
    public async Task ASongTheHostLacks_IsSentToIt_PlaysThere_AndLeavesWithTheRoom()
    {
        var path = Path.Combine(_folder, "Mine.flac");
        var file = RandomNumberGenerator.GetBytes(300_000);
        await File.WriteAllBytesAsync(path, file, Cancel);
        _memberSongs[2] = _memberSongs[2] with { MediaUri = new Uri(path).AbsoluteUri };
        await _host.PlayTracksAsync([_hostSongs[0]], 0);
        await OpenAndJoin(RoomPermission.Control, streaming: true);
        await Until(() => _member.Title == "One" && _member.CanControlPlayback);

        Task play = null!;
        Post(() => play = _member.PlayAsync(_memberSongs[2])); // Play, with control: at once
        await play.WaitAsync(TimeSpan.FromSeconds(10), Cancel);

        await Until(() => _host is { Title: "Mine", IsPlaying: true });
        await using var played = await _hostEngine.Loaded!.OpenReadAsync(Cancel);
        var heard = new MemoryStream();
        await played.CopyToAsync(heard, Cancel);
        Assert.Equal(file, heard.ToArray());
        Assert.False(_host.CanAddToPlaylist); // it is in no library
        await Until(() => _host.RoomDetails?.Tags[0].Value == _memberSongs[2].Title); // what the sender told
        Assert.Contains(_told, text => text.Contains("Mine"));

        Post(() => _host.PreviousCommand.Execute(null));
        await Until(() => _host.Title == "One");
        Assert.Equal(2, _host.QueueItems.Count);
        Post(() => _hostPlayer!.Dispose());
        Assert.Single(_host.QueueItems);
    }

    [Fact]
    public async Task ListenOnlyMember_IsToldTheyCannotAdd()
    {
        await _host.PlayTracksAsync([_hostSongs[0]], 0);
        await OpenAndJoin(RoomPermission.Listen);

        await _member.PlayAsync(_memberSongs[1]);

        Assert.Single(_told);
        Assert.Single(_host.QueueItems);
    }
}