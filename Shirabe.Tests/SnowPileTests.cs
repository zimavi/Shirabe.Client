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

    private static double Area(SnowPile pile) => pile.Heights.ToArray().Sum() * pile.Width / pile.Heights.Length;

    private static List<Clump> Shake(SnowPile pile, double strength, double direction = 0, double seconds = 0.4)
    {
        var fallen = new List<Clump>();
        for (var done = 0.0; done < seconds - 1e-9; done += 0.05) pile.Shake(strength, direction, 0.05, fallen);
        return fallen;
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(-1)]
    public void Shaken_hard_most_of_the_snow_comes_down(double direction)
    {
        var pile = Full(300);
        var before = Area(pile);

        var fallen = Shake(pile, 1, direction);

        Assert.InRange(Area(pile), 0, before * 0.2);
        // What left the ledge is in the lumps, but for what is still too little to fall.
        Assert.InRange(fallen.Sum(clump => clump.Area), (before - Area(pile)) * 0.7, before - Area(pile) + 1e-6);
        Assert.All(fallen, clump => Assert.InRange(clump.X, 0, 300));
        Assert.All(pile.Heights.ToArray(), height => Assert.InRange(height, 0, 10));
    }

    [Fact]
    public void A_gentle_shake_takes_less_than_a_hard_one_and_none_takes_nothing()
    {
        var gentle = Full(300);
        var hard = Full(300);
        var untouched = Full(300);

        Shake(gentle, 0.2);
        Shake(hard, 1);
        Assert.Empty(Shake(untouched, 0));

        Assert.True(Area(gentle) > Area(hard));
        Assert.Equal(Area(Full(300)), Area(untouched), 6);
    }

    [Fact]
    public void The_snow_slides_the_way_it_is_pushed()
    {
        // Piles made alike and shaken alike, but for the way.
        static double Middle(double direction)
        {
            var pile = On(300);
            pile.Grow(10);
            Shake(pile, 0.5, direction, seconds: 0.2);
            var heights = pile.Heights.ToArray();
            return heights.Select((height, i) => height * pile.ColumnCenter(i)).Sum() / heights.Sum();
        }

        Assert.True(Middle(1) > Middle(-1));
    }

    [Fact]
    public void A_ledge_shaken_long_enough_is_bare_and_collects_snow_again()
    {
        var pile = Full(300);

        Shake(pile, 1, seconds: 5);

        Assert.True(pile.IsEmpty);
        Assert.True(pile.Grow(1));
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

    [Theory]
    [InlineData(0, 16)]
    [InlineData(16, 0)]
    [InlineData(150, 0)]
    [InlineData(300, 16)]
    public void The_ledge_follows_rounded_corners(double x, double drop) =>
        Assert.Equal(drop, SnowCap.Drop(x, 300, 16), 6);
}