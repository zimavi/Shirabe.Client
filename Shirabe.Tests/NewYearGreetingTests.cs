using Shirabe.Client.Christmas;
using Shirabe.Client.ViewModels;

using Xunit;

namespace Shirabe.Tests;

public class NewYearGreetingTests
{
    private readonly NotificationCenter _notifications = new();
    private readonly Clock _clock = new() { Now = At(2026, 12, 31, 23, 59, 59) };
    private bool _wanted = true;

    private NewYearGreeting Greeting() => new(_notifications, () => _wanted, _clock);

    private static DateTimeOffset At(int year, int month, int day, int hour = 0, int minute = 0, int second = 0) =>
        new(year, month, day, hour, minute, second, TimeSpan.Zero);

    [Fact]
    public void Midnight_brings_one_greeting_naming_the_new_year()
    {
        var greeting = Greeting();
        greeting.Check();
        Assert.Empty(_notifications.Items);

        _clock.Now = At(2027, 1, 1);
        greeting.Check();
        greeting.Check();

        var shown = Assert.Single(_notifications.Items);
        Assert.Equal("Happy New Year!", shown.Title);
        Assert.Contains("in 2027.\n", shown.Message.ReplaceLineEndings("\n"));
        Assert.True(shown.HasSignature);
        Assert.Contains("zimavi", shown.Signature);
    }

    [Fact]
    public void The_local_time_zone_decides_when_the_year_begins()
    {
        _clock.Zone = TimeZoneInfo.CreateCustomTimeZone("test", TimeSpan.FromHours(2), "test", "test");
        _clock.Now = At(2026, 12, 31, 21, 59);
        var greeting = Greeting();

        _clock.Now = At(2026, 12, 31, 22); // midnight two hours east of Greenwich
        greeting.Check();

        Assert.Single(_notifications.Items);
    }

    [Fact]
    public void Starting_after_midnight_greets_nobody()
    {
        _clock.Now = At(2027, 1, 1, 0, 5);
        var greeting = Greeting();

        greeting.Check();

        Assert.Empty(_notifications.Items);
    }

    [Fact]
    public void Waking_up_days_later_greets_nobody()
    {
        var greeting = Greeting();

        _clock.Now = At(2027, 1, 3, 9);
        greeting.Check();

        Assert.Empty(_notifications.Items);
    }

    [Fact]
    public void A_clock_set_back_and_forth_does_not_greet_twice()
    {
        var greeting = Greeting();
        _clock.Now = At(2027, 1, 1);
        greeting.Check();

        _clock.Now = At(2026, 12, 31, 23, 59);
        greeting.Check();
        _clock.Now = At(2027, 1, 1, 0, 1);
        greeting.Check();

        Assert.Single(_notifications.Items);
    }

    [Fact]
    public void Nothing_is_shown_when_it_is_not_wanted()
    {
        var greeting = Greeting();
        _wanted = false;

        _clock.Now = At(2027, 1, 1);
        greeting.Check();

        Assert.Empty(_notifications.Items);
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; }

        public TimeZoneInfo Zone { get; set; } = TimeZoneInfo.Utc;

        public override TimeZoneInfo LocalTimeZone => Zone;

        public override DateTimeOffset GetUtcNow() => Now;
    }
}