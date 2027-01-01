namespace Shirabe.Rooms;

/// <summary>
/// The room as a member sees it: what the host says, and keeping the member's player in step with it. Everything, the
/// events too, happens through <c>post</c>, one thing at a time.
/// </summary>
public sealed class RoomMemberSession : IAsyncDisposable
{
    /// <summary>Further out than this, playback is moved to where the host is.</summary>
    public const long DriftMs = 400;

    private static readonly long PingEveryMs = 5000;

    // How long the host may still be on the song this player has already faded out of.
    private static readonly long BehindMs = 3000;

    private readonly RoomClient _client;
    private readonly IMemberPlayer _player;
    private readonly FriendList _friends;
    private readonly RoomProfile _profile;
    private readonly Action<Action> _post;
    private readonly Func<long> _clock;
    private readonly Dictionary<int, TaskCompletionSource<CommandError?>> _asked = [];
    private readonly Queue<(long RoundTrip, long Offset)> _clocks = new();
    private long _offset; // host's clock minus ours
    private long _pinged = long.MinValue / 2;
    private int _nextId;
    private State? _state;
    private Guid? _loaded; // the entry the player was last given, found or not
    private Guid? _prepared;
    private (Guid? Entry, long At) _left; // what the player went on from by itself
    private bool _applying;
    private bool _again;
    private bool _over;

    public RoomMemberSession(RoomClient client, IMemberPlayer player, FriendList friends, RoomProfile profile,
        Action<Action> post, Func<long>? clock = null)
    {
        _client = client;
        _player = player;
        _friends = friends;
        _profile = profile;
        _post = post;
        _clock = clock ?? (() => Environment.TickCount64);
        _player.Advanced += OnAdvanced;
    }

    /// <summary>0 until the host has let this member in.</summary>
    public int Me { get; private set; }

    public IReadOnlyList<MemberInfo> Members { get; private set; } = [];

    public RoomSettings? Settings { get; private set; }

    public Queue Queue { get; private set; } = new(0, null, []);

    public RoomPermission Permission => Members.FirstOrDefault(m => m.Id == Me)?.Permission ?? RoomPermission.Listen;

    /// <summary>The current song is not in this member's library, so they hear nothing.</summary>
    public bool IsMissing { get; private set; }

    public event Action? Changed;

    /// <summary>The room is over for this member; the message says why, null for a lost connection.</summary>
    public event Action<RoomMessage?>? Ended;

    /// <summary>Reads what the host sends until the room is over.</summary>
    public async Task RunAsync()
    {
        RoomMessage? farewell = null;
        await foreach (var message in _client.Messages.ReadAllAsync().ConfigureAwait(false))
        {
            if (message is Refused or Kick or Closed) farewell = message;
            else _post(() => Handle(message));
        }

        _post(() => End(farewell));
    }

    /// <summary>Asks the host to do something; null when it was done.</summary>
    public Task<CommandError?> SendAsync(CommandKind kind, Guid? entry = null, RoomTrack? track = null,
        long positionMs = 0, bool playNext = false, int index = 0)
    {
        if (_over) return Task.FromResult<CommandError?>(CommandError.NotAllowed);

        var command = new Command(++_nextId, kind, entry, track, positionMs, playNext, index);
        var answer = new TaskCompletionSource<CommandError?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _asked[command.Id] = answer;
        _client.Send(command);
        return answer.Task;
    }

    /// <summary>Call about once a second: measures the clocks and corrects drift.</summary>
    public void Tick()
    {
        if (_over || Me == 0) return;

        var every = _clocks.Count < 4 ? 500 : PingEveryMs;
        if (_clock() - _pinged >= every)
        {
            _pinged = _clock();
            _client.Send(new Ping(++_nextId, _pinged));
        }

        Correct();
    }

    /// <summary>Brings the player to what the host plays, for a member who had stepped out of step on purpose.</summary>
    public void Resync() => _ = ApplyAsync();

    /// <summary>Where the host is now, by the last state and the measured clocks.</summary>
    public TimeSpan HostPosition
    {
        get
        {
            if (_state is not { } state) return TimeSpan.Zero;
            var passed = state.Playing ? (_clock() + _offset - state.HostTimeMs) * state.Speed : 0;
            return TimeSpan.FromMilliseconds(Math.Max(0, state.PositionMs + passed));
        }
    }

