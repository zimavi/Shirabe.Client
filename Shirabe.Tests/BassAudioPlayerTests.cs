using System.Reflection;

using ManagedBass;

using Shirabe.Audio;
using Shirabe.Core.Media;

using Xunit;

using PlaybackState = Shirabe.Core.Playback.PlaybackState;

namespace Shirabe.Tests;

/// <summary>
/// Runs the real BASS engine on its "no sound" device, so nothing is audible. Skipped when the
/// native library has not been downloaded, see native/README.md.
/// </summary>
// BASS has process-wide state (one Init/Free per process), so every test class that uses it runs in this collection,
// i.e. never in parallel with another one.
[Collection("BASS")]
public class BassAudioPlayerTests : AudioPlayerContractTests<BassAudioPlayer>
{
    protected override BassAudioPlayer CreatePlayer() => TestEngines.Bass();

    protected override BassAudioPlayer CreateEffectsPlayer()
    {
        var player = CreatePlayer();
        if (player.SupportsEffects) return player;

        player.Dispose();
        Assert.Skip("The BASS_FX native library is missing, see native/README.md.");
        return null!;
    }

    // Attaching the effect without an error says nothing about hearing it, so this reads what BASS renders.
    [Fact]
    public async Task Reverb_leaves_an_echo_loud_enough_to_hear_after_the_sound_stops()
    {
        using var player = CreateEffectsPlayer();
        const double burst = 0.49; // peak of the noise below: 0.2 s of it after half a second of silence
        var path = NewTempPath(".wav");
        WriteNoiseBurst(path);
        player.Reverb = true;
        await player.LoadAsync(new LocalFileSource(path), TestContext.Current.CancellationToken);
        // The player does not hand out its BASS handle, and nothing else can read the processed samples.
        var handle = (int)typeof(BassAudioPlayer)
            .GetField("_handle", BindingFlags.NonPublic | BindingFlags.Instance)!
            .GetValue(player)!;

        player.Play();
        var samples = new float[2048];
        var echo = 0f;
        while (player.State == PlaybackState.Playing && player.Position.TotalSeconds < 1.4)
        {
            var inTail = player.Position.TotalSeconds > 0.85;
            var bytes = Bass.ChannelGetData(handle, samples,
                (int)DataFlags.Float | samples.Length * sizeof(float));
            if (inTail && bytes > 0) echo = Math.Max(echo, samples.Take(bytes / sizeof(float)).Max(Math.Abs));
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }

        Assert.InRange(echo / burst, 0.2, 1);
    }

    private static void WriteNoiseBurst(string path)
    {
        const int rate = 44100, frames = rate * 2;
        var random = new Random(1);
        using var writer = new BinaryWriter(File.Create(path));
        writer.Write("RIFF"u8);
        writer.Write(36 + frames * 4);
        writer.Write("WAVEfmt "u8);
        writer.Write(16);
        writer.Write((short)1); // PCM
        writer.Write((short)2); // stereo
        writer.Write(rate);
        writer.Write(rate * 4);
        writer.Write((short)4);
        writer.Write((short)16);
        writer.Write("data"u8);
        writer.Write(frames * 4);
        for (var frame = 0; frame < frames; frame++)
        {
            var sample = frame >= rate / 2 && frame < rate * 7 / 10 ? (short)random.Next(-16000, 16000) : (short)0;
            writer.Write(sample);
            writer.Write(sample);
        }
    }
}