using Hibiki.Audio.Processors;

using Shirabe.Core.Playback;

using Xunit;

using EqualizerBand = Shirabe.Core.Playback.EqualizerBand;

namespace Shirabe.Tests;

public class ParametricEqTests
{
    // Hibiki's equalizer is an independent implementation of the same filters.
    [Theory]
    [InlineData(EqualizerFilter.Peak, EqualizerFilterType.Peak)]
    [InlineData(EqualizerFilter.LowShelf, EqualizerFilterType.LowShelf)]
    [InlineData(EqualizerFilter.HighShelf, EqualizerFilterType.HighShelf)]
    public void The_response_is_that_of_the_filters_Hibiki_plays(EqualizerFilter ours, EqualizerFilterType theirs)
    {
        var hibiki = new ParametricEqualizer { Bands = [new(theirs, 1000, 9, 2.5)] };

        foreach (var frequency in new double[] { 20, 300, 900, 1000, 1700, 12000 })
            Assert.Equal(hibiki.GetResponseDb(frequency, 48000),
                ParametricEq.ResponseDb([new(ours, 1000, 9, 2.5)], frequency, 48000), precision: 6);
    }

    [Theory]
    [InlineData(EqualizerFilter.LowPass, EqualizerFilterType.LowPass, 12, ParametricEq.FlatQ)]
    [InlineData(EqualizerFilter.LowPass, EqualizerFilterType.LowPass, 24, ParametricEq.FlatQ)]
    [InlineData(EqualizerFilter.LowPass, EqualizerFilterType.LowPass, 36, 2.0)]
    [InlineData(EqualizerFilter.HighPass, EqualizerFilterType.HighPass, 12, 1.5)]
    [InlineData(EqualizerFilter.HighPass, EqualizerFilterType.HighPass, 48, ParametricEq.FlatQ)]
    [InlineData(EqualizerFilter.Notch, EqualizerFilterType.Notch, 12, 4.0)]
    public void The_response_of_pass_filters_and_notches_is_that_of_the_filters_Hibiki_plays(
        EqualizerFilter ours, EqualizerFilterType theirs, int slope, double q)
    {
        var hibiki = new ParametricEqualizer { Bands = [new(theirs, 1000, 0, q, slope)] };

        foreach (var frequency in new double[] { 20, 300, 700, 900, 1000, 1100, 1500, 3000, 12000 })
            Assert.Equal(hibiki.GetResponseDb(frequency, 48000),
                ParametricEq.ResponseDb([new(ours, 1000, 0, q, slope)], frequency, 48000), precision: 6);
    }

    [Fact]
    public void A_band_that_is_off_does_nothing_in_the_response_and_in_Hibiki()
    {
        EqualizerBand[] bands = [new(EqualizerFilter.HighPass, 1000, 0, ParametricEq.FlatQ, 24, Enabled: false)];
        var hibiki = new ParametricEqualizer
        { Bands = [new(EqualizerFilterType.HighPass, 1000, 0, Slope: 24, Enabled: false)] };

        Assert.Equal(0, ParametricEq.ResponseDb(bands, 100, 48000));
        Assert.Equal(0, hibiki.GetResponseDb(100, 48000));
        Assert.True(bands[0].DoesNothing());
        Assert.True(new EqualizerBand(EqualizerFilter.Peak, 1000, 0, 1).DoesNothing());
        Assert.False(new EqualizerBand(EqualizerFilter.Notch, 1000, 0, 1).DoesNothing()); // no gain to be zero
    }

    [Fact]
    public void Fit_brings_the_slope_to_the_nearest_one_the_engine_has()
    {
        var fitted = ParametricEq.Fit(
        [
            new(EqualizerFilter.LowPass, 1000, 0, 1, Slope: 5), new(EqualizerFilter.LowPass, 1000, 0, 1, Slope: 31),
            new(EqualizerFilter.HighPass, 1000, 0, 1, Slope: 100), new(EqualizerFilter.HighPass, 1000, 0, 1, Slope: 24)
        ]);

        Assert.Equal([12, 36, 48, 24], fitted.Select(band => band.Slope));
    }

    [Fact]
    public void A_resonant_low_pass_raises_the_peak_a_flat_one_does_not()
    {
        Assert.Equal(0, ParametricEq.PeakDb([new(EqualizerFilter.LowPass, 1000, 0, ParametricEq.FlatQ, 24)], 48000), 2);
        Assert.True(ParametricEq.PeakDb([new(EqualizerFilter.LowPass, 1000, 0, 4, 24)], 48000) > 6);
    }

    [Fact]
    public void The_peak_counts_bands_that_add_up_and_is_never_below_zero()
    {
        EqualizerBand boost = new(EqualizerFilter.Peak, 1000, 6, 1);

        Assert.Equal(6, ParametricEq.PeakDb([boost], 48000), precision: 2);
        Assert.Equal(12, ParametricEq.PeakDb([boost, boost], 48000), precision: 2);
        Assert.Equal(0, ParametricEq.PeakDb([boost with { Gain = -6 }], 48000), precision: 2);
        Assert.Equal(0, ParametricEq.PeakDb([boost with { Frequency = 16000 }], 22050)); // above this rate's range
    }
}