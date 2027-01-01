using Hibiki.Audio;
using Hibiki.Audio.FFmpeg;

using Shirabe.Audio;
using Shirabe.Client.Services;
using Shirabe.Rooms;

using Xunit;

namespace Shirabe.Tests;

public sealed class RoomCompressionTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"shirabe-opus-{Guid.NewGuid():N}.wav");

    public void Dispose() => File.Delete(_path);

    [Fact]
    public async Task ALosslessFile_BecomesAShortOggOpus_ThatPlaysAsLong()
    {
        TestAudio.WriteWav(_path, 3);
        var file = RoomHostPlayer.FileOf(new Uri(_path).AbsoluteUri)!;

        var smaller = await RoomSongs.SmallerAsync(file, 3000, OpusCompressor.Compress);

        Assert.NotNull(smaller);
        Assert.True(smaller.Compressed);
        Assert.True(smaller.Length < file.Length);
        var bytes = new byte[smaller.Length];
        Assert.Equal(bytes.Length, smaller.Read(0, bytes));
        Assert.Equal("OggS"u8.ToArray(), bytes[..4]);
        using var decoder = FFmpegDecoderBackend.Create()
            .Open(AudioSource.FromStream(new MemoryStream(bytes)), new AudioFormat(48000, 2), TestContext.Current.CancellationToken);
        Assert.InRange(decoder.Length!.Value / 48000.0, 2.9, 3.1);
    }

    [Fact]
    public async Task ALossyOrBrokenFile_IsSentAsItIs()
    {
        var file = new HostSong(100_000, (_, buffer) => buffer.Length);

        // 100 kB over 3 s is about 270 kbit/s: nothing is to be gained, so it is not even read.
        Assert.Null(await RoomSongs.SmallerAsync(file, 3000, (_, _) => throw new InvalidOperationException()));
        Assert.Null(await RoomSongs.SmallerAsync(file, 1000, OpusCompressor.Compress)); // not audio
    }
}