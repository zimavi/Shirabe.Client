using System.Net;

namespace Shirabe.Rooms;

/// <summary>What this user shows to others.</summary>
public sealed record RoomProfile(string Nickname, byte[]? Picture)
{
    public string? PictureHash => Picture is null ? null : FriendList.HashOf(Picture);
}

/// <summary>Someone the user has not let in before, waiting for an answer.</summary>
public sealed class PendingJoin
{
    internal PendingJoin(RoomPeer peer) => Peer = peer;

    internal RoomPeer Peer { get; }
    public string Nickname => Peer.Request!.Nickname;
    public string KeyId => Peer.Request!.KeyId;
}

/// <summary>
/// The room as its host runs it: who is in, what each may do, and telling everyone what the host's player does.
/// Everything, the events too, happens through <c>post</c>, one thing at a time.
/// </summary>
public sealed class RoomHostSession : IAsyncDisposable
{
    /// <summary>Songs already played that members still see.</summary>
    public const int PlayedShown = 20;

    private const int MaxPending = RoomLimits.MaxMembers;
    private static readonly long StateEveryMs = 5000;

    private sealed class Member
    {
        public required RoomPeer Peer { get; init; }
        public required int Id { get; init; }
        public RoomPermission? Own { get; set; } // set by the host for this one; else the room's default
        public Dictionary<Guid, int> Sending { get; } = []; // entry to transfer
        public Upload? Upload { get; set; } // one at a time
        public (Guid Id, CommandError Why) Refused { get; set; }
    }

    // A song a member sends, until it is in the queue.
    private sealed class Upload(int transfer, Guid id, ArrivingSong song)
    {
        public int Transfer => transfer;
        public Guid Id => id;
        public ArrivingSong Song => song;
        public Command? Waiting { get; set; } // to be done once all of it is here
    }

    private readonly RoomKeys _keys = new();
    private readonly RoomServer _server;
    private readonly IHostPlayer _player;
    private readonly FriendList _friends;
    private readonly RoomProfile _profile;
    private readonly Action<Action> _post;
    private readonly Func<long> _clock;
    private readonly List<Member> _members = [];
    private readonly List<PendingJoin> _pending = [];
    private readonly Dictionary<Guid, int> _addedBy = [];
    private Queue _queue = new(0, null, []);
    private int _from; // where in the host's queue that one starts
    private long _sequence;
    private long _stateSent;
    private int _nextId = 1;
    private int _nextTransfer = 1;
    private bool _closed;

    public RoomHostSession(IHostPlayer player, FriendList friends, RoomProfile profile, RoomSettings settings,
        Action<Action> post, Func<long>? clock = null)
    {
        _player = player;
        _friends = friends;
        _profile = profile;
        _post = post;
        _clock = clock ?? (() => Environment.TickCount64);
        Settings = settings with { Size = Math.Clamp(settings.Size, 2, RoomLimits.MaxMembers) };
        _server = new RoomServer(_keys);
        _server.Joining += peer => _post(() => OnJoining(peer));
        _server.Received += (peer, message) => _post(() => OnReceived(peer, message));
        _server.Left += peer => _post(() => OnLeft(peer));
    }

    public RoomSettings Settings { get; private set; }

    public int Port => _server.Port;

    /// <summary>The host first, as member 0.</summary>
    public IReadOnlyList<MemberInfo> Members =>
    [
        new(0, _profile.Nickname, _profile.PictureHash, RoomPermission.Control),
        .. _members.Select(Info),
    ];

    public IReadOnlyList<PendingJoin> Pending => _pending;

    /// <summary>Someone came, went, asks to come in, or may do something else now.</summary>
    public event Action? Changed;

    /// <param name="port">0 for a random one.</param>
    /// <exception cref="IOException">The port is taken.</exception>
    public void Start(int port = 0)
    {
        _server.Start(port);
        if (_profile.Picture is { } picture) _friends.SavePicture(_profile.PictureHash!, picture);
        _player.Changed += OnPlayerChanged;
        Publish();
    }

    /// <inheritdoc cref="RoomServer.FindPublicAddressAsync"/>
    public Task<IPEndPoint?> FindPublicAddressAsync(IReadOnlyList<string> stunServers) =>
        _server.FindPublicAddressAsync(stunServers);

    /// <inheritdoc cref="RoomServer.AdvertiseAsync"/>
    public Task AdvertiseAsync(IReadOnlyList<IPEndPoint> addresses, IReadOnlyList<string> dhtNodes) =>
        _closed ? Task.CompletedTask : _server.AdvertiseAsync(_keys.Secret, addresses, dhtNodes);

