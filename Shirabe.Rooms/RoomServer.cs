using System.Net;

using LiteNetLib;

namespace Shirabe.Rooms;

/// <summary>One connection to a member, as the host sees it.</summary>
public sealed class RoomPeer
{
    private readonly RoomLink _link;
    private readonly NetPeer _peer;
    private readonly Lock _sending = new(); // frames must leave in the order they were sealed
    private readonly SongSender _songs = new();

    internal RoomPeer(RoomLink link, NetPeer peer)
    {
        _link = link;
        _peer = peer;
    }

    internal Handshake.Host? Handshake { get; set; }
    internal bool Closing { get; private set; }

    /// <summary>Who this is; set before <see cref="RoomServer.Joining"/>.</summary>
    public JoinRequest? Request { get; internal set; }

    /// <summary>False until the host has let them in; whatever they send before that ends the connection.</summary>
    public bool Admitted { get; private set; }

    public void Admit(Welcome welcome)
    {
        Admitted = true;
        Send(welcome);
    }

    public void Send(RoomMessage message)
    {
        if (Handshake is not { } handshake || Closing) return;
        lock (_sending) _peer.Send(handshake.Channel.Seal(message), DeliveryMethod.ReliableOrdered);
    }

    /// <summary>Sends a song's parts after an <see cref="Offer"/> of it, as fast as the connection takes them.</summary>
    /// <param name="read">Fills the buffer from that place in the song; how much it filled. Called on a network thread.</param>
    public void SendSong(int transfer, long length, Func<long, byte[], int> read) => _songs.Add(transfer, length, read);

    public void StopSong(int transfer) => _songs.Cancel(transfer);

    internal void Feed()
    {
        if (!Closing) RoomLink.Feed(_peer, _songs, Send);
    }

    /// <summary>Says why (<see cref="Refused"/>, <see cref="Kick"/>, <see cref="Closed"/>) and disconnects.</summary>
    public void Close(RoomMessage farewell)
    {
        Send(farewell);
        Drop();
    }

    internal void SendPlain(byte[] frame) => _peer.Send(frame, DeliveryMethod.ReliableOrdered);

    internal void Drop()
    {
        if (Closing) return;
        Closing = true;
        _link.CloseSoon(_peer);
    }
}

/// <summary>
/// The host's side of the network: takes connections, runs the handshake, and passes on what admitted members say.
/// Whether to admit is the caller's decision. The events come one at a time, on a network thread.
/// </summary>
public sealed class RoomServer(RoomKeys room) : IAsyncDisposable
{
    // Room for every member to try all the link's addresses, and no room for a flood.
    private const int MaxConnections = RoomLimits.MaxMembers * (InviteLink.MaxAddresses + 1) * 2;

    private static readonly TimeSpan HandshakeTime = TimeSpan.FromSeconds(10);

    private readonly RoomLink _link = new();
    private readonly CancellationTokenSource _closing = new();

    /// <summary>A connection proved it has the link: answer with <see cref="RoomPeer.Admit"/> or Close.</summary>
    public event Action<RoomPeer>? Joining;

    public event Action<RoomPeer, RoomMessage>? Received;

    /// <summary>A connection that had reached <see cref="Joining"/> is gone.</summary>
    public event Action<RoomPeer>? Left;

    public int Port => _link.Port;

    // A router forgets an opening that stays silent.
    private static readonly TimeSpan KeepOpenEvery = TimeSpan.FromSeconds(20);

    /// <summary>
    /// This room's address as the internet sees it, by the first STUN server to answer; null when none does. The
    /// router is then kept open for it until the room closes. Call after <see cref="Start"/>.
    /// </summary>
    public async Task<IPEndPoint?> FindPublicAddressAsync(IReadOnlyList<string> stunServers)
    {
        var (server, seen) = await Stun.FindAsync(_link.Mux, stunServers).ConfigureAwait(false);
        if (server is not null) KeepOpen(server);
        return seen;
    }

    /// <summary>
    /// Lists these addresses in the DHT for whoever has the link, and opens the router towards members who list
    /// theirs, until the room closes. Call after <see cref="Start"/>, once.
    /// </summary>
    /// <param name="secret">The invite's.</param>
    public Task AdvertiseAsync(byte[] secret, IReadOnlyList<IPEndPoint> addresses, IReadOnlyList<string> dhtNodes) =>
        Rendezvous.HostAsync(_link.Mux, new Dht(_link.Mux, secret, dhtNodes), addresses, _closing.Token);

    private void KeepOpen(IPEndPoint server) => _link.After(KeepOpenEvery, () =>
    {
        _ = _link.Mux.StunAsync(server, TimeSpan.FromSeconds(2));
        KeepOpen(server);
    });

    /// <param name="port">0 for a random one.</param>
    /// <exception cref="IOException">The port is taken.</exception>
    public void Start(int port = 0)
    {
        _link.Events.ConnectionRequestEvent += request =>
        {
            if (_link.Manager.ConnectedPeersCount < MaxConnections) request.AcceptIfKey(RoomLink.Key);
            else request.Reject();
        };
        _link.Events.PeerConnectedEvent += peer =>
        {
            var member = new RoomPeer(_link, peer);
            peer.Tag = member;
            _link.After(HandshakeTime, () =>
            {
                if (member.Request is null) member.Drop();
            });
        };
        _link.Events.NetworkReceiveEvent += (peer, reader, _, _) =>
        {
            if (peer.Tag is RoomPeer { Closing: false } member) Handle(member, reader.GetRemainingBytes());
        };
        _link.Events.PeerDisconnectedEvent += (peer, _) =>
        {
            if (peer.Tag is RoomPeer { Request: not null } member) Left?.Invoke(member);
        };
        var connected = new List<LiteNetPeer>();
        _link.Turned += () =>
        {
            _link.Manager.GetConnectedPeers(connected);
            foreach (var peer in connected)
                if (peer.Tag is RoomPeer { Admitted: true } member)
                    member.Feed();
        };
        _link.Start(port, takeStrangers: true);
    }

    private void Handle(RoomPeer member, byte[] frame)
    {
        try
        {
            if (member.Handshake is null)
            {
                member.Handshake = Handshake.Host.Accept(room, frame);
                member.SendPlain(member.Handshake.Reply);
            }
            else if (member.Request is null)
            {
                member.Request = member.Handshake.ReadJoin(frame);
                Joining?.Invoke(member);
            }
            else
            {
                var message = member.Handshake.Channel.Open(frame);
                if (message is Leave) member.Drop();
                else if (member.Admitted) Received?.Invoke(member, message);
                else member.Drop();
            }
        }
        catch (RoomProtocolException)
        {
            member.Drop();
        }
    }

    /// <summary>Closes the room: members are told, then the port.</summary>
    public async ValueTask DisposeAsync()
    {
        await _closing.CancelAsync().ConfigureAwait(false);
        var peers = new List<LiteNetPeer>();
        _link.Manager.GetConnectedPeers(peers);
        foreach (var peer in peers)
            if (peer.Tag is RoomPeer member)
                member.Close(new Closed());
        await _link.CloseAsync().ConfigureAwait(false);
    }
}