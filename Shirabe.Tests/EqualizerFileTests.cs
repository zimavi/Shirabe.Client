using Shirabe.Core.Playback;

using Xunit;

namespace Shirabe.Tests;

public class EqualizerFileTests
{
    [Fact]
    public void An_AutoEq_file_gives_its_filters_and_not_its_preamp()
    {
        var (bands, skipped) = EqualizerFile.Parse("""
            Preamp: -6.2 dB
            Filter 1: ON LSC Fc 105 Hz Gain 6.4 dB Q 0.70
            Filter 2: ON PK Fc 2018 Hz Gain -2.4 dB Q 1.41
            Filter 3: OFF PK Fc 3000 Hz Gain 5 dB Q 1
            Filter 4: ON None
            Filter 5: ON HSC Fc 10000 Hz Gain -1.0 dB Q 0.70
            """.ReplaceLineEndings("\r\n"));

        Assert.Equal(0, skipped);
        Assert.Equal(
        [
            new(EqualizerFilter.LowShelf, 105, 6.4, 0.7),
            new(EqualizerFilter.Peak, 2018, -2.4, 1.41),
            new(EqualizerFilter.HighShelf, 10000, -1, 0.7),
        ], bands);
    }

    [Fact]
    public void Filters_that_cannot_be_taken_are_counted_and_extreme_values_are_brought_within_the_limits()
    {
        var (bands, skipped) = EqualizerFile.Parse("""
            Filter: ON LP Fc 100 Hz
            Filter 2: ON PK Fc 100 Hz Gain 3 dB BW Oct 1
            Filter 3: ON PK Fc 100 Hz Gain 3 dB Q 0,7
            Filter 4: ON PK Fc NaN Hz Gain 3 dB Q 1
            Filter 5: ON LS Fc 5 Hz Gain 99 dB
            """);

        Assert.Equal(4, skipped);
        Assert.Equal([new(EqualizerFilter.LowShelf, 20, 24, Math.Sqrt(0.5))], bands);
    }

    [Fact]
    public void Bands_beyond_the_limit_are_counted_and_other_text_gives_none()
    {
        var many = string.Join('\n', Enumerable.Repeat("Filter: ON PK Fc 100 Hz Gain 1 dB Q 1", 40));

        var (bands, skipped) = EqualizerFile.Parse(many);

        Assert.Equal((ParametricEq.MaxBands, 8), (bands.Length, skipped));
        Assert.Empty(EqualizerFile.Parse("GraphicEQ: 20 -1.2; 21 -1.1").Bands);
        Assert.Empty(EqualizerFile.Parse("").Bands);
    }
}