    public InviteLink Invite(IReadOnlyList<IPEndPoint> addresses) => new(_keys.Secret, _keys.Hash, addresses);

    public void Accept(PendingJoin pending)
    {
        if (!_pending.Remove(pending)) return;

        if (IsFull) pending.Peer.Close(new Refused(RefusalReason.Full));
        else Admit(pending.Peer);
        Changed?.Invoke();
    }

    public void Decline(PendingJoin pending)
    {
        if (!_pending.Remove(pending)) return;

        pending.Peer.Close(new Refused(RefusalReason.Declined));
        Changed?.Invoke();
    }

    public void SetPermission(int memberId, RoomPermission level)
    {
        if (_members.Find(m => m.Id == memberId) is not { } member) return;

        member.Own = level;
        _friends.SetPermission(member.Peer.Request!.KeyId, level);
        member.Peer.Send(new Permission(member.Id, level));
        AnnounceMembers();
    }

    /// <summary>Applies to everyone the host has not set apart.</summary>
    public void SetDefaultPermission(RoomPermission level) =>
        ChangeSettings(Settings with { DefaultPermission = level });

    public void ChangeSettings(RoomSettings settings)
    {
        Settings = settings with { Size = Math.Clamp(settings.Size, 2, RoomLimits.MaxMembers) };
        var everyone = Members;
        if (!Settings.Streaming)
            foreach (var member in _members)
            {
                foreach (var transfer in member.Sending.Values)
                {
                    member.Peer.StopSong(transfer);
                    member.Peer.Send(new Cancel(transfer));
                }

                member.Sending.Clear();
                if (member.Upload is { Song.IsComplete: false }) DropUpload(member);
            }

        foreach (var member in _members) member.Peer.Send(new Welcome(member.Id, everyone, Settings, TakesDetails: true));
        Changed?.Invoke();
    }

    public void Kick(int memberId) => Remove(memberId, block: false);

    /// <summary>Kicks, and refuses this friend from now on.</summary>
    public void Block(int memberId) => Remove(memberId, block: true);

    /// <summary>Call about once a second: members are told where playback is even when nothing changes.</summary>
    public void Tick()
    {
        if (!_closed && _clock() - _stateSent >= StateEveryMs) SendState();
    }

    private bool IsFull => _members.Count + 1 >= Settings.Size;

    private MemberInfo Info(Member m) => new(m.Id, m.Peer.Request!.Nickname, m.Peer.Request.PictureHash, Level(m));

    private RoomPermission Level(Member m) => m.Own ?? Settings.DefaultPermission;

    private void OnJoining(RoomPeer peer)
    {
        if (_closed) return;

        var friend = _friends.Find(peer.Request!.KeyId);
        if (friend is { Blocked: true }) peer.Close(new Refused(RefusalReason.Blocked));
        else if (friend is not null)
        {
            // The same friend again, after a lost connection that has not timed out yet.
            foreach (var old in _members.Where(m => m.Peer.Request!.KeyId == peer.Request.KeyId).ToList())
            {
                _members.Remove(old);
                old.Peer.Close(new Closed());
            }

            if (IsFull) peer.Close(new Refused(RefusalReason.Full));
            else Admit(peer);
        }
        else if (IsFull || _pending.Count >= MaxPending) peer.Close(new Refused(RefusalReason.Full));
        else _pending.Add(new PendingJoin(peer));

        Changed?.Invoke();
    }

    private void Admit(RoomPeer peer)
    {
        var request = peer.Request!;
        _friends.Remember(request.KeyId, request.Nickname, request.PictureHash);
        var member = new Member { Peer = peer, Id = _nextId++, Own = _friends.Find(request.KeyId)!.Permission };
        _members.Add(member);

        peer.Admit(new Welcome(member.Id, Members, Settings, TakesDetails: true));
        peer.Send(_queue);
        peer.Send(CurrentState());
        if (request.PictureHash is { } hash && _friends.Picture(hash) is null) peer.Send(new PictureRequest(hash));
        AnnounceMembers();
    }

    private void Remove(int memberId, bool block)
    {
        if (_members.Find(m => m.Id == memberId) is not { } member) return;

        _members.Remove(member);
        if (block) _friends.Block(member.Peer.Request!.KeyId);
        member.Peer.Close(new Kick());
        AnnounceMembers();
    }

    private void OnLeft(RoomPeer peer)
    {
        var gone = _pending.RemoveAll(p => p.Peer == peer) > 0;
        if (_members.RemoveAll(m => m.Peer == peer) > 0) AnnounceMembers();
        else if (gone) Changed?.Invoke();
    }

    private void AnnounceMembers()
    {
        var members = new Members(Members);
        foreach (var member in _members) member.Peer.Send(members);
        Changed?.Invoke();
    }

