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
    private NetPeer? _host;
    private SecureChannel? _channel;

    private RoomClient()
    {
    }

    public ChannelReader<RoomMessage> Messages => _messages.Reader;

    /// <exception cref="TimeoutException">No address of the link turned out to be the room.</exception>
    public static async Task<RoomClient> ConnectAsync(InviteLink invite, ECDsa identity, string nickname,
        string? pictureHash, string appVersion, TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        var client = new RoomClient();
        try
        {
            client.Start(invite, identity, nickname, pictureHash, appVersion);
            await client._connected.Task.WaitAsync(timeout, cancellationToken).ConfigureAwait(false);
            return client;
        }
        catch
        {
            await client.DisposeAsync().ConfigureAwait(false);
            throw;
        }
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

        _link.Start(0, takeStrangers: false);
        foreach (var address in invite.Addresses)
            if (_link.Mux.LocalFor(address) is { } local)
                _link.Manager.Connect(local, RoomLink.Key);
    }

    public void Send(RoomMessage message)
    {
        if (_host is null || _channel is null) return;
        lock (_sending) _host.Send(_channel.Seal(message), DeliveryMethod.ReliableOrdered);
    }

    public async ValueTask DisposeAsync()
    {
        if (!_messages.Reader.Completion.IsCompleted) Send(new Leave());
        await _link.CloseAsync().ConfigureAwait(false);
        _messages.Writer.TryComplete();
        _channel?.Dispose();
    }
}