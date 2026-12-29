using Avalonia;

using Shirabe.Client.Views;

using Xunit;

namespace Shirabe.Tests;

public class BaselineWrapPanelTests
{
    [Fact]
    public void Words_of_a_line_stand_on_one_baseline_and_what_does_not_fit_starts_the_next()
    {
        var (size, places) = BaselineWrapPanel.Flow(
        [
            (new Size(40, 30), 24), // a taller font, its baseline lower
            (new Size(40, 24), 18),
            (new Size(40, 24), 18),
        ], 100);

        Assert.Equal([new Rect(0, 0, 40, 30), new Rect(40, 6, 40, 24), new Rect(0, 30, 40, 24)], places);
        Assert.Equal(new Size(80, 54), size);
    }

    [Fact]
    public void A_line_is_as_high_as_the_most_above_and_the_most_below_its_baseline()
    {
        var (size, places) = BaselineWrapPanel.Flow([(new Size(10, 20), 18), (new Size(10, 20), 12)], 100);

        Assert.Equal([0d, 6], places.Select(p => p.Y));
        Assert.Equal(26, size.Height);
    }

    [Fact]
    public void A_word_wider_than_the_line_gets_one_to_itself()
    {
        var (size, places) = BaselineWrapPanel.Flow([(new Size(150, 20), 15), (new Size(20, 20), 15)], 100);

        Assert.Equal([new Rect(0, 0, 150, 20), new Rect(0, 20, 20, 20)], places);
        Assert.Equal(new Size(150, 40), size);
    }

    [Fact]
    public void Centred_lines_each_stand_in_the_middle()
    {
        (Size, double) word = (new Size(40, 10), 8);
        var places = BaselineWrapPanel.Flow([word, word, word], 100, centred: true).Places;

        Assert.Equal([10, 50, 30], places.Select(p => p.X));
    }
}