    private async void OnReceived(RoomPeer peer, RoomMessage message)
    {
        if (_closed || _members.Find(m => m.Peer == peer) is not { } member) return;

        switch (message)
        {
            case Ping ping:
                peer.Send(new Pong(ping.Id, ping.SentMs, _clock()));
                break;
            case PictureRequest wanted when _friends.Picture(wanted.PictureHash) is { } image:
                peer.Send(new Picture(wanted.PictureHash, image));
                break;
            // Only the picture they said was theirs.
            case Picture picture when picture.PictureHash == peer.Request!.PictureHash &&
                                      _friends.SavePicture(picture.PictureHash, picture.Image):
                AnnounceMembers();
                break;
            case Have { HasIt: false, WantsDetails: true } lacking when IsNear(lacking.EntryId):
                // Before the song, so that it is there when the song is.
                var details = await _player.DetailsAsync(lacking.EntryId);
                _post(async () =>
                {
                    if (_closed || !_members.Contains(member)) return;
                    if (details is not null) peer.Send(new Details(lacking.EntryId, details));
                    await StreamAsync(member, lacking.EntryId, lacking.Compressed);
                });
                break;
            case Have { HasIt: false } lacking:
                await StreamAsync(member, lacking.EntryId, lacking.Compressed);
                break;
            case Details given when member.Upload is { } about && about.Id == given.EntryId:
                about.Song.Details = given.Song;
                break;
            case Offer offer:
                Receive(member, offer);
                break;
            case Chunk chunk when member.Upload is { } upload && upload.Transfer == chunk.Transfer:
                try
                {
                    upload.Song.Add(chunk.Offset, chunk.Data);
                }
                catch (RoomProtocolException)
                {
                    DropUpload(member);
                    break;
                }

                if (upload.Song.IsComplete && upload.Waiting is { } waiting)
                {
                    upload.Waiting = null;
                    await AnswerAsync(member, waiting);
                }

                break;
            // Below zero are the member's own transfers.
            case Cancel { Transfer: < 0 } stopped:
                if (member.Upload?.Transfer == stopped.Transfer) DropUpload(member);
                break;
            case Cancel cancel:
                peer.StopSong(cancel.Transfer);
                foreach (var (entry, _) in member.Sending.Where(s => s.Value == cancel.Transfer).ToList())
                    member.Sending.Remove(entry);
                break;
            case Command command:
                if (command is { Kind: CommandKind.Add, EntryId: { } id } && member.Upload is { } coming &&
                    coming.Id == id && !coming.Song.IsComplete) coming.Waiting = command;
                else await AnswerAsync(member, command);
                break;
        }
    }

    private async Task AnswerAsync(Member member, Command command)
    {
        var error = await DoAsync(member, command);
        _post(() =>
        {
            if (member.Upload?.Id == command.EntryId) member.Upload = null; // in the queue now, or never
            member.Peer.Send(new Result(command.Id, error));
        });
    }

    // Taken without asking the host, within what the room may hold.
    private void Receive(Member member, Offer offer)
    {
        CommandError? why = null;
        if (offer.Transfer >= 0 || !Settings.Streaming || member.Upload is not null) why = CommandError.SongMissing;
        else if (Level(member) < RoomPermission.Queue) why = CommandError.NotAllowed;
        else if (_player.HeldBytes + _members.Sum(m => m.Upload?.Song.Length ?? 0) + offer.Length >
                 RoomLimits.MaxHeldBytes) why = CommandError.NoRoom;

        if (why is { } refused)
        {
            member.Refused = (offer.EntryId, refused);
            member.Peer.Send(new Cancel(offer.Transfer));
        }
        else member.Upload = new Upload(offer.Transfer, offer.EntryId,
            new ArrivingSong(offer.Length) { Compressed = offer.Compressed });
    }

    private void DropUpload(Member member)
    {
        if (member.Upload is not { } upload) return;
        member.Upload = null;
        member.Peer.Send(new Cancel(upload.Transfer));
        if (upload.Waiting is { } command) member.Peer.Send(new Result(command.Id, CommandError.SongMissing));
    }

    // Only what plays now and next: a member cannot collect the queue, or the library, by asking.
    private bool IsNear(Guid entry) =>
        _player.CurrentIndex is >= 0 and var index && _player.Queue.Skip(index).Take(2).Any(e => e.Id == entry);

