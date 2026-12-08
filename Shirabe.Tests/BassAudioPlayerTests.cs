using System.Reflection;

using ManagedBass;

using Shirabe.Audio;
using Shirabe.Core.Media;
using Shirabe.Core.Playback;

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
public class BassAudioPlayerTests : IDisposable
{
    private readonly List<string> _files = [];

    public void Dispose()
    {
        foreach (var file in _files) File.Delete(file);
    }

    [Fact]
    public async Task Load_reports_the_duration_and_waits_paused_at_the_start()
    {
        using var player = CreatePlayer();

        await player.LoadAsync(new LocalFileSource(WriteWav(seconds: 1)), TestContext.Current.CancellationToken);

        Assert.Equal(PlaybackState.Paused, player.State);
        Assert.Equal(1.0, player.Duration!.Value.TotalSeconds, precision: 2);
        Assert.Equal(TimeSpan.Zero, player.Position);
    }

    [Fact]
    public async Task Seek_moves_the_position_exactly()
    {
        using var player = CreatePlayer();
        await player.LoadAsync(new LocalFileSource(WriteWav(seconds: 1)), TestContext.Current.CancellationToken);

        player.Seek(TimeSpan.FromSeconds(0.5));

        Assert.Equal(0.5, player.Position.TotalSeconds, precision: 2);
    }

    // The length shows whether the file was scanned: guessed from the first frame's bitrate it comes out near 29 s,
    // and seeks in such a file land as far off.
    [Fact]
    public async Task A_variable_bitrate_mp3_is_scanned_so_that_seeks_land_where_they_say()
    {
        var path = Path.ChangeExtension(Path.GetTempFileName(), ".mp3");
        _files.Add(path);
        using (var file = File.Create(path))
        {
            // 100 silent MPEG-1 Layer III frames at 32 kbit/s, then 100 at 320 kbit/s (44.1 kHz stereo, no Xing header).
            foreach (var (bitrateByte, length) in new (byte, int)[] { (0x10, 104), (0xE0, 1044) })
            {
                var frame = new byte[length];
                (frame[0], frame[1], frame[2]) = (0xFF, 0xFB, bitrateByte);
                for (var i = 0; i < 100; i++) file.Write(frame);
            }
        }

        using var player = CreatePlayer();
        await player.LoadAsync(new LocalFileSource(path), TestContext.Current.CancellationToken);

        Assert.Equal(200 * 1152 / 44100.0, player.Duration!.Value.TotalSeconds, precision: 1);
    }

    [Fact]
    public async Task Play_advances_the_position_and_Pause_holds_it()
    {
        using var player = CreatePlayer();
        await player.LoadAsync(new LocalFileSource(WriteWav(seconds: 3)), TestContext.Current.CancellationToken);

        player.Play();
        await Task.Delay(500, TestContext.Current.CancellationToken);
        var playing = player.Position.TotalSeconds;
        player.Pause();
        await Task.Delay(100, TestContext.Current.CancellationToken); // BASS applies a pause at its next update period
        var paused = player.Position;
        await Task.Delay(200, TestContext.Current.CancellationToken);

        Assert.InRange(playing, 0.3, 0.8);
        Assert.Equal(PlaybackState.Paused, player.State);
        Assert.Equal(paused, player.Position);
    }

    [Fact]
    public async Task Stop_rewinds_to_the_start()
    {
        using var player = CreatePlayer();
        await player.LoadAsync(new LocalFileSource(WriteWav(seconds: 2)), TestContext.Current.CancellationToken);
        player.Seek(TimeSpan.FromSeconds(1));
        player.Play();

        player.Stop();

        Assert.Equal(PlaybackState.Stopped, player.State);
        Assert.Equal(TimeSpan.Zero, player.Position);
    }

    [Fact]
    public async Task Ended_is_raised_when_the_media_finishes()
    {
        using var player = CreatePlayer();
        var ended = new TaskCompletionSource();
        player.Ended += (_, _) => ended.TrySetResult();
        await player.LoadAsync(new LocalFileSource(WriteWav(seconds: 0.3)), TestContext.Current.CancellationToken);

        player.Play();
        await ended.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        Assert.Equal(PlaybackState.Stopped, player.State);
    }

    [Fact]
    public async Task Load_throws_for_data_that_is_not_audio()
    {
        using var player = CreatePlayer();
        var path = NewTempPath(".mp3");
        await File.WriteAllTextAsync(path, "this is not audio", TestContext.Current.CancellationToken);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            player.LoadAsync(new LocalFileSource(path), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Speed_moves_through_the_source_faster_and_stays_for_the_next_one()
    {
        using var player = CreatePlayer();
        player.Speed = 2;
        await player.LoadAsync(new LocalFileSource(WriteWav(seconds: 4)), TestContext.Current.CancellationToken);

        player.Play();
        await Task.Delay(600, TestContext.Current.CancellationToken);

        Assert.InRange(player.Position.TotalSeconds, 0.8, 1.7); // about 1.2 s of the source in 0.6 s
        Assert.Equal(4.0, player.Duration!.Value.TotalSeconds, precision: 2); // in the source's own time
    }

    [Fact]
    public async Task The_source_and_output_can_be_described_and_an_unknown_device_falls_back_to_the_default()
    {
        using var player = CreatePlayer();
        Assert.Null(player.GetSource());
        await player.LoadAsync(new LocalFileSource(WriteWav(seconds: 1)), TestContext.Current.CancellationToken);
        player.Gain = 2;

        var source = player.GetSource()!;
        Assert.Equal("WAV", source.Format);
        Assert.True(source.SampleRate > 0 && source.Channels > 0 && source.BitDepth > 0);
        Assert.False(player.UseDevice("no such device"));
        Assert.True(player.UseDevice(""));
        Assert.NotNull(player.GetOutput());
        Assert.DoesNotContain(player.GetDevices(), device => device.Id.Length == 0 || device.Name == "No sound");
    }

    [Fact]
    public async Task Keeping_the_pitch_can_be_switched_while_playing_without_losing_the_place()
    {
        using var player = CreateEffectsPlayer();
        player.Speed = 2;
        await player.LoadAsync(new LocalFileSource(WriteWav(seconds: 8)), TestContext.Current.CancellationToken);
        player.Play();
        player.Seek(TimeSpan.FromSeconds(2));

        foreach (var keep in new[] { true, false, true })
        {
            var before = player.Position.TotalSeconds;
            player.KeepPitch = keep;

            Assert.Equal(PlaybackState.Playing, player.State);
            Assert.InRange(player.Position.TotalSeconds, before - 0.1, before + 0.5);
            await Task.Delay(400, TestContext.Current.CancellationToken);
            Assert.InRange(player.Position.TotalSeconds - before, 0.4, 1.4); // twice as fast either way
            Assert.Equal(8.0, player.Duration!.Value.TotalSeconds, precision: 1);
            Assert.Equal("WAV", player.GetSource()!.Format); // the file, not the processing stage
        }
    }

    [Fact]
    public async Task A_paused_song_stays_paused_where_it_is_when_keep_pitch_changes()
    {
        using var player = CreateEffectsPlayer();
        await player.LoadAsync(new LocalFileSource(WriteWav(seconds: 4)), TestContext.Current.CancellationToken);
        player.Seek(TimeSpan.FromSeconds(1.5));

        player.KeepPitch = true;

        Assert.Equal(PlaybackState.Paused, player.State);
        Assert.Equal(1.5, player.Position.TotalSeconds, precision: 1);
    }

    [Fact]
    public async Task Ended_is_raised_with_keep_pitch_and_every_effect_on()
    {
        using var player = CreateEffectsPlayer();
        var ended = new TaskCompletionSource();
        player.Ended += (_, _) => ended.TrySetResult();
        player.KeepPitch = true;
        player.Speed = 1.5;
        player.Reverb = true;
        player.Equalizer = ParametricEq.FromGains([6, 0, 0, 0, 0, -6, 0, 0, 0, 6]); // 16 kHz is above this file's range
        await player.LoadAsync(new LocalFileSource(WriteWav(seconds: 0.5)), TestContext.Current.CancellationToken);

        player.Play();
        player.Reverb = false;
        player.Equalizer = [];
        player.Reverb = true;
        await ended.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        Assert.Equal(PlaybackState.Stopped, player.State);
    }

    [Fact]
    public async Task The_file_is_closed_after_keep_pitch_made_the_stream_again()
    {
        using var player = CreateEffectsPlayer();
        var path = WriteWav(seconds: 1);
        await player.LoadAsync(new LocalFileSource(path), TestContext.Current.CancellationToken);
        player.KeepPitch = true;
        player.KeepPitch = false;

        player.Release();

        using var exclusive = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
    }

    [Fact]
    public async Task A_sound_effect_leaves_the_loaded_media_alone()
    {
        using var player = CreatePlayer();
        await player.LoadAsync(new LocalFileSource(WriteWav(seconds: 1)), TestContext.Current.CancellationToken);
        var changes = 0;
        player.StateChanged += (_, _) => changes++;
        var effect = await File.ReadAllBytesAsync(WriteWav(seconds: 0.1), TestContext.Current.CancellationToken);

        player.PlayEffect(effect);
        Assert.True(player.UseDevice(""));
        player.PlayEffect(effect);

        Assert.Equal(PlaybackState.Paused, player.State);
        Assert.Equal(TimeSpan.Zero, player.Position);
        Assert.Equal(0, changes);
    }

    [Fact]
    public void A_sound_effect_that_cannot_be_played_is_left_out_without_an_error()
    {
        var player = CreatePlayer();

        player.PlayEffect([1, 2, 3]);
        player.PlayEffect([]);
        player.Dispose();
        player.PlayEffect(File.ReadAllBytes(WriteWav(seconds: 0.1)));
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

    // BASS_FX's own filters, measured on a tone and compared with the curve the app draws.
    [Theory]
    [InlineData(EqualizerFilter.Peak, 1.4, 1400)]
    [InlineData(EqualizerFilter.LowShelf, 2.5, 700)]
    [InlineData(EqualizerFilter.LowShelf, 0.4, 1500)]
    [InlineData(EqualizerFilter.HighShelf, 2.5, 1400)]
    public async Task The_equaliser_changes_a_tone_as_much_as_its_curve_says(EqualizerFilter type, double q, int tone)
    {
        using var player = CreateEffectsPlayer();
        const double amplitude = 0.1;
        var path = NewTempPath(".wav");
        WriteTone(path, tone, amplitude);
        EqualizerBand[] bands = [new(type, 1000, 12, q)];
        player.Equalizer = bands;
        player.EqualizerPreamp = -2;
        await player.LoadAsync(new LocalFileSource(path), TestContext.Current.CancellationToken);
        var handle = (int)typeof(BassAudioPlayer)
            .GetField("_handle", BindingFlags.NonPublic | BindingFlags.Instance)!
            .GetValue(player)!;

        player.Play();
        var samples = new float[4096];
        var level = 0f;
        while (player.State == PlaybackState.Playing && player.Position.TotalSeconds < 0.8)
        {
            var settled = player.Position.TotalSeconds > 0.3; // past the filter's start
            var bytes = Bass.ChannelGetData(handle, samples,
                (int)DataFlags.Float | samples.Length * sizeof(float));
            if (settled && bytes > 0) level = Math.Max(level, samples.Take(bytes / sizeof(float)).Max(Math.Abs));
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }

        var expected = ParametricEq.ResponseDb(bands, tone, 44100) - ParametricEq.PeakDb(bands, 44100) - 2;
        Assert.Equal(expected, 20 * Math.Log10(level / amplitude), tolerance: 0.2);
    }

    private static void WriteTone(string path, int frequency, double amplitude)
    {
        const int rate = 44100, frames = rate * 2;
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
            var sample = (short)Math.Round(amplitude * 32768 * Math.Sin(2 * Math.PI * frequency * frame / rate));
            writer.Write(sample);
            writer.Write(sample);
        }
    }

    internal static void WriteNoiseBurst(string path)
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

    private static BassAudioPlayer CreateEffectsPlayer()
    {
        var player = CreatePlayer();
        if (player.SupportsEffects) return player;

        player.Dispose();
        Assert.Skip("The BASS_FX native library is missing, see native/README.md.");
        return null!;
    }

    private static BassAudioPlayer CreatePlayer()
    {
        Assert.SkipUnless(IsBassAvailable(), "The BASS native library is missing, see native/README.md.");
        return new BassAudioPlayer(device: 0);
    }

    private static bool IsBassAvailable()
    {
        try
        {
            _ = Bass.Version;
            return true;
        }
        catch (DllNotFoundException)
        {
            return false;
        }
    }

    private string NewTempPath(string extension)
    {
        var path = Path.Combine(Path.GetTempPath(), $"shirabe-{Guid.NewGuid():N}{extension}");
        _files.Add(path);
        return path;
    }

    private string WriteWav(double seconds)
    {
        var path = NewTempPath(".wav");
        TestAudio.WriteWav(path, seconds);
        return path;
    }
}