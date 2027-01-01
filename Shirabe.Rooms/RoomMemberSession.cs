using System.Collections.Concurrent;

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

    // How long a transfer is watched before its line is judged, and how much must be left of it to be worth a switch.
    private static readonly long JudgeAfterMs = 3000;
    private static readonly long WorthSwitchingMs = 10_000;

    private readonly RoomClient _client;
    private readonly IMemberPlayer _player;
    private readonly FriendList _friends;
    private readonly RoomProfile _profile;
    private readonly Action<Action> _post;
    private readonly Func<long> _clock;
    private readonly Dictionary<int, TaskCompletionSource<CommandError?>> _asked = [];
    // The songs asked of the host: the current and the next one at most. Held in memory only.
    private readonly Dictionary<Guid, Incoming> _streams = [];
    // The songs' bytes by transfer. Filled as they are read, not through post: a player waiting for a part there
    // would otherwise hold up the part it waits for.
    private readonly ConcurrentDictionary<int, ArrivingSong> _arriving = new();
    private readonly Queue<(long RoundTrip, long Offset)> _clocks = new();
    private readonly Dictionary<Guid, SongDetails> _details = []; // of songs asked about
    private bool _hostTakesDetails;
    private long _offset; // host's clock minus ours
    private long _pinged = long.MinValue / 2;
    private int _nextId;
    private int _sent; // this side's transfers count down, so that they are never taken for the host's
    private readonly SemaphoreSlim _sending = new(1);
    private State? _state;
    private Guid? _loaded; // the entry the player was last given, found or not
    private Guid? _prepared;
    private (Guid? Entry, long At) _left; // what the player went on from by itself
    private bool _slowDown; // a song did not come fast enough
    private bool _slowUp; // or did not go
    private Uploading? _uploading;
    private bool _applying;
    private bool _again;
    private bool _over;

    private sealed class Incoming
    {
        public int Transfer;
        public ArrivingSong? Song;
        public long Since; // of its first part
        public bool AskedCompressed;
        public bool WaitForAll; // it ran dry once
        public bool Failed; // all of it came, and it still cannot be played
    }

    private sealed class Uploading
    {
        public required int Transfer { get; init; }
        public required long Length { get; init; }
        public required long PlaysForMs { get; init; }
        public required bool CanShrink { get; init; }
        public long Read; // set where the parts are read, off the posting thread
        public long Since;
        public bool Restart;
    }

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

    /// <summary>The current song is missing and on its way from the host.</summary>
    public bool IsArriving =>
        IsMissing && _loaded is { } id && _streams.GetValueOrDefault(id) is { Failed: false } stream &&
        (stream.Song is not null || stream.AskedCompressed); // the host takes a moment to make that copy

    /// <summary>The host's tags and metadata of the current song; null for one this member has.</summary>
    public SongDetails? Details => _loaded is { } id ? _details.GetValueOrDefault(id) : null;

    /// <summary>What this member asks for and sends; a change is heard from the next song.</summary>
    public RoomQuality Quality { get; set; }

    /// <summary>What is heard is the host's smaller copy.</summary>
    public bool IsCompressed =>
        !IsMissing && _loaded is { } id && _streams.GetValueOrDefault(id) is { Song.Compressed: true };

    public event Action? Changed;

    /// <summary>The room is over for this member; the message says why, null for a lost connection.</summary>
    public event Action<RoomMessage?>? Ended;

    /// <summary>Reads what the host sends until the room is over.</summary>
    public async Task RunAsync()
    {
        RoomMessage? farewell = null;
        await foreach (var message in _client.Messages.ReadAllAsync().ConfigureAwait(false))
        {
            switch (message)
            {
                case Refused or Kick or Closed:
                    farewell = message;
                    break;
                case Offer offer:
                    // The current and the next, and a little room for ones just called off.
                    var song = _arriving.Count < 4
                        ? new ArrivingSong(offer.Length) { Compressed = offer.Compressed, CanShrink = offer.CanShrink }
                        : null;
                    if (song is not null) _arriving[offer.Transfer] = song;
                    _post(() => Take(offer, song));
                    break;
                case Chunk chunk when _arriving.TryGetValue(chunk.Transfer, out var arriving):
                    try
                    {
                        arriving.Add(chunk.Offset, chunk.Data);
                        _post(() => Receive(chunk.Transfer));
                    }
                    catch (RoomProtocolException)
                    {
                        _post(() => Spoiled(chunk.Transfer));
                    }

                    break;
                default:
                    _post(() => Handle(message));
                    break;
            }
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

    /// <summary>
    /// Sends the host a song it lacks and has it added; null when it is in the queue. One song at a time.
    /// </summary>
    /// <param name="compress">Makes the smaller copy; null from it when there is none.</param>
    public async Task<CommandError?> UploadAsync(RoomTrack track, bool playNext, HostSong file,
        Func<Task<HostSong?>>? compress = null, SongDetails? details = null)
    {
        await _sending.WaitAsync(); // not ConfigureAwait(false): what follows belongs where the rest happens
        try
        {
            HostSong? smaller = null;
            while (true)
            {
                if (compress is not null && smaller is null &&
                    (Quality == RoomQuality.Compressed || Quality == RoomQuality.Automatic && _slowUp))
                {
                    smaller = await compress();
                    compress = null; // once is enough, whatever came of it
                }

                if (_over) return CommandError.NotAllowed;

                var song = smaller ?? file;
                var upload = new Uploading
                {
                    Transfer = --_sent,
                    Length = song.Length,
                    PlaysForMs = track.DurationMs,
                    CanShrink = compress is not null,
                };
                _uploading = upload;
                var id = Guid.NewGuid();
                _client.Send(new Offer(upload.Transfer, id, song.Length, song.Compressed));
                if (details is not null && _hostTakesDetails) _client.Send(new Details(id, details));
                _client.SendSong(upload.Transfer, song.Length, (offset, buffer) =>
                {
                    var read = song.Read(offset, buffer);
                    if (Interlocked.Read(ref upload.Since) == 0) Interlocked.Exchange(ref upload.Since, _clock());
                    Interlocked.Add(ref upload.Read, read);
                    return read;
                });
                var error = await SendAsync(CommandKind.Add, id, track, playNext: playNext);
                _client.StopSong(upload.Transfer);
                _uploading = null;
                if (error is null || !upload.Restart) return error;
            }
        }
        finally
        {
            _uploading = null;
            _sending.Release();
        }
    }

    // The line is not carrying the file: what is on its way is called off, and the smaller copy asked for or sent.
    private void Judge()
    {
        if (Quality != RoomQuality.Automatic) return;

        if (_uploading is { CanShrink: true, Restart: false } up &&
            TooSlow(up.Length, Interlocked.Read(ref up.Read), Interlocked.Read(ref up.Since), up.PlaysForMs))
        {
            _slowUp = up.Restart = true;
            _client.StopSong(up.Transfer);
            _client.Send(new Cancel(up.Transfer));
        }

        if (_slowDown || _state is not { } state ||
            Queue.Entries.FirstOrDefault(e => e.Id == state.EntryId) is not { Track.DurationMs: > 0 } current) return;

        // Both the current song and the next must be here before the current one is over.
        var left = (long)((current.Track.DurationMs - HostPosition.TotalMilliseconds) / state.Speed);
        if (!_streams.Values.Any(s => s is { AskedCompressed: false, Song: { IsComplete: false } song } &&
                                      (song.Starved || TooSlow(song.Length, song.Received, s.Since, left)))) return;

        _slowDown = true;
        // A file with no smaller copy goes on coming as it is: starting it again would gain nothing.
        var again = _streams.Where(s => s.Value is { AskedCompressed: false, Song: { IsComplete: false, CanShrink: true } })
            .Select(s => s.Key).ToList();
        foreach (var id in again) Lose(id);
        if (again.Count > 0) _ = ApplyAsync(); // asks again
    }

    private bool TooSlow(long length, long done, long since, long dueInMs)
    {
        var passed = _clock() - since;
        if (since == 0 || done <= 0 || passed < JudgeAfterMs) return false;

        var arrivesIn = (length - done) / (done / (double)passed);
        return arrivesIn >= Math.Max(dueInMs * 0.7, WorthSwitchingMs);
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

        Judge();

        // The line could not keep up: silence until all of it is here.
        if (!IsMissing && _loaded is { } id &&
            _streams.GetValueOrDefault(id) is { WaitForAll: false, Song.Starved: true } playing)
        {
            playing.WaitForAll = true;
            Silence();
            if (Ready(id)) _ = ApplyAsync(); // the rest came in the meantime
        }

        Correct();
    }

    /// <summary>
    /// Forgets the songs sent by the host. Before the player lets go of one of them: a decoder may be waiting for more.
    /// </summary>
    public void DropStreams()
    {
        foreach (var id in _streams.Keys.ToList()) Drop(id);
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
                var streamed = Settings?.Streaming ?? false;
                (Me, Members, Settings) = (welcome.You, welcome.Everyone, welcome.Settings);
                _hostTakesDetails = welcome.TakesDetails;
                if (!Settings.Streaming)
                    foreach (var id in _streams.Keys.ToList()) Lose(id);
                else if (!first && !streamed) _ = ApplyAsync(); // asks for what is missing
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
            case Details details:
                if (_details.Count >= 8) // only the current and next are ever needed again
                    foreach (var id in _details.Keys.Where(id => id != _loaded).ToList()) _details.Remove(id);
                _details[details.EntryId] = details.Song;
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
            case Cancel { Transfer: < 0 } unwanted: // the host does not take this one
                _client.StopSong(unwanted.Transfer);
                return;
            case Cancel cancel:
                foreach (var (id, _) in _streams.Where(s => s.Value.Transfer == cancel.Transfer).ToList())
                    if (_streams[id].Song is { IsComplete: false })
                        Lose(id);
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

    // The host begins to send a song; taken only if it was asked for.
    private void Take(Offer offer, ArrivingSong? song)
    {
        if (_over) return;
        if (song is not null && _streams.GetValueOrDefault(offer.EntryId) is { Song: null } asked)
        {
            (asked.Transfer, asked.Song) = (offer.Transfer, song);
            Changed?.Invoke();
            return;
        }

        _arriving.TryRemove(offer.Transfer, out _);
        _client.Send(new Cancel(offer.Transfer));
    }

    private void Receive(int transfer)
    {
        var (id, stream) = _streams.FirstOrDefault(s => s.Value.Song is not null && s.Value.Transfer == transfer);
        if (_over || stream?.Song is not { } song) return; // called off
        if (stream.Since == 0) stream.Since = _clock();

        var waiting = IsMissing && id == _loaded && Ready(id);
        var nextIsIn = song.IsComplete && id != _loaded && _prepared == id;
        if (nextIsIn) _prepared = null; // it can be lined up now
        if (waiting || nextIsIn) _ = ApplyAsync();
    }

    private void Spoiled(int transfer)
    {
        foreach (var (id, _) in _streams.Where(s => s.Value.Song is not null && s.Value.Transfer == transfer).ToList())
            Lose(id);
    }

    private void Drop(Guid id)
    {
        if (!_streams.Remove(id, out var stream) || stream.Song is not { } song) return;
        _arriving.TryRemove(stream.Transfer, out _);
        _client.Send(new Cancel(stream.Transfer)); // also when done, so that the host will send it again if asked
        song.Cancel();
    }

    // No more of this one is coming: a player that was in the middle of it must let go.
    private void Lose(Guid id)
    {
        var cut = id == _loaded && !IsMissing && _streams.GetValueOrDefault(id)?.Song is { IsComplete: false };
        Drop(id);
        if (cut) Silence();
    }

    private void Silence()
    {
        _player.Unload();
        IsMissing = true;
        Changed?.Invoke();
    }

    private void Ask(Guid entry)
    {
        var compressed = Quality == RoomQuality.Compressed || Quality == RoomQuality.Automatic && _slowDown;
        if (Settings is { Streaming: true } && !_streams.TryAdd(entry, new Incoming { AskedCompressed = compressed }))
            return;
        _client.Send(new Have(entry, false, compressed, WantsDetails: true));
    }

    // Enough has come to start where the host is, and the rest should come before it is needed.
    private bool Ready(Guid id)
    {
        if (_streams.GetValueOrDefault(id) is not { Song: { } song, Failed: false } stream) return false;
        if (song.IsComplete) return true;
        if (stream.WaitForAll || Queue.Entries.FirstOrDefault(e => e.Id == id) is not { Track.DurationMs: > 0 } entry)
            return false;

        var at = HostPosition.TotalMilliseconds / entry.Track.DurationMs;
        var passed = _clock() - stream.Since;
        if (stream.Since == 0 || passed < 1000 || !song.CanStartAt(at)) return false;

        var arrivesIn = (song.Length - song.Received) / (song.Received / (double)passed);
        var playsFor = (1 - at) * entry.Track.DurationMs / (_state?.Speed ?? 1);
        return arrivesIn < playsFor * 0.7; // the line will not be that even
    }

    // The current song when it is missing, and the next one too, so that it is here when its turn comes.
    private async Task AskAheadAsync(QueueEntry current)
    {
        var next = Queue.Entries.SkipWhile(e => e.Id != current.Id).Skip(1).FirstOrDefault();
        foreach (var id in _streams.Keys.Where(id => id != current.Id && id != next?.Id).ToList()) Drop(id);

        if (Settings is not { Streaming: true }) return;
        if (IsMissing && !_streams.ContainsKey(current.Id)) Ask(current.Id); // streaming has just been turned on
        if (next is null || _streams.ContainsKey(next.Id)) return;
        if (!await _player.HasAsync(next.Track) && !_over) Ask(next.Id);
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
                // Before the player lets go of the old one.
                if (_loaded != state.EntryId && _loaded is { } old && _streams.GetValueOrDefault(old) is
                    { Song.IsComplete: false })
                    Drop(old);
                if (_loaded != state.EntryId || IsMissing && entry is not null && Ready(entry.Id))
                    await LoadAsync(entry);
                if (_over || _again) continue;

                if (entry is not null) await AskAheadAsync(entry);
                if (_over || _again || entry is null || IsMissing) continue;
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
        var wasHere = _loaded == entry?.Id; // trying again, with what has come since
        _loaded = entry?.Id;
        _prepared = null;
        var missing = false;
        if (entry is null) _player.Unload();
        else if (await _player.LoadAsync(entry.Track) || await LoadFromHostAsync(entry))
            _player.Seek(HostPosition);
        else
        {
            if (!wasHere) _player.Unload();
            missing = true;
        }

        if (entry is not null)
        {
            if (missing) Ask(entry.Id);
            else _client.Send(new Have(entry.Id, true));
        }
        IsMissing = missing;
        Changed?.Invoke(); // another song has other details
    }

    private async Task<bool> LoadFromHostAsync(QueueEntry entry)
    {
        if (!Ready(entry.Id) || _streams.GetValueOrDefault(entry.Id) is not { Song: { } song } stream) return false;
        if (await _player.LoadAsync(entry.Track, song)) return true;

        // Not to be tried again with every part that comes.
        if (song.IsComplete) stream.Failed = true;
        else stream.WaitForAll = true;
        return false;
    }

    private async Task PrepareAsync(QueueEntry current)
    {
        var next = Queue.Entries.SkipWhile(e => e.Id != current.Id).Skip(1).FirstOrDefault();
        if (next?.Id == _prepared) return;

        _prepared = next?.Id;
        // Only a whole one: the engine reads ahead into what it lines up.
        var streamed = next is not null && _streams.GetValueOrDefault(next.Id)?.Song is { IsComplete: true } song
            ? song
            : null;
        await _player.PrepareNextAsync(next?.Track, TimeSpan.FromMilliseconds(Settings?.CrossfadeMs ?? 0), streamed);
    }

    private void OnAdvanced() => _post(() =>
    {
        if (_prepared is null) return;
        _left = (_loaded, _clock());
        _loaded = _prepared;
        _prepared = null;
        IsMissing = false;
        Changed?.Invoke();
    });

    private void Correct()
    {
        // Not while a song loads, and not while the host and this player are on different songs (a fade).
        if (_applying && !_again && _loaded != _state?.EntryId) return;
        if (_state is not { } state || IsMissing || _loaded != state.EntryId || state.Playing != _player.IsPlaying) return;

        var target = HostPosition;
        // Not past what has come of a song still arriving.
        if (_streams.GetValueOrDefault(state.EntryId ?? Guid.Empty)?.Song is { IsComplete: false } part &&
            Queue.Entries.FirstOrDefault(e => e.Id == state.EntryId) is { Track.DurationMs: > 0 } playing &&
            !part.CanStartAt(target.TotalMilliseconds / playing.Track.DurationMs)) return;
        if (Math.Abs((_player.Position - target).TotalMilliseconds) > DriftMs) _player.Seek(target);
    }

    private void End(RoomMessage? farewell)
    {
        if (_over) return;
        _over = true;
        _player.Advanced -= OnAdvanced;
        DropStreams();
        _arriving.Clear();
        foreach (var answer in _asked.Values) answer.TrySetResult(CommandError.NotAllowed);
        _asked.Clear();
        Ended?.Invoke(farewell);
    }

    /// <summary>Leaves the room. <see cref="Ended"/> is not raised for this.</summary>
    public async ValueTask DisposeAsync()
    {
        _over = true;
        _player.Advanced -= OnAdvanced;
        DropStreams();
        foreach (var answer in _asked.Values) answer.TrySetResult(CommandError.NotAllowed);
        _asked.Clear();
        await _client.DisposeAsync().ConfigureAwait(false);
    }
}