    private async Task StreamAsync(Member member, Guid entry, bool compressed)
    {
        if (!Settings.Streaming || !IsNear(entry) || member.Sending.ContainsKey(entry)) return;
        if (_player.Open(entry) is not { Length: > 0 and <= RoomLimits.MaxSongBytes } song) return;

        var transfer = _nextTransfer++;
        member.Sending[entry] = transfer;
        if (!compressed || song.Compressed) Send(member, entry, transfer, song);
        else
        {
            var smaller = await _player.CompressAsync(entry);
            _post(() => Send(member, entry, transfer, smaller ?? song));
        }
    }

    private void Send(Member member, Guid entry, int transfer, HostSong song)
    {
        // Called off, or the member gone, while it was being made smaller.
        if (_closed || !_members.Contains(member) || member.Sending.GetValueOrDefault(entry) != transfer) return;

        member.Peer.Send(new Offer(transfer, entry, song.Length, song.Compressed, song.CanShrink));
        member.Peer.SendSong(transfer, song.Length, song.Read);
    }

    private async Task<CommandError?> DoAsync(Member member, Command command)
    {
        var level = Level(member);
        var needed = command.Kind is CommandKind.Add or CommandKind.Remove
            ? RoomPermission.Queue
            : RoomPermission.Control;
        if (level < needed) return CommandError.NotAllowed;

        switch (command.Kind)
        {
            case CommandKind.Play: _player.Play(); break;
            case CommandKind.Pause: _player.Pause(); break;
            case CommandKind.Seek: _player.Seek(TimeSpan.FromMilliseconds(command.PositionMs)); break;
            case CommandKind.Next: _player.Next(); break;
            case CommandKind.Previous: _player.Previous(); break;
            case CommandKind.Jump:
                if (!_player.Jump(command.EntryId!.Value)) return CommandError.NoSuchEntry;
                break;
            case CommandKind.Add:
                if (_player.Queue.Count >= 100_000) return CommandError.QueueFull; // a member in a loop
                ArrivingSong? sent = null;
                if (command.EntryId is { } offered)
                {
                    if (member.Upload is not { } upload || upload.Id != offered)
                        return member.Refused.Id == offered ? member.Refused.Why : CommandError.SongMissing;
                    sent = upload.Song;
                }

                if (await _player.AddAsync(command.Track!, command.PlayNext, sent) is not { } added)
                    return CommandError.SongMissing;
                _post(() =>
                {
                    _addedBy[added] = member.Id;
                    Publish();
                });
                break;
            case CommandKind.Remove:
                var id = command.EntryId!.Value;
                if (level < RoomPermission.Control && _addedBy.GetValueOrDefault(id) != member.Id)
                    return CommandError.NotAllowed;
                if (!_player.Remove(id)) return CommandError.NoSuchEntry;
                break;
            case CommandKind.Move:
                if (!_player.Move(command.EntryId!.Value, _from + command.Index)) return CommandError.NoSuchEntry;
                break;
        }

        return null;
    }

    private void OnPlayerChanged() => _post(Publish);

    // Sends the queue if it differs from what members have, then where playback is.
    private void Publish()
    {
        if (_closed) return;

        var queue = _player.Queue;
        var index = _player.CurrentIndex;
        _from = Math.Max(0, index - PlayedShown);
        var entries = queue.Skip(_from).Take(RoomLimits.MaxQueue)
            .Select(e => new QueueEntry(e.Id, Short(e.Track), _addedBy.GetValueOrDefault(e.Id)))
            .ToList();
        Guid? current = index >= 0 && index < queue.Count ? queue[index].Id : null;

        if (current != _queue.Current || !entries.SequenceEqual(_queue.Entries))
        {
            _queue = new Queue(_queue.Revision + 1, current, entries);
            foreach (var member in _members) member.Peer.Send(_queue);
        }

        SendState();
    }

    private void SendState()
    {
        _stateSent = _clock();
        var state = CurrentState();
        foreach (var member in _members) member.Peer.Send(state);
    }

    private State CurrentState() => new(++_sequence, _queue.Current, _player.IsPlaying,
        Math.Max(0, (long)_player.Position.TotalMilliseconds), _clock(), Math.Clamp(_player.Speed, 0.5, 2));

    // Tags can be longer than a message may carry.
    private static RoomTrack Short(RoomTrack track)
    {
        static string? Cut(string? text) => text is { Length: > RoomLimits.MaxText } ? text[..RoomLimits.MaxText] : text;
        return new RoomTrack(Cut(track.Title)!, Cut(track.Artist), Cut(track.Album), Math.Max(0, track.DurationMs));
    }

    /// <summary>Closes the room for good: its link and invites stop working.</summary>
    public async ValueTask DisposeAsync()
    {
        if (_closed) return;
        _closed = true;
        _player.Changed -= OnPlayerChanged;
        await _server.DisposeAsync().ConfigureAwait(false);
        _keys.Dispose();
    }
}