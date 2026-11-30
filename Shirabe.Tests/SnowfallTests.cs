using Shirabe.Client.Christmas;

using Xunit;

namespace Shirabe.Tests;

public class SnowfallTests
{
    private static Snowfall Over(double width, double height)
    {
        var snow = new Snowfall(new Random(1));
        snow.Resize(width, height);
        return snow;
    }

    [Fact]
    public void The_number_of_flakes_follows_the_area_up_to_a_limit()
    {
        Assert.Equal(0, Over(0, 0).Flakes.Length);
        Assert.InRange(Over(300, 300).Flakes.Length, 1, Snowfall.MaxFlakes - 1);
        Assert.Equal(Snowfall.MaxFlakes, Over(3840, 2160).Flakes.Length);
    }

    [Fact]
    public void The_first_flakes_start_above_the_area()
    {
        foreach (var flake in Over(900, 560).Flakes) Assert.True(flake.Y <= 0);
    }

    [Fact]
    public void Flakes_fall()
    {
        var snow = Over(900, 560);
        var before = snow.Flakes.ToArray();

        snow.Step(0.1);

        for (var i = 0; i < before.Length; i++) Assert.True(snow.Flakes[i].Y > before[i].Y);
    }

    [Fact]
    public void A_flake_that_leaves_comes_back_and_none_stray_off_the_sides()
    {
        var snow = Over(900, 560);

        for (var i = 0; i < 3000; i++) snow.Step(0.1); // far longer than the fall takes

        foreach (var flake in snow.Flakes)
        {
            Assert.InRange(flake.X, 0, 900);
            Assert.InRange(flake.Y, -Snowfall.MaxRadius, 560 + Snowfall.MaxRadius);
        }
    }

    [Fact]
    public void A_resize_spreads_the_flakes_over_the_new_width()
    {
        var snow = Over(900, 560);
        var x = snow.Flakes[0].X;

        snow.Resize(450, 560);

        Assert.Equal(x / 2, snow.Flakes[0].X, 6);
        foreach (var flake in snow.Flakes) Assert.InRange(flake.X, 0, 450);
    }

    [Fact]
    public void Cleared_snow_starts_again_from_above()
    {
        var snow = Over(900, 560);
        for (var i = 0; i < 100; i++) snow.Step(0.1);

        snow.Clear();
        Assert.Equal(0, snow.Flakes.Length);
        snow.Resize(900, 560);

        foreach (var flake in snow.Flakes) Assert.True(flake.Y <= 0);
    }
}