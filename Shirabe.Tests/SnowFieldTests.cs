using Shirabe.Client.Christmas;

using Xunit;

namespace Shirabe.Tests;

public class SnowFieldTests
{
    [Fact]
    public void Each_thing_keeps_its_own_pile_even_beside_an_equal_one()
    {
        var field = new SnowField();
        var album = new object[] { new Thing("a"), new Thing("a") };

        Assert.Same(field.PileFor(album[0]), field.PileFor(album[0]));
        Assert.NotSame(field.PileFor(album[0]), field.PileFor(album[1]));
    }

    [Fact]
    public void A_thing_has_been_in_the_snow_from_the_start_but_a_new_ledge_is_bare()
    {
        var field = new SnowField();
        field.Step(60);

        Assert.Equal(0, field.PileFor(new Thing("a")).GrownUntil);
        Assert.Equal(60, field.NewPile().GrownUntil);
    }

    [Fact]
    public void Clearing_forgets_the_piles_and_the_time()
    {
        var field = new SnowField();
        var thing = new Thing("a");
        var pile = field.PileFor(thing);
        field.Step(60);

        field.Clear();

        Assert.Equal(0, field.Now);
        Assert.NotSame(pile, field.PileFor(thing));
    }

    private sealed record Thing(string Name);
}