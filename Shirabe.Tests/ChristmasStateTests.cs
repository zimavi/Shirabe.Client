using Shirabe.Client.Christmas;
using Shirabe.Client.Services;

using Xunit;

namespace Shirabe.Tests;

public class ChristmasStateTests
{
    private static readonly DateOnly December = new(2026, 12, 24);
    private static readonly DateOnly July = new(2026, 7, 1);

    [Theory]
    [InlineData(2026, 11, 30, false)]
    [InlineData(2026, 12, 1, true)]
    [InlineData(2026, 12, 31, true)]
    [InlineData(2027, 1, 1, true)]
    [InlineData(2027, 1, 7, true)]
    [InlineData(2027, 1, 8, false)]
    public void The_season_runs_from_the_first_of_December_to_the_seventh_of_January(int year, int month, int day,
        bool expected) =>
        Assert.Equal(expected, new ChristmasState(new AppSettings(), new DateOnly(year, month, day)).IsActive);

    [Fact]
    public void The_users_choice_wins_over_the_calendar()
    {
        Assert.True(new ChristmasState(new AppSettings { Christmas = ChristmasMode.On }, July).IsActive);
        Assert.False(new ChristmasState(new AppSettings { Christmas = ChristmasMode.Off }, December).IsActive);
    }

    [Fact]
    public void The_colours_apply_only_while_the_mode_is_on_and_they_are_wanted()
    {
        var settings = new AppSettings();
        var state = new ChristmasState(settings, December);
        Assert.True(state.IsThemed);

        settings.ChristmasTheme = false;
        Assert.False(state.IsThemed);
        Assert.True(state.IsActive);

        settings.ChristmasTheme = true;
        settings.Christmas = ChristmasMode.Off;
        Assert.False(state.IsThemed);
    }

    [Fact]
    public void It_snows_only_while_the_mode_is_on_the_snow_is_wanted_and_motion_is_not_reduced()
    {
        var settings = new AppSettings();
        var state = new ChristmasState(settings, December);
        Assert.True(state.IsSnowing);

        settings.ChristmasSnow = false;
        Assert.False(state.IsSnowing);
        Assert.True(state.AllowsSnow); // the switch stays usable

        settings.ChristmasSnow = true;
        settings.ReduceMotion = true;
        Assert.False(state.IsSnowing);
        Assert.False(state.AllowsSnow);
        Assert.True(state.IsThemed); // colours are not motion

        settings.ReduceMotion = false;
        settings.Christmas = ChristmasMode.Off;
        Assert.False(state.IsSnowing);
    }

    [Fact]
    public void It_sounds_only_when_asked_to_and_while_the_mode_is_on()
    {
        var settings = new AppSettings();
        var state = new ChristmasState(settings, December);
        Assert.False(state.IsSounding);

        settings.ChristmasSounds = true;
        settings.ReduceMotion = true;
        Assert.True(state.IsSounding); // sound is not motion

        settings.Christmas = ChristmasMode.Off;
        Assert.False(state.IsSounding);
    }

    [Fact]
    public void A_changed_setting_is_announced()
    {
        var settings = new AppSettings();
        var state = new ChristmasState(settings, July);
        var changed = new List<string?>();
        state.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        settings.Christmas = ChristmasMode.On;

        Assert.Equal(
            [
                nameof(ChristmasState.IsActive), nameof(ChristmasState.IsThemed), nameof(ChristmasState.AllowsSnow),
                nameof(ChristmasState.IsSnowing), nameof(ChristmasState.IsSounding),
            ],
            changed);
    }
}