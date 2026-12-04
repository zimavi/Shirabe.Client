using Shirabe.Core.Media;
using Shirabe.Core.Playback;

using Xunit;

using PlaybackState = Shirabe.Core.Playback.PlaybackState;

namespace Shirabe.Tests;

/// <summary>What every engine has to do. Run with the real engine, without a sound.</summary>
public abstract class AudioPlayerContractTests<TPlayer> : IDisposable
    where TPlayer : IAudioPlayer, IAudioOutput, ISoundEffects
{
    private readonly List<string> _files = [];

    public void Dispose()
    {
        foreach (var file in _files) File.Delete(file);
        GC.SuppressFinalize(this);
    }

    /// <summary>Skips the test when the engine's library is missing.</summary>
    protected abstract TPlayer CreatePlayer();

    protected virtual TPlayer CreateEffectsPlayer() => CreatePlayer();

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

    [Theory]
    [InlineData(0)]
    [InlineData(1.7)]
    public async Task Ended_is_not_raised_before_the_last_of_the_song_has_played(double from)
    {
        using var player = CreatePlayer();
        var ended = new TaskCompletionSource();
        player.Ended += (_, _) => ended.TrySetResult();
        await player.LoadAsync(new LocalFileSource(WriteWav(seconds: 2)), TestContext.Current.CancellationToken);
        player.Seek(TimeSpan.FromSeconds(from));

        var clock = System.Diagnostics.Stopwatch.StartNew();
        player.Play();
        await ended.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        Assert.InRange(clock.Elapsed.TotalSeconds, 2 - from - 0.08, 2 - from + 0.5);
    }

    [Fact]
    public async Task Seeking_to_the_end_while_paused_does_not_finish_the_song()
    {
        using var player = CreatePlayer();
        var ended = false;
        player.Ended += (_, _) => ended = true;
        await player.LoadAsync(new LocalFileSource(WriteWav(seconds: 2)), TestContext.Current.CancellationToken);

        player.Seek(TimeSpan.FromSeconds(2));
        await Task.Delay(500, TestContext.Current.CancellationToken);

        Assert.False(ended);
        Assert.Equal(PlaybackState.Paused, player.State);
        Assert.Equal(2.0, player.Duration!.Value.TotalSeconds, precision: 1);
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
        player.Equalizer = [6, 0, 0, 0, 0, -6, 0, 0, 0, 6]; // 16 kHz is above this file's range: ignored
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

    [Fact]
    public async Task A_song_that_cannot_be_loaded_leaves_the_playing_one_playing()
    {
        using var player = CreatePlayer();
        var broken = NewTempPath(".mp3");
        await File.WriteAllTextAsync(broken, "this is not audio", TestContext.Current.CancellationToken);
        await player.LoadAsync(new LocalFileSource(WriteWav(seconds: 8)), TestContext.Current.CancellationToken);
        player.Seek(TimeSpan.FromSeconds(3));
        player.Play();

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            player.LoadAsync(new LocalFileSource(broken), TestContext.Current.CancellationToken));

        Assert.Equal(PlaybackState.Playing, player.State);
        Assert.Equal(8.0, player.Duration!.Value.TotalSeconds, precision: 1);
        await Task.Delay(500, TestContext.Current.CancellationToken);
        Assert.InRange(player.Position.TotalSeconds, 3.1, 4.5);
    }

    [Fact]
    public async Task Playing_again_after_the_end_starts_from_the_beginning()
    {
        using var player = CreatePlayer();
        var ended = new SemaphoreSlim(0);
        player.Ended += (_, _) => ended.Release();
        await player.LoadAsync(new LocalFileSource(WriteWav(seconds: 0.5)), TestContext.Current.CancellationToken);
        player.Play();
        Assert.True(await ended.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));

        player.Play();

        Assert.Equal(PlaybackState.Playing, player.State);
        Assert.InRange(player.Position.TotalSeconds, 0, 0.3);
        Assert.True(await ended.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Another_song_can_be_loaded_over_a_playing_one_and_from_the_end_of_one()
    {
        using var player = CreatePlayer();
        var second = new LocalFileSource(WriteWav(seconds: 2));
        var loaded = new TaskCompletionSource();
        player.Ended += async (_, _) =>
        {
            await player.LoadAsync(second);
            loaded.TrySetResult();
        };
        await player.LoadAsync(new LocalFileSource(WriteWav(seconds: 3)), TestContext.Current.CancellationToken);
        player.Play();
        await player.LoadAsync(new LocalFileSource(WriteWav(seconds: 0.3)), TestContext.Current.CancellationToken);
        Assert.Equal(0.3, player.Duration!.Value.TotalSeconds, precision: 1);

        player.Play();
        await loaded.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        Assert.Equal(2.0, player.Duration!.Value.TotalSeconds, precision: 1);
        Assert.Equal(PlaybackState.Paused, player.State);
    }

    protected string NewTempPath(string extension)
    {
        var path = Path.Combine(Path.GetTempPath(), $"shirabe-{Guid.NewGuid():N}{extension}");
        _files.Add(path);
        return path;
    }

    protected string WriteWav(double seconds)
    {
        var path = NewTempPath(".wav");
        TestAudio.WriteWav(path, seconds);
        return path;
    }
}