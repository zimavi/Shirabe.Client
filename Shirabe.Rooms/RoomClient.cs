using System.Net;
using System.Security.Cryptography;
using System.Threading.Channels;

using LiteNetLib;

namespace Shirabe.Rooms;

/// <summary>
/// The member's side: tries every address of the link at once and keeps the first that proves to be the room. The
/// host's messages, <see cref="Welcome"/> or <see cref="Refused"/> first, are read from <see cref="Messages"/>,
/// which ends when the connection does.
/// </summary>
public sealed class RoomClient : IAsyncDisposable
{
    private readonly RoomLink _link = new();
    private readonly Channel<RoomMessage> _messages = Channel.CreateUnbounded<RoomMessage>();
    private readonly TaskCompletionSource _connected = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Lock _sending = new(); // frames must leave in the order they were sealed
    private readonly SongSender _songs = new();
    private NetPeer? _host;
    private SecureChannel? _channel;

    private RoomClient()
    {
    }

    public ChannelReader<RoomMessage> Messages => _messages.Reader;

    /// <param name="internet">Also look for the host through these; null: the link's addresses only.</param>
    /// <exception cref="TimeoutException">No address of the link turned out to be the room.</exception>
    public static async Task<RoomClient> ConnectAsync(InviteLink invite, ECDsa identity, string nickname,
        string? pictureHash, string appVersion, TimeSpan timeout, CancellationToken cancellationToken = default,
        InternetLookup? internet = null)
    {
        var client = new RoomClient();
        try
        {
            client.Start(invite, identity, nickname, pictureHash, appVersion);
            using var looking = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            var search = internet is null ? Task.CompletedTask : client.SearchAsync(invite, internet, looking.Token);
            try
            {
                await client._connected.Task.WaitAsync(timeout, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                await looking.CancelAsync().ConfigureAwait(false);
                await search.ConfigureAwait(false);
            }

            return client;
        }
        catch
        {
            await client.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    // Says in the DHT where this member is, and dials whatever the host lists there.
    private async Task SearchAsync(InviteLink invite, InternetLookup internet, CancellationToken stop)
    {
        var (_, seen) = await Stun.FindAsync(_link.Mux, internet.Stun).ConfigureAwait(false);
        var own = RoomAddresses.Pick(RoomAddresses.Local(), _link.Mux.Port, RoomAddresses.MaxListed);
        var dht = new Dht(_link.Mux, invite.Secret, internet.Dht);
        await Rendezvous.MemberAsync(dht, RoomAddresses.WithPublic(seen, own, RoomAddresses.MaxListed), Dial, stop)
            .ConfigureAwait(false);
    }

    private void Dial(IPEndPoint address)
    {
        if (!_connected.Task.IsCompleted && _link.Mux.LocalFor(address) is { } local)
            _link.Manager.Connect(local, RoomLink.Key);
    }

    private void Start(InviteLink invite, ECDsa identity, string nickname, string? pictureHash, string appVersion)
    {
        var tries = new Dictionary<NetPeer, Handshake.Member>();
        _link.Events.PeerConnectedEvent += peer =>
        {
            if (_host is not null)
            {
                peer.Disconnect();
                return;
            }

            var attempt = tries[peer] = new Handshake.Member(invite);
            peer.Send(attempt.Hello(), DeliveryMethod.ReliableOrdered);
        };
        _link.Events.NetworkReceiveEvent += (peer, reader, _, _) =>
        {
            var frame = reader.GetRemainingBytes();
            try
            {
                if (peer == _host)
                {
                    var message = _channel!.Open(frame);
                    _messages.Writer.TryWrite(message);
                    if (message is Refused or Kick or Closed) _messages.Writer.TryComplete();
                }
                else if (_host is null && tries.TryGetValue(peer, out var attempt))
                {
                    var (channel, join) = attempt.Answer(frame, identity, nickname, pictureHash, appVersion);
                    _channel = channel;
                    _host = peer;
                    peer.Send(join, DeliveryMethod.ReliableOrdered);
                    foreach (var other in tries.Keys.Where(other => other != peer)) other.Disconnect();
                    _connected.TrySetResult();
                }
            }
            catch (RoomProtocolException)
            {
                peer.Disconnect(); // some other room at that address, or a broken host
            }
        };
        _link.Events.PeerDisconnectedEvent += (peer, _) =>
        {
            if (peer == _host) _messages.Writer.TryComplete();
            if (tries.Remove(peer, out var attempt)) attempt.Dispose();
        };

        // Dialling must go on while the host learns of this member and opens its router: half a minute, not 5 seconds.
        _link.Manager.MaxConnectAttempts = 60;
        _link.Turned += () =>
        {
            if (_host is { } host) RoomLink.Feed(host, _songs, Send);
        };
        _link.Start(0, takeStrangers: false);
        foreach (var address in invite.Addresses) Dial(address);
    }

    public void Send(RoomMessage message)
    {
        if (_host is null || _channel is null) return;
        lock (_sending) _host.Send(_channel.Seal(message), DeliveryMethod.ReliableOrdered);
    }

    /// <inheritdoc cref="RoomPeer.SendSong"/>
    public void SendSong(int transfer, long length, Func<long, byte[], int> read) => _songs.Add(transfer, length, read);

    public void StopSong(int transfer) => _songs.Cancel(transfer);

    public async ValueTask DisposeAsync()
    {
        if (!_messages.Reader.Completion.IsCompleted) Send(new Leave());
        await _link.CloseAsync().ConfigureAwait(false);
        _messages.Writer.TryComplete();
        _channel?.Dispose();
    }
}