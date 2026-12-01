using Avalonia;

using Shirabe.Client.Christmas;

using Xunit;

namespace Shirabe.Tests;

public class ShakeDetectorTests
{
    private readonly ShakeDetector _detector = ShakeDetector.ForLedge();

    // Moves at a steady speed for half a second and tells the last answer.
    private (double Strength, double Direction) Move(double x, double y, double step = 1.0 / 30)
    {
        var last = (0.0, 0.0);
        for (var time = 0.0; time < 0.5; time += step)
            last = _detector.Sample(new Point(x * time, y * time), time);
        return last;
    }

    [Theory]
    [InlineData(0)]
    [InlineData(400)]
    public void Standing_or_moving_calmly_shakes_nothing(double speed) => Assert.Equal(0, Move(0, speed).Strength);

    [Theory]
    [InlineData(1.0 / 30)]
    [InlineData(1.0 / 15)]
    public void The_faster_the_movement_the_harder_the_shake(double step)
    {
        var some = Move(0, 1300, step).Strength;
        _detector.Reset();
        var full = Move(0, 3000, step).Strength;

        Assert.InRange(some, 0.3, 0.7);
        Assert.Equal(1, full);
    }

    [Fact]
    public void Loose_things_slide_against_a_sideways_movement_and_neither_way_on_a_vertical_one()
    {
        Assert.Equal(-1, Move(2000, 0).Direction);
        _detector.Reset();
        Assert.Equal(1, Move(-2000, 0).Direction);
        _detector.Reset();
        Assert.Equal(0, Move(0, 2000).Direction);
    }

    [Fact]
    public void One_notch_of_the_mouse_wheel_shakes_nothing()
    {
        _detector.Sample(new Point(0, 0), 0);

        Assert.Equal(0, _detector.Sample(new Point(0, 50), 1.0 / 30).Strength);
    }

    [Fact]
    public void A_leap_a_pause_or_a_reset_is_not_a_movement()
    {
        _detector.Sample(new Point(0, 0), 0);
        Assert.Equal(0, _detector.Sample(new Point(0, 900), 0.03).Strength);
        Assert.Equal(0, _detector.Sample(new Point(0, 1200), 2).Strength);
        _detector.Reset();
        Assert.Equal(0, _detector.Sample(new Point(0, 1500), 2.03).Strength);
    }

    [Fact]
    public void A_window_that_jumps_is_shaken_once_and_moderately()
    {
        var window = ShakeDetector.ForWindow();
        window.Sample(new Point(0, 0), 0);

        Assert.Equal((0.5, -1), window.Sample(new Point(900, 0), 0.03));
        Assert.Equal(0, window.Sample(new Point(900, 0), 0.06).Strength);
    }

    [Fact]
    public void A_resize_shakes_by_its_speed_and_one_in_one_go_moderately()
    {
        Assert.Equal(0, ShakeDetector.Resize(5, 1.0 / 30));
        Assert.InRange(ShakeDetector.Resize(30, 1.0 / 30), 0.3, 0.8);
        Assert.Equal(1, ShakeDetector.Resize(100, 1.0 / 30));
        Assert.Equal(0.5, ShakeDetector.Resize(800, 1.0 / 30));
    }
}