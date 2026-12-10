using Shirabe.Audio;
using Shirabe.Core.Media;
using Shirabe.Core.Playback;

using Xunit;

using PlaybackState = Shirabe.Core.Playback.PlaybackState;

namespace Shirabe.Tests;

/// <summary>
/// The real Hibiki engine, FFmpeg and time stretcher on an output with no hardware, so nothing is audible.
/// </summary>
public class HibikiAudioPlayerTests : IDisposable
{
    private readonly List<string> _files = [];
    private readonly List<SilentOutput> _outputs = [];

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        foreach (var file in _files) File.Delete(file);
    }

    [Fact]
    public async Task Load_waits_paused_at_the_start_and_Seek_moves_exactly()
    {
        using var player = CreatePlayer();

        await player.LoadAsync(new LocalFileSource(WriteWav(seconds: 1)), Token);

        Assert.Equal(PlaybackState.Paused, player.State);
        Assert.Equal(1.0, player.Duration!.Value.TotalSeconds, precision: 2);
        Assert.Equal(TimeSpan.Zero, player.Position);
        player.Seek(TimeSpan.FromSeconds(0.5));
        Assert.Equal(0.5, player.Position.TotalSeconds, precision: 2);
    }

    [Fact]
    public async Task Play_advances_Pause_holds_and_Stop_rewinds()
    {
        using var player = CreatePlayer();
        await player.LoadAsync(new LocalFileSource(WriteWav(seconds: 3)), Token);

        player.Play();
        await Task.Delay(500, Token);
        var playing = player.Position.TotalSeconds;
        player.Pause();
        await Task.Delay(100, Token);
        var paused = player.Position;
        await Task.Delay(200, Token);

        Assert.InRange(playing, 0.2, 0.8);
        Assert.Equal(PlaybackState.Paused, player.State);
        Assert.Equal(paused, player.Position);
        player.Stop();
        Assert.Equal(PlaybackState.Stopped, player.State);
        Assert.Equal(TimeSpan.Zero, player.Position);
    }

    [Fact]
    public async Task Ended_is_raised_with_every_effect_on_and_Play_then_starts_over()
    {
        using var player = CreatePlayer();
        var ended = new TaskCompletionSource();
        player.Ended += (_, _) => ended.TrySetResult();
        player.KeepPitch = true;
        player.Speed = 1.5;
        player.Reverb = true;
        player.Equalizer = ParametricEq.FromGains([6, 0, 0, 0, 0, -6, 0, 0, 0, 6]);
        await player.LoadAsync(new LocalFileSource(WriteWav(seconds: 0.5)), Token);

        player.Play();
        player.Reverb = false;
        player.Equalizer = [new(EqualizerFilter.HighShelf, 4000, 3, 0.7)];
        player.EqualizerPreamp = -3;
        player.Equalizer = [];
        player.EqualizerPreamp = 0;
        player.Reverb = true;
        await ended.Task.WaitAsync(TimeSpan.FromSeconds(5), Token);

        Assert.Equal(PlaybackState.Stopped, player.State);
        player.Play();
        Assert.Equal(PlaybackState.Playing, player.State);
        Assert.InRange(player.Position.TotalSeconds, 0, 0.2);
    }

    [Fact]
    public async Task Speed_stays_for_the_next_source_and_time_stays_the_sources_own()
    {
        using var player = CreatePlayer();
        player.Speed = 2;
        player.KeepPitch = true;
        await player.LoadAsync(new LocalFileSource(WriteWav(seconds: 4)), Token);

        player.Play();
        await Task.Delay(600, Token);

        Assert.InRange(player.Position.TotalSeconds, 0.7, 1.7);
        Assert.Equal(4.0, player.Duration!.Value.TotalSeconds, precision: 2);
    }

    [Fact]
    public async Task Load_throws_for_data_that_is_not_audio()
    {
        using var player = CreatePlayer();
        var path = NewTempPath(".mp3");
        await File.WriteAllTextAsync(path, "this is not audio", Token);

        await Assert.ThrowsAsync<InvalidOperationException>(() => player.LoadAsync(new LocalFileSource(path), Token));

        Assert.Equal(PlaybackState.Stopped, player.State);
        using var exclusive = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
    }

    [Fact]
    public async Task Release_closes_the_file()
    {
        using var player = CreatePlayer();
        var path = WriteWav(seconds: 2);
        await player.LoadAsync(new LocalFileSource(path), Token);
        player.Play();

        player.Release();

        Assert.Equal(PlaybackState.Stopped, player.State);
        Assert.Null(player.Duration);
        using var exclusive = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
    }

    [Fact]
    public async Task The_next_source_is_faded_into_and_can_be_taken_back_which_closes_its_file()
    {
        using var player = CreatePlayer();
        var advanced = new TaskCompletionSource<IMediaSource>();
        var ended = 0;
        player.Advanced += (_, source) => advanced.TrySetResult(source);
        player.Ended += (_, _) => ended++;
        var path = WriteWav(seconds: 2);
        var next = new LocalFileSource(path);
        await player.LoadAsync(new LocalFileSource(WriteWav(seconds: 2)), Token);

        await player.SetNextAsync(next, TimeSpan.FromSeconds(0.5), cancellationToken: Token);
        await player.SetNextAsync(null, cancellationToken: Token);
        using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
        }

        await player.SetNextAsync(next, TimeSpan.FromSeconds(0.5), 0.5f, Token);
        player.Play();

        Assert.Same(next, await advanced.Task.WaitAsync(TimeSpan.FromSeconds(10), Token));
        Assert.InRange(player.Position.TotalSeconds, 0, 0.4); // the new song's time, from the start of the fade
        Assert.Equal(PlaybackState.Playing, player.State);
        Assert.Equal(0.5f, player.Gain);
        Assert.Equal(0, ended);
    }

    [Fact]
    public async Task The_next_source_follows_on_without_a_fade_or_an_end_when_the_crossfade_is_zero()
    {
        using var player = CreatePlayer();
        var advanced = new TaskCompletionSource<IMediaSource>();
        var ended = 0;
        player.Advanced += (_, source) => advanced.TrySetResult(source);
        player.Ended += (_, _) => ended++;
        var next = new LocalFileSource(WriteWav(seconds: 1));
        await player.LoadAsync(new LocalFileSource(WriteWav(seconds: 1)), Token);

        await player.SetNextAsync(next, cancellationToken: Token);
        player.Play();

        Assert.Same(next, await advanced.Task.WaitAsync(TimeSpan.FromSeconds(10), Token));
        Assert.Equal(0, ended);
        Assert.Equal(PlaybackState.Playing, player.State);
    }

    [Fact]
    public async Task A_gain_set_before_loading_applies_from_the_first_sample()
    {
        using var player = CreatePlayer();
        player.Gain = 0;
        await player.LoadAsync(new LocalFileSource(WriteWav(seconds: 1)), Token);

        player.Play();
        await Task.Delay(300, Token);
        player.Pause();

        Assert.Equal(0, _outputs[0].Peak(from: 0));
    }

    // The engine ramps a change from the gain it last applied, over what it decodes next, and a seek does not reset that:
    // once the ring is full the song starts at the old level and takes about 150 ms to reach the new one.
    [Fact]
    public async Task A_gain_set_after_loading_is_reached_within_a_fraction_of_a_second()
    {
        using var player = CreatePlayer();
        await player.LoadAsync(new LocalFileSource(WriteWav(seconds: 2)), Token);
        await Task.Delay(200, Token); // the engine decodes ahead and fills its ring
        player.Gain = 0;

        player.Play();
        await Task.Delay(700, Token);
        player.Pause();

        Assert.Equal(0, _outputs[0].Peak(from: 0.4));
    }

    // The engine replaces a device that goes silent, five times over, and then gives up.
    [Fact]
    public async Task A_device_that_cannot_be_replaced_stops_playback_and_says_why_and_loading_again_goes_on()
    {
        using var player = CreatePlayer();
        // The engine raises its events on its own thread: the rest of the test must not run there, or disposing the player waits for itself.
        var failed = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var degraded = 0;
        player.Failed += (_, reason) => failed.TrySetResult(reason);
        player.Degraded += (_, _) => degraded++;
        await player.LoadAsync(new LocalFileSource(WriteWav(seconds: 30)), Token);
        player.Play();

        _outputs[0].FailOpen = true;
        _outputs[0].Stalled = true;
        var reason = await failed.Task.WaitAsync(TimeSpan.FromSeconds(30), Token);

        Assert.False(string.IsNullOrWhiteSpace(reason));
        Assert.Equal(PlaybackState.Stopped, player.State);
        Assert.Equal(0, degraded);

        _outputs[0].FailOpen = false;
        _outputs[0].Stalled = false;
        await player.LoadAsync(new LocalFileSource(WriteWav(seconds: 2)), Token);
        player.Play();
        Assert.Equal(PlaybackState.Playing, player.State);
    }

    // The view model calls these on the UI thread, whose context cannot run anything while it is blocked in them.
    [Fact]
    public async Task The_synchronous_calls_do_not_deadlock_on_a_thread_with_a_synchronization_context()
    {
        using var player = CreatePlayer();
        await player.LoadAsync(new LocalFileSource(WriteWav(seconds: 2)), Token);
        var effect = await File.ReadAllBytesAsync(WriteWav(seconds: 0.1), Token);
        var done = new TaskCompletionSource();
        new Thread(() =>
        {
            SynchronizationContext.SetSynchronizationContext(new NeverRuns());
            player.Play();
            player.Seek(TimeSpan.FromSeconds(1));
            player.Pause();
            player.PlayEffect(effect);
            player.UseDevice("");
            player.Stop();
            player.Release();
            player.Dispose();
            done.SetResult();
        })
        { IsBackground = true }.Start();

        await done.Task.WaitAsync(TimeSpan.FromSeconds(10), Token);
    }

    [Fact]
    public async Task The_source_and_output_can_be_described_and_an_unknown_device_falls_back_to_the_default()
    {
        using var player = CreatePlayer();
        Assert.Null(player.GetSource());
        await player.LoadAsync(new LocalFileSource(WriteWav(seconds: 1)), Token);

        var source = player.GetSource()!;
        Assert.Equal("WAV", source.Format);
        Assert.Equal((44100, 1, 16), (source.SampleRate, source.Channels, source.BitDepth));
        Assert.False(player.UseDevice("no such device"));
        Assert.True(player.UseDevice(""));
        Assert.True(player.UseDevice("silent"));
        Assert.NotNull(player.GetOutput());
    }

    [Fact]
    public async Task A_change_of_device_is_reported_and_the_new_output_can_be_read()
    {
        using var player = CreatePlayer();
        // The engine raises its events on its own thread: the rest of the test must not run there, or disposing the player waits for itself.
        var changed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        player.OutputChanged += (_, _) => changed.TrySetResult();

        Assert.True(player.UseDevice("silent"));

        await changed.Task.WaitAsync(TimeSpan.FromSeconds(5), Token);
        Assert.Equal("Silent", player.GetOutput()!.DeviceName);
    }

    [Fact]
    public async Task Playback_diagnostics_are_there_while_the_player_is_and_clean_for_silence()
    {
        var player = CreatePlayer();
        await player.LoadAsync(new LocalFileSource(WriteWav(seconds: 1)), Token);
        player.Play();
        await Task.Delay(300, Token);

        var seen = player.GetDiagnostics()!;

        Assert.Equal((0, 0), (seen.Underruns, seen.LateCallbacks));
        Assert.True(seen.Buffered > TimeSpan.Zero);
        player.Dispose();
        Assert.Null(player.GetDiagnostics());
    }

    [Fact]
    public void The_output_is_described_by_the_devices_own_format_not_the_engines()
    {
        using var player = new HibikiAudioPlayer(() => new SilentOutput { DeviceFormat = new(96000, 6) });

        var output = player.GetOutput()!;

        Assert.Equal("Silent", output.DeviceName);
        Assert.Equal((96000, 6), (output.SampleRate, output.Channels));
    }

    [Fact]
    public async Task A_sound_effect_leaves_the_loaded_media_alone()
    {
        using var player = CreatePlayer();
        await player.LoadAsync(new LocalFileSource(WriteWav(seconds: 1)), Token);
        var changes = 0;
        player.StateChanged += (_, _) => changes++;
        var effect = await File.ReadAllBytesAsync(WriteWav(seconds: 0.1), Token);

        player.PlayEffect(effect);
        await Task.Delay(200, Token);
        player.PlayEffect(effect);
        player.PlayEffect([1, 2, 3]);
        player.PlayEffect([]);
        await Task.Delay(200, Token);

        Assert.True(_outputs[1].Peak(from: 0) > 0.1); // the second engine's output heard it
        Assert.Equal(PlaybackState.Paused, player.State);
        Assert.Equal(TimeSpan.Zero, player.Position);
        Assert.Equal(0, changes);
        player.Dispose();
        player.PlayEffect(effect);
    }

    [Fact]
    public async Task A_paused_song_stays_paused_where_it_is_when_keep_pitch_changes()
    {
        using var player = CreatePlayer();
        await player.LoadAsync(new LocalFileSource(WriteWav(seconds: 4)), Token);
        player.Seek(TimeSpan.FromSeconds(1.5));

        player.KeepPitch = true;

        Assert.Equal(PlaybackState.Paused, player.State);
        Assert.Equal(1.5, player.Position.TotalSeconds, precision: 1);
    }

    [Fact]
    public async Task Keeping_the_pitch_can_be_switched_while_playing_without_losing_the_place()
    {
        using var player = CreatePlayer();
        player.Speed = 2;
        await player.LoadAsync(new LocalFileSource(WriteWav(seconds: 8)), Token);
        player.Play();
        player.Seek(TimeSpan.FromSeconds(2));

        foreach (var keep in new[] { true, false, true })
        {
            var before = player.Position.TotalSeconds;
            player.KeepPitch = keep;

            Assert.Equal(PlaybackState.Playing, player.State);
            Assert.InRange(player.Position.TotalSeconds, before - 0.1, before + 0.5);
            await Task.Delay(400, Token);
            Assert.InRange(player.Position.TotalSeconds - before, 0.4, 1.4); // twice as fast either way
            Assert.Equal(8.0, player.Duration!.Value.TotalSeconds, precision: 1);
            Assert.Equal("WAV", player.GetSource()!.Format); // the file, not the processing stage
        }
    }

    // 440 Hz crosses zero 880 times a second; an octave up, 1760.
    [Theory]
    [InlineData(0, 440)]
    [InlineData(12, 880)]
    [InlineData(-12, 220)]
    public async Task The_pitch_shift_moves_a_tone_by_that_many_semitones(double semitones, double hertz)
    {
        using var player = CreatePlayer();
        var path = NewTempPath(".wav");
        TestAudio.WriteTone(path, 440, 0.3);
        player.PitchShift = semitones;
        await player.LoadAsync(new LocalFileSource(path), Token);

        player.Play();
        await Task.Delay(1500, Token);
        player.Pause();

        var crossings = _outputs[0].ZeroCrossings(from: 0.4, to: 1.0);
        Assert.InRange(crossings / 0.6 / 2, hertz * 0.95, hertz * 1.05);
    }

    [Fact]
    public void A_pitch_shift_beyond_an_octave_is_limited_to_it()
    {
        using var player = CreatePlayer();

        player.PitchShift = 20;
        Assert.Equal(12, player.PitchShift);
        player.PitchShift = -20;
        Assert.Equal(-12, player.PitchShift);
    }

    // The filters measured on a tone and compared with the curve the app draws: what the editor shows is what is heard.
    [Theory]
    [InlineData(EqualizerFilter.Peak, 1.4, 1400)]
    [InlineData(EqualizerFilter.LowShelf, 2.5, 700)]
    [InlineData(EqualizerFilter.LowShelf, 0.4, 1500)]
    [InlineData(EqualizerFilter.HighShelf, 2.5, 1400)]
    public async Task The_equaliser_changes_a_tone_as_much_as_its_curve_says(EqualizerFilter type, double q, int tone)
    {
        using var player = CreatePlayer();
        const double amplitude = 0.1;
        var path = NewTempPath(".wav");
        TestAudio.WriteTone(path, tone, amplitude);
        EqualizerBand[] bands = [new(type, 1000, 12, q)];
        player.Equalizer = bands;
        player.EqualizerPreamp = -2;
        await player.LoadAsync(new LocalFileSource(path), Token);

        player.Play();
        await Task.Delay(1200, Token);
        player.Pause();

        var rate = player.GetOutput()!.SampleRate;
        var expected = ParametricEq.ResponseDb(bands, tone, rate) - ParametricEq.PeakDb(bands, rate) - 2;
        var level = _outputs[0].Peak(from: 0.3); // past the filter's start
        Assert.Equal(expected, 20 * Math.Log10(level / amplitude), tolerance: 0.2);
    }

    // Pass filters and notches played through the engine, at a tone where the cut is a few dB to a few tens of dB.
    [Theory]
    [InlineData(EqualizerFilter.LowPass, 12, ParametricEq.FlatQ, 1400)]
    [InlineData(EqualizerFilter.LowPass, 24, ParametricEq.FlatQ, 1400)]
    [InlineData(EqualizerFilter.LowPass, 48, ParametricEq.FlatQ, 1200)]
    [InlineData(EqualizerFilter.LowPass, 24, 2.0, 1000)] // resonant: the preamp lowers the whole sound
    [InlineData(EqualizerFilter.HighPass, 36, ParametricEq.FlatQ, 700)]
    [InlineData(EqualizerFilter.HighPass, 12, 1.5, 900)]
    [InlineData(EqualizerFilter.Notch, 12, 2.0, 1300)]
    public async Task A_pass_filter_or_notch_changes_a_tone_as_much_as_its_curve_says(
        EqualizerFilter type, int slope, double q, int tone)
    {
        using var player = CreatePlayer();
        const double amplitude = 0.1;
        var path = NewTempPath(".wav");
        TestAudio.WriteTone(path, tone, amplitude);
        EqualizerBand[] bands = [new(type, 1000, 0, q, slope)];
        player.Equalizer = bands;
        await player.LoadAsync(new LocalFileSource(path), Token);

        player.Play();
        await Task.Delay(1200, Token);
        player.Pause();

        var rate = player.GetOutput()!.SampleRate;
        var expected = ParametricEq.ResponseDb(bands, tone, rate) - ParametricEq.PeakDb(bands, rate);
        var level = _outputs[0].Peak(from: 0.3);
        Assert.Equal(expected, 20 * Math.Log10(level / amplitude), tolerance: 0.3);
    }

    [Fact]
    public async Task A_band_that_is_off_leaves_the_sound_alone()
    {
        using var player = CreatePlayer();
        const double amplitude = 0.1;
        var path = NewTempPath(".wav");
        TestAudio.WriteTone(path, 300, amplitude);
        player.Equalizer = [new(EqualizerFilter.HighPass, 1000, 0, ParametricEq.FlatQ, 48, Enabled: false)];
        await player.LoadAsync(new LocalFileSource(path), Token);

        player.Play();
        await Task.Delay(800, Token);
        player.Pause();

        Assert.Equal(0, 20 * Math.Log10(_outputs[0].Peak(from: 0.3) / amplitude), tolerance: 0.3);
    }

    [Fact]
    public async Task Reverb_leaves_an_echo_loud_enough_to_hear_after_the_sound_stops()
    {
        using var player = CreatePlayer();
        var path = NewTempPath(".wav");
        TestAudio.WriteNoiseBurst(path); // 0.2 s of noise, peaking at 0.49, after half a second of silence
        player.Reverb = true;
        await player.LoadAsync(new LocalFileSource(path), Token);

        player.Play();
        await Task.Delay(1600, Token);
        player.Pause();

        Assert.InRange(_outputs[0].Peak(from: 0.85) / 0.49, 0.2, 1);
    }

    // Guessed from the first frame's bitrate the length comes out near 29 s.
    [Fact]
    public async Task A_variable_bitrate_mp3_has_its_real_length()
    {
        var path = NewTempPath(".mp3");
        using (var file = File.Create(path))
        {
            foreach (var (bitrateByte, length) in new (byte, int)[] { (0x10, 104), (0xE0, 1044) })
            {
                var frame = new byte[length];
                (frame[0], frame[1], frame[2]) = (0xFF, 0xFB, bitrateByte);
                for (var i = 0; i < 100; i++) file.Write(frame);
            }
        }

        using var player = CreatePlayer();
        await player.LoadAsync(new LocalFileSource(path), Token);

        Assert.Equal(200 * 1152 / 44100.0, player.Duration!.Value.TotalSeconds, precision: 1);
    }

    private HibikiAudioPlayer CreatePlayer() => new(() =>
    {
        var output = new SilentOutput();
        _outputs.Add(output);
        return output;
    });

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

    private sealed class NeverRuns : SynchronizationContext
    {
        public override void Post(SendOrPostCallback d, object? state)
        {
        }
    }
}