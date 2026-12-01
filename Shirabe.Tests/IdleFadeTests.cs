using Shirabe.Client.Immersive;

using Xunit;

namespace Shirabe.Tests;

public class IdleFadeTests
{
    private static TimeSpan At(double seconds) => TimeSpan.FromSeconds(seconds);

    [Fact]
    public void It_is_idle_three_seconds_after_the_last_thing_done()
    {
        var idle = new IdleFade();
        idle.Activity(At(10));

        Assert.False(idle.IsIdle(At(12.9), held: false));
        Assert.True(idle.IsIdle(At(13), held: false));

        idle.Activity(At(14));
        Assert.False(idle.IsIdle(At(15), held: false));
    }

    [Fact]
    public void While_held_it_is_not_and_the_delay_starts_over_afterwards()
    {
        var idle = new IdleFade();
        idle.Activity(At(0));

        Assert.False(idle.IsIdle(At(60), held: true));
        Assert.False(idle.IsIdle(At(62), held: false));
        Assert.True(idle.IsIdle(At(63), held: false));
    }
}