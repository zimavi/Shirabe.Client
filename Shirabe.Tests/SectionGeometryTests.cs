using Shirabe.Client.Views;

using Xunit;

namespace Shirabe.Tests;

public class SectionGeometryTests
{
    // A 214 px bar: the thumb's centre travels 200 px, 7 px in from each end.
    private const double Width = 214;
    private const double Length = 100;

    [Theory]
    [InlineData(0, 7)]
    [InlineData(50, 107)]
    [InlineData(100, 207)]
    [InlineData(250, 207)] // past the end
    public void A_time_is_placed_where_the_sliders_thumb_would_be(double seconds, double x) =>
        Assert.Equal(x, SectionGeometry.XOf(seconds, Width, Length));

    [Theory]
    [InlineData(7, 0)]
    [InlineData(107, 50)]
    [InlineData(207, 100)]
    [InlineData(-30, 0)]
    [InlineData(500, 100)]
    public void A_place_is_read_back_as_a_time_inside_the_song(double x, double seconds) =>
        Assert.Equal(seconds, SectionGeometry.SecondsAt(x, Width, Length));

    [Fact]
    public void A_time_is_rounded_to_ten_milliseconds() =>
        Assert.Equal(33.33, SectionGeometry.SecondsAt(7 + 200 / 3d, Width, Length));

    [Fact]
    public void Nothing_loaded_or_no_room_gives_zero()
    {
        Assert.Equal(0, SectionGeometry.SecondsAt(100, Width, 0));
        Assert.Equal(0, SectionGeometry.SecondsAt(100, 10, Length));
    }

    [Fact]
    public void An_end_moves_freely_but_stops_one_second_short_of_the_other()
    {
        Assert.Equal((20d, 60d), SectionGeometry.MoveEnd(start: true, 10, 60, 20, Length));
        Assert.Equal((59d, 60d), SectionGeometry.MoveEnd(start: true, 10, 60, 75, Length)); // dragged past the other end
        Assert.Equal((0d, 60d), SectionGeometry.MoveEnd(start: true, 10, 60, -5, Length));
        Assert.Equal((10d, 80d), SectionGeometry.MoveEnd(start: false, 10, 60, 80, Length));
        Assert.Equal((10d, 11d), SectionGeometry.MoveEnd(start: false, 10, 60, 3, Length));
        Assert.Equal((10d, 100d), SectionGeometry.MoveEnd(start: false, 10, 60, 400, Length));
    }

    [Fact]
    public void A_range_is_drawn_from_where_the_drag_began_in_either_direction()
    {
        Assert.Equal((10d, 30d), SectionGeometry.Between(10, 30));
        Assert.Equal((10d, 30d), SectionGeometry.Between(30, 10));
    }

    [Fact]
    public void A_range_under_a_second_is_not_usable()
    {
        Assert.True(SectionGeometry.IsUsable((10, 11)));
        Assert.False(SectionGeometry.IsUsable((10, 10.5)));
        Assert.False(SectionGeometry.IsUsable((10, 10)));
    }
}