using Shirabe.Audio;
using Shirabe.Core.Media;

using Xunit;

namespace Shirabe.Tests;

/// <summary>
/// The real libmpv on its "null" output. What the settings do to the sound is measured by letting it render into a
/// file instead. Skipped when libmpv is missing.
/// </summary>
public class MpvAudioPlayerTests : AudioPlayerContractTests<MpvAudioPlayer>
{
    private const double Tone = 8000 / 32768.0; // the peak of TestAudio's 440 Hz sine

    protected override MpvAudioPlayer CreatePlayer() => TestEngines.Mpv();

    [Fact]
    public async Task Volume_and_gain_are_factors_on_the_samples()
    {
        Assert.Equal(Tone / 2, (await Render(player => player.Volume = 0.5f)).Peak, tolerance: 0.005);
        Assert.Equal(Tone * 2, (await Render(player =>
        {
            player.Volume = 0.5f;
            player.Gain = 4;
        })).Peak, tolerance: 0.02);
    }

    [Fact]
    public async Task The_equaliser_changes_the_band_and_makes_room_for_a_boost()
    {
        var cut = await Render(player => player.Equalizer = [0, 0, 0, 0, -12, 0, 0, 0, 0, 0]); // 500 Hz
        var boosted = await Render(player => player.Equalizer = [0, 0, 0, 0, 12, 0, 0, 0, 0, 0]);
        var elsewhere = await Render(player => player.Equalizer = [0, 0, 0, 0, 0, 0, 0, 12, 0, 0]); // 4 kHz

        Assert.InRange(cut.Peak / Tone, 0.2, 0.45);
        Assert.InRange(boosted.Peak / Tone, 0.7, 1.01); // up at the band, down by the headroom
        Assert.InRange(elsewhere.Peak / Tone, 0.2, 0.3);
    }

    [Theory]
    [InlineData(true, 440)]
    [InlineData(false, 880)]
    public async Task Speed_moves_the_pitch_only_when_it_is_not_kept(bool keep, double expected)
    {
        var rendered = await Render(player =>
        {
            player.Speed = 2;
            player.KeepPitch = keep;
        });

        Assert.Equal(1.0, rendered.Seconds, tolerance: 0.1); // two seconds of source
        Assert.Equal(expected, rendered.Frequency, tolerance: expected * 0.03);
    }

    [Fact]
    public async Task A_playlist_posing_as_a_song_is_refused()
    {
        using var player = CreatePlayer();
        var path = NewTempPath(".mp3");
        await File.WriteAllTextAsync(path, $"#EXTM3U\n{WriteWav(seconds: 1)}\n", TestContext.Current.CancellationToken);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            player.LoadAsync(new LocalFileSource(path), TestContext.Current.CancellationToken));
    }

    private async Task<(double Peak, double Seconds, double Frequency)> Render(Action<MpvAudioPlayer> set)
    {
        var output = NewTempPath(".wav");
        using (var player = TestEngines.Mpv("pcm", new Dictionary<string, string> { ["ao-pcm-file"] = output }))
        {
            var ended = new TaskCompletionSource();
            player.Ended += (_, _) => ended.TrySetResult();
            set(player);
            await player.LoadAsync(new LocalFileSource(WriteWav(seconds: 2)), TestContext.Current.CancellationToken);
            player.Play();
            await ended.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        }

        var bytes = await File.ReadAllBytesAsync(output, TestContext.Current.CancellationToken);
        int channels = BitConverter.ToInt16(bytes, 22), rate = BitConverter.ToInt32(bytes, 24);
        Assert.Equal(32, BitConverter.ToInt16(bytes, 34)); // float samples
        var data = bytes.AsSpan().IndexOf("data"u8) + 8;
        var first = Enumerable.Range(0, (bytes.Length - data) / (4 * channels))
            .Select(frame => (double)BitConverter.ToSingle(bytes, data + frame * 4 * channels)).ToArray();

        // The middle, where the filters have settled.
        var middle = first[(first.Length / 4)..(first.Length * 3 / 4)];
        var rises = middle.Zip(middle.Skip(1)).Count(pair => pair.First < 0 && pair.Second >= 0);
        return (middle.Max(Math.Abs), (double)first.Length / rate, rises / ((double)middle.Length / rate));
    }
}