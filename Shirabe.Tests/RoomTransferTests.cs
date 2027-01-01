using System.Net;
using System.Security.Cryptography;

using Shirabe.Rooms;

using Xunit;

namespace Shirabe.Tests;

public sealed class RoomTransferTests
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private static Func<long, byte[], int> From(byte[] song) => (offset, buffer) =>
    {
        song.AsSpan((int)offset, buffer.Length).CopyTo(buffer);
        return buffer.Length;
    };

    // What a sender does, without a network.
    private static List<Chunk> Parts(byte[] song)
    {
        var sender = new SongSender();
        sender.Add(1, song.Length, From(song));
        var parts = new List<Chunk>();
        while (sender.Next() is Chunk part) parts.Add(part);
        return parts;
    }

    [Theory]
    [InlineData(1)]
    [InlineData(64 * 1024)]
    [InlineData(64 * 1024 + 1)]
    [InlineData(1_000_000)]
    public void ASongArrivesWhole_WhateverItsLength(int length)
    {
        var song = RandomNumberGenerator.GetBytes(length);
        var arriving = new ArrivingSong(length);

        foreach (var part in Parts(song))
        {
            var read = Assert.IsType<Chunk>(RoomMessage.Parse(part.ToBytes()));
            arriving.Add(read.Offset, read.Data);
        }

        Assert.True(arriving.IsComplete);
        var back = new MemoryStream();
        arriving.OpenRead().CopyTo(back);
        Assert.Equal(song, back.ToArray());
    }

    [Fact]
    public async Task TheEndIsReadableFirst_AndReadingAheadWaits()
    {
        var song = RandomNumberGenerator.GetBytes(1_000_000);
        var arriving = new ArrivingSong(song.Length);
        var parts = Parts(song);
        var stream = arriving.OpenRead();
        foreach (var part in parts.Take(2)) arriving.Add(part.Offset, part.Data); // the last 64 KiB

        var end = new byte[100];
        stream.Seek(-100, SeekOrigin.End);
        stream.ReadExactly(end);
        Assert.Equal(song[^100..], end);
        Assert.False(arriving.CanStartAt(0));

        stream.Position = 0;
        var start = Task.Run(() =>
        {
            var buffer = new byte[100];
            stream.ReadExactly(buffer);
            return buffer;
        }, Cancel);
        await Task.Delay(50, Cancel);
        Assert.False(start.IsCompleted);

        foreach (var part in parts.Skip(2).Take(10)) arriving.Add(part.Offset, part.Data);
        Assert.Equal(song[..100], await start.WaitAsync(TimeSpan.FromSeconds(5), Cancel));
        Assert.True(arriving.CanStartAt(0));
        Assert.False(arriving.CanStartAt(0.9));

        stream.Position = 900_000;
        var never = Task.Run(() => stream.ReadByte(), Cancel);
        await Task.Delay(50, Cancel);
        arriving.Cancel();
        await Assert.ThrowsAsync<IOException>(() => never.WaitAsync(TimeSpan.FromSeconds(5), Cancel));
    }

    [Fact]
    public void AReaderGivesUpOnASlowLine_AndKeepsWhatCame()
    {
        var song = RandomNumberGenerator.GetBytes(200_000);
        var arriving = new ArrivingSong(song.Length, TimeSpan.FromMilliseconds(50));
        foreach (var part in Parts(song).Take(3)) arriving.Add(part.Offset, part.Data); // the end, and 32 KiB
        var stream = arriving.OpenRead();

        stream.Position = 100_000;
        Assert.Throws<IOException>(() => stream.ReadByte());
        Assert.True(arriving.Starved);

        arriving.Cancel();
        stream.Position = 0;
        Assert.Equal(song[0], stream.ReadByte());
    }

    [Fact]
    public void PartsOutOfPlaceOrTooLargeAreRefused()
    {
        var arriving = new ArrivingSong(100);

        Assert.Throws<RoomProtocolException>(() => arriving.Add(1, new byte[99]));
        Assert.Throws<RoomProtocolException>(() => arriving.Add(0, new byte[101]));
        Assert.Throws<ArgumentOutOfRangeException>(() => new ArrivingSong(RoomLimits.MaxSongBytes + 1));
        Assert.Throws<RoomProtocolException>(() =>
            RoomMessage.Parse(new Offer(1, Guid.Empty, RoomLimits.MaxSongBytes + 1).ToBytes()));
        Assert.Throws<RoomProtocolException>(() =>
            RoomMessage.Parse(new Chunk(1, 0, new byte[64 * 1024]).ToBytes()));
    }

    [Fact]
    public void AFileThatCannotBeReadIsCancelled()
    {
        var sender = new SongSender();
        sender.Add(7, 100, (_, _) => throw new IOException("gone"));

        Assert.Equal(new Cancel(7), sender.Next());
        Assert.Null(sender.Next());
    }

    [Fact]
    public async Task SongsCrossTheRoomBothWays_AndOtherWordsGetThroughMeanwhile()
    {
        var down = RandomNumberGenerator.GetBytes(3_000_000);
        var up = RandomNumberGenerator.GetBytes(1_000_000);
        var atHost = new ArrivingSong(up.Length);
        var uploaded = new TaskCompletionSource();
        using var keys = new RoomKeys();
        await using var room = new RoomServer(keys);
        RoomPeer? peer = null;
        room.Joining += joining =>
        {
            peer = joining;
            joining.Admit(new Welcome(1, [], new RoomSettings(5, true, RoomPermission.Queue, 0)));
        };
        room.Received += (_, message) =>
        {
            if (message is not Chunk part) return;
            atHost.Add(part.Offset, part.Data);
            if (atHost.IsComplete) uploaded.TrySetResult();
        };
        room.Start();
        using var identity = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        await using var member = await RoomClient.ConnectAsync(
            new InviteLink(keys.Secret, keys.Hash, [new(IPAddress.Loopback, room.Port)]), identity, "Yuki", null, "1",
            TimeSpan.FromSeconds(10), Cancel);
        Assert.IsType<Welcome>(await member.Messages.ReadAsync(Cancel));

        peer!.Send(new Offer(1, Guid.NewGuid(), down.Length));
        peer.SendSong(1, down.Length, From(down));
        peer.Send(new Permission(1, RoomPermission.Queue)); // said after the song was started, heard long before it ends
        member.SendSong(2, up.Length, From(up));

        var atMember = new ArrivingSong(down.Length);
        long? heardAt = null;
        using var patience = CancellationTokenSource.CreateLinkedTokenSource(Cancel);
        patience.CancelAfter(TimeSpan.FromSeconds(30));
        while (!atMember.IsComplete)
        {
            var message = await member.Messages.ReadAsync(patience.Token);
            if (message is Chunk part) atMember.Add(part.Offset, part.Data);
            else if (message is Permission) heardAt = atMember.Received;
            if (message is Permission) break;
        }

        Assert.NotNull(heardAt);
        Assert.True(heardAt < down.Length / 2);
        await uploaded.Task.WaitAsync(TimeSpan.FromSeconds(30), Cancel);
    }
}