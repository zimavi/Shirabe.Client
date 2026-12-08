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
