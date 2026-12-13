using Shirabe.Audio;
using Shirabe.Core.Media;
using Shirabe.Core.Playback;

using Xunit;

namespace Shirabe.Tests;

public sealed class BandMeterTests : IDisposable
{
    private readonly string _wav = Path.Combine(Path.GetTempPath(), $"shirabe-meter-{Guid.NewGuid():N}.wav");

    public void Dispose() => File.Delete(_wav);

    private static AudioLevels Measure(double frequency)
    {
        var meter = new BandMeter();
        var stereo = new float[9600]; // 100 ms
        for (var i = 0; i < stereo.Length; i++)
            stereo[i] = (float)(0.5 * Math.Sin(Math.Tau * frequency * (i / 2) / 48000));
        meter.Add(stereo, 2, 48000);
        return meter.Take();
    }

    [Fact]
    public void A_low_tone_is_bass_and_a_high_one_treble()
    {
        var low = Measure(60);
        var high = Measure(8000);

        Assert.True(low.Bass > 2 * low.Mid && low.Bass > 10 * low.Treble, low.ToString());
        Assert.True(high.Treble > 2 * high.Mid && high.Treble > 10 * high.Bass, high.ToString());
    }

    [Fact]
    public void Silence_is_zero_and_a_take_empties_it()
    {
        var meter = new BandMeter();
        meter.Add(new float[960], 2, 48000);
        Assert.Equal(default, meter.Take());

        meter.Add([1f, 1f, -1f, -1f], 2, 48000);
        Assert.NotEqual(default, meter.Take());
        Assert.Equal(default, meter.Take());
    }

    [Fact]
    public async Task The_player_measures_what_it_plays_only_while_asked_to()
    {
        var token = TestContext.Current.CancellationToken;
        TestAudio.WriteWav(_wav, 10);
        using var player = new HibikiAudioPlayer(() => new SilentOutput());
        await player.LoadAsync(new LocalFileSource(_wav), token);
        player.Volume = 0;
        player.Play();

        player.Metering = true;
        AudioLevels heard = default;
        for (var i = 0; i < 300 && heard == default; i++)
        {
            await Task.Delay(10, token);
            heard = player.TakeLevels();
        }

        Assert.True(heard.Mid > 0, "the tone is heard, even with the volume down");

        player.Metering = false;
        await Task.Delay(100, token); // a block already being measured
        player.TakeLevels();
        await Task.Delay(100, token);
        Assert.Equal(default, player.TakeLevels());
    }
}