    private void Handle(RoomMessage message)
    {
        if (_over) return;

        switch (message)
        {
            case Welcome welcome:
                var first = Me == 0;
                (Me, Members, Settings) = (welcome.You, welcome.Everyone, welcome.Settings);
                if (first)
                {
                    _pinged = _clock();
                    _client.Send(new Ping(++_nextId, _pinged));
                }

                MeetEveryone();
                break;
            case Members members:
                Members = members.Everyone;
                MeetEveryone();
                break;
            case PictureRequest wanted when _profile.Picture is { } own && wanted.PictureHash == _profile.PictureHash:
                _client.Send(new Picture(wanted.PictureHash, own));
                return;
            case Picture picture:
                // Only one that someone here shows.
                if (Members.All(m => m.PictureHash != picture.PictureHash) ||
                    !_friends.SavePicture(picture.PictureHash, picture.Image)) return;
                break;
            case Queue queue when queue.Revision > Queue.Revision:
                Queue = queue;
                _ = ApplyAsync();
                break;
            case State state when state.Sequence > (_state?.Sequence ?? 0):
                _state = state;
                _ = ApplyAsync();
                return; // sent every few seconds, and nothing a screen shows
            case Pong pong:
                var roundTrip = _clock() - pong.SentMs;
                if (roundTrip < 0) return;
                _clocks.Enqueue((roundTrip, pong.HostTimeMs - (pong.SentMs + roundTrip / 2)));
                if (_clocks.Count > 8) _clocks.Dequeue();
                _offset = _clocks.MinBy(c => c.RoundTrip).Offset; // the quickest answer is the truest
                Correct();
                return;
            case Result result:
                if (_asked.Remove(result.Id, out var answer)) answer.SetResult(result.Error);
                return;
            default:
                return;
        }

        Changed?.Invoke();
    }

    private void MeetEveryone()
    {
        foreach (var hash in Members.Where(m => m.Id != Me).Select(m => m.PictureHash).OfType<string>().Distinct())
            if (_friends.Picture(hash) is null)
                _client.Send(new PictureRequest(hash));
    }

    // Makes the player play what the host plays. One at a time: a change that comes while a song loads runs it again.
    private async Task ApplyAsync()
    {
        if (_applying)
        {
            _again = true;
            return;
        }

        _applying = true;
        try
        {
            do
            {
                _again = false;
                if (_over || _state is not { } state) break;
                _player.Speed = state.Speed;

                var entry = Queue.Entries.FirstOrDefault(e => e.Id == state.EntryId);
                if (_left.Entry is not null && state.EntryId == _left.Entry && _clock() - _left.At < BehindMs) break;
                // The queue with this entry may still be on its way.
                if (state.EntryId is not null && entry is null) break;
                if (_loaded != state.EntryId) await LoadAsync(entry);
                if (_over || _again) continue;

                if (entry is null || IsMissing) continue;
                if (_state.Playing && !_player.IsPlaying)
                {
                    _player.Seek(HostPosition);
                    _player.Play();
                }
                else if (!_state.Playing && _player.IsPlaying) _player.Pause();

                Correct();
                await PrepareAsync(entry);
            } while (_again);
        }
        finally
        {
            _applying = false;
        }
    }

    private async Task LoadAsync(QueueEntry? entry)
    {
        _loaded = entry?.Id;
        _prepared = null;
        var missing = false;
        if (entry is null) _player.Unload();
        else if (await _player.LoadAsync(entry.Track)) _player.Seek(HostPosition);
        else
        {
            _player.Unload();
            missing = true;
        }

        if (entry is not null) _client.Send(new Have(entry.Id, !missing));
        if (IsMissing == missing) return;
        IsMissing = missing;
        Changed?.Invoke();
    }

    private async Task PrepareAsync(QueueEntry current)
    {
        var next = Queue.Entries.SkipWhile(e => e.Id != current.Id).Skip(1).FirstOrDefault();
        if (next?.Id == _prepared) return;

        _prepared = next?.Id;
        await _player.PrepareNextAsync(next?.Track, TimeSpan.FromMilliseconds(Settings?.CrossfadeMs ?? 0));
    }

    private void OnAdvanced() => _post(() =>
    {
        if (_prepared is null) return;
        _left = (_loaded, _clock());
        _loaded = _prepared;
        _prepared = null;
        if (IsMissing)
        {
            IsMissing = false;
            Changed?.Invoke();
        }
    });

    private void Correct()
    {
        // Not while a song loads, and not while the host and this player are on different songs (a fade).
        if (_applying && !_again && _loaded != _state?.EntryId) return;
        if (_state is not { } state || IsMissing || _loaded != state.EntryId || state.Playing != _player.IsPlaying) return;

        var target = HostPosition;
        if (Math.Abs((_player.Position - target).TotalMilliseconds) > DriftMs) _player.Seek(target);
    }

    private void End(RoomMessage? farewell)
    {
        if (_over) return;
        _over = true;
        _player.Advanced -= OnAdvanced;
        foreach (var answer in _asked.Values) answer.TrySetResult(CommandError.NotAllowed);
        _asked.Clear();
        Ended?.Invoke(farewell);
    }

    /// <summary>Leaves the room. <see cref="Ended"/> is not raised for this.</summary>
    public async ValueTask DisposeAsync()
    {
        _over = true;
        _player.Advanced -= OnAdvanced;
        foreach (var answer in _asked.Values) answer.TrySetResult(CommandError.NotAllowed);
        _asked.Clear();
        await _client.DisposeAsync().ConfigureAwait(false);
    }
}