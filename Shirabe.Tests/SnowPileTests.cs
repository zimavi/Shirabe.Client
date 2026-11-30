using Shirabe.Client.Christmas;

using Xunit;

namespace Shirabe.Tests;

public class SnowPileTests
{
    private static SnowPile On(double width, double depth = 10)
    {
        var pile = new SnowPile(new Random(1));
        pile.Resize(width, depth);
        return pile;
    }

    private static SnowPile Full(double width)
    {
        var pile = On(width);
        pile.Grow(1000);
        return pile;
    }

    [Fact]
    public void A_new_ledge_is_bare_and_snow_gathers_on_it()
    {
        var pile = On(300);
        Assert.True(pile.IsEmpty);
        Assert.All(pile.Heights.ToArray(), height => Assert.Equal(0, height));

        Assert.True(pile.Grow(1));
        var early = pile.Heights.ToArray().Sum();
        pile.Grow(1);

        Assert.False(pile.IsEmpty);
        Assert.True(pile.Heights.ToArray().Sum() > early);
    }

    [Fact]
    public void A_pile_never_gets_higher_than_its_depth_and_then_stays_as_it_is()
    {
        var pile = Full(300);

        Assert.All(pile.Heights.ToArray(), height => Assert.InRange(height, 0, 10));
        Assert.False(pile.Grow(1));
    }

    [Fact]
    public void The_snow_thins_out_at_both_ends()
    {
        var heights = Full(300).Heights.ToArray();
        var middle = heights[20..^20].Min();

        Assert.True(heights[0] < middle);
        Assert.True(heights[^1] < middle);
    }

    [Fact]
    public void A_resize_keeps_the_snow_within_the_new_ledge()
    {
        var pile = Full(300);

        pile.Resize(900, 10);

        Assert.False(pile.IsEmpty);
        Assert.InRange(pile.ColumnCenter(pile.Heights.Length - 1), 890, 900);
        Assert.True(pile.Heights[pile.Heights.Length / 2] > 0);
        Assert.All(pile.Heights.ToArray(), height => Assert.InRange(height, 0, 10));
    }

    [Fact]
    public void A_ledge_without_width_holds_nothing()
    {
        var pile = Full(300);

        pile.Resize(0, 10);

        Assert.True(pile.IsEmpty);
        Assert.False(pile.Grow(1));
    }

    [Fact]
    public void A_pile_catches_up_with_the_time_it_was_not_looked_at()
    {
        var pile = On(300);

        Assert.True(pile.GrowTo(1000));
        Assert.Equal(1000, pile.GrownUntil);
        Assert.Equal(Full(300).Heights.ToArray(), pile.Heights.ToArray());
    }

    [Fact]
    public void Looking_twice_at_the_same_time_adds_nothing()
    {
        var pile = On(300);
        pile.GrowTo(1);
        var version = pile.Version;

        Assert.False(pile.GrowTo(1));
        Assert.Equal(version, pile.Version);
    }

    [Fact]
    public void A_pile_without_a_ledge_yet_loses_no_time()
    {
        var pile = new SnowPile(new Random(1));

        pile.GrowTo(1000);
        pile.Resize(300, 10);

        Assert.True(pile.GrowTo(1000));
    }

    [Fact]
    public void Cleared_snow_is_gone_and_can_gather_again()
    {
        var pile = Full(300);

        pile.Clear();

        Assert.True(pile.IsEmpty);
        Assert.All(pile.Heights.ToArray(), height => Assert.Equal(0, height));
        Assert.True(pile.Grow(1));
    }
}