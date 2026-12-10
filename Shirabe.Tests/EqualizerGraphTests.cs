using Avalonia;

using Shirabe.Client.Services;
using Shirabe.Client.ViewModels;
using Shirabe.Client.Views;
using Shirabe.Core.Playback;

using Xunit;

namespace Shirabe.Tests;

public class EqualizerGraphTests
{
    private static readonly Size Size = new(800, 240);

    private static EqualizerBand Peak(double frequency, double gain = 0, double q = 1) =>
        new(EqualizerFilter.Peak, frequency, gain, q);

    private static Point At(EqualizerBand band) => EqualizerGraph.NodeAt(band, Size);

    [Fact]
    public void A_point_on_the_graph_maps_back_to_the_frequency_and_gain_it_came_from()
    {
        var point = At(Peak(1000, 6));

        Assert.Equal(1000, EqualizerGraph.FrequencyAt(point.X, Size.Width), 3);
        Assert.Equal(6, EqualizerGraph.GainAt(point.Y, Size.Height), 1);
        Assert.Equal(20, EqualizerGraph.FrequencyAt(-50, Size.Width)); // outside, held at the ends
        Assert.Equal(-24, EqualizerGraph.GainAt(Size.Height + 50, Size.Height));
    }

    [Fact]
    public void A_band_without_a_gain_sits_on_the_zero_line_whatever_its_gain_field_says()
    {
        var notch = new EqualizerBand(EqualizerFilter.Notch, 1000, 9, 5);

        Assert.Equal(Size.Height / 2, At(notch).Y);
    }

    [Fact]
    public void A_click_picks_the_nearest_circle_within_reach_and_nothing_farther()
    {
        EqualizerBand[] bands = [Peak(200, 3), Peak(210, 3), Peak(5000, -4)];
        var near = At(bands[2]);

        Assert.Equal(2, EqualizerGraph.HitTest(bands, near + new Point(5, -5), Size));
        Assert.Equal(-1, EqualizerGraph.HitTest(bands, near + new Point(40, 0), Size));
        Assert.Equal(0, EqualizerGraph.HitTest(bands, At(bands[0]), Size)); // two overlap: the one nearer
        Assert.Equal(1, EqualizerGraph.HitTest(bands, At(bands[1]), Size));
        Assert.Equal(1, EqualizerGraph.HitTest([bands[0], bands[0]], At(bands[0]), Size)); // equal: the later
        Assert.Equal(-1, EqualizerGraph.HitTest([], near, Size));
    }

    [Fact]
    public void Dragging_a_peak_sets_its_frequency_and_gain_and_leaves_the_rest()
    {
        EqualizerBand[] bands = [Peak(100), Peak(1000, 2, 3)];

        var moved = EqualizerGraph.Drag(bands, 1, At(Peak(4000, -7)), Size);

        Assert.Equal(bands[0], moved[0]);
        Assert.Equal(4000, moved[1].Frequency, 0);
        Assert.Equal(-7, moved[1].Gain, 1);
        Assert.Equal(3, moved[1].Q);
        Assert.Equal(1000, bands[1].Frequency); // the original is untouched
    }

    [Fact]
    public void Dragging_a_band_without_gain_moves_it_sideways_only()
    {
        var pass = new EqualizerBand(EqualizerFilter.HighPass, 100, 0, ParametricEq.FlatQ, 24);

        var moved = EqualizerGraph.Drag([pass], 0, new Point(At(Peak(2000)).X, 10), Size)[0];

        Assert.Equal(2000, moved.Frequency, 0);
        Assert.Equal(0, moved.Gain);
        Assert.Equal(24, moved.Slope);
    }

    [Fact]
    public void Dragging_past_the_edges_stays_within_the_limits()
    {
        var moved = EqualizerGraph.Drag([Peak(1000)], 0, new Point(-100, -100), Size)[0];
        Assert.Equal((ParametricEq.MinFrequency, ParametricEq.MaxGain), (moved.Frequency, moved.Gain));

        moved = EqualizerGraph.Drag([Peak(1000)], 0, new Point(Size.Width + 100, Size.Height + 100), Size)[0];
        Assert.Equal((ParametricEq.MaxFrequency, -ParametricEq.MaxGain), (moved.Frequency, moved.Gain));
    }

    [Fact]
    public void The_wheel_narrows_a_peak_upwards_and_widens_it_downwards_within_the_limits()
    {
        Assert.True(EqualizerGraph.Turn([Peak(1000, 0, 1)], 0, 1)[0].Q > 1);
        Assert.True(EqualizerGraph.Turn([Peak(1000, 0, 1)], 0, -1)[0].Q < 1);
        Assert.Equal(ParametricEq.MaxQ, EqualizerGraph.Turn([Peak(1000, 0, 30)], 0, 5)[0].Q);
        Assert.Equal(ParametricEq.MinQ, EqualizerGraph.Turn([Peak(1000, 0, 0.1)], 0, -5)[0].Q);
    }

    [Fact]
    public void The_wheel_steps_the_slope_of_a_pass_filter_and_leaves_its_Q()
    {
        var pass = new EqualizerBand(EqualizerFilter.LowPass, 8000, 0, ParametricEq.FlatQ, 24);

        Assert.Equal(36, EqualizerGraph.Turn([pass], 0, 0.2)[0].Slope);
        Assert.Equal(12, EqualizerGraph.Turn([pass], 0, -3)[0].Slope);
        Assert.Equal(48, EqualizerGraph.Turn([pass with { Slope = 48 }], 0, 1)[0].Slope);
        Assert.Equal(ParametricEq.FlatQ, EqualizerGraph.Turn([pass], 0, 1)[0].Q);
    }

    [Fact]
    public void A_double_click_adds_a_peak_there_unless_the_equalizer_is_full()
    {
        var added = EqualizerGraph.Add([Peak(100)], At(Peak(3000, 5)), Size)!;

        Assert.Equal(2, added.Length);
        Assert.Equal(EqualizerFilter.Peak, added[1].Type);
        Assert.Equal(3000, added[1].Frequency, 0);
        Assert.Equal(5, added[1].Gain, 1);

        var full = Enumerable.Repeat(Peak(100), ParametricEq.MaxBands).ToArray();
        Assert.Null(EqualizerGraph.Add(full, At(Peak(3000)), Size));
    }

    [Fact]
    public void Removing_leaves_the_others_in_order()
    {
        EqualizerBand[] bands = [Peak(100), Peak(200), Peak(300)];

        Assert.Equal([bands[0], bands[2]], EqualizerGraph.Remove(bands, 1));
    }

    [Fact]
    public void The_row_of_the_picked_circle_is_marked_and_the_pick_goes_when_the_number_of_bands_changes()
    {
        var settings = new AppSettings { ParametricBands = [Peak(100), Peak(200), Peak(300)] };
        var page = new AudioSettingsViewModel(settings);

        page.SelectedBand = 1;
        Assert.Equal([false, true, false], page.Bands.Select(band => band.IsSelected));

        page.SelectedBand = 2;
        Assert.Equal([false, false, true], page.Bands.Select(band => band.IsSelected));

        settings.ParametricBands = [.. settings.ParametricBands, Peak(400)];
        Assert.Equal(-1, page.SelectedBand);
        Assert.DoesNotContain(page.Bands, band => band.IsSelected);
    }
}