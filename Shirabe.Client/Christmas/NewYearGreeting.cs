using Shirabe.Client.Localization;
using Shirabe.Client.ViewModels;

namespace Shirabe.Client.Christmas;

/// <summary>
/// Wishes a happy new year to someone who has Shirabe open as the local clock passes into one. Starting the app later
/// shows nothing.
/// </summary>
public sealed class NewYearGreeting
{
    private readonly NotificationCenter _notifications;
    private readonly Func<bool> _wanted;
    private readonly TimeProvider _time;
    private int _year; // the latest seen, so a clock set back and forth does not greet twice

    /// <param name="wanted">Whether the greeting is welcome, asked at the moment it is due.</param>
    public NewYearGreeting(NotificationCenter notifications, Func<bool> wanted, TimeProvider time)
    {
        _notifications = notifications;
        _wanted = wanted;
        _time = time;
        _year = time.GetLocalNow().Year;
    }

    /// <summary>Looks at the clock; call it every second or so, on the UI thread.</summary>
    public void Check()
    {
        var now = _time.GetLocalNow();
        if (now.Year <= _year) return;

        _year = now.Year;
        // On the day itself: a computer that slept for a week over midnight does not greet when it wakes.
        if (now is not { Month: 1, Day: 1 } || !_wanted()) return;

        _notifications.Show(Loc.Get("NewYear_Title"), Loc.Get("NewYear_Message", now.Year)).Signature =
            Loc.Get("NewYear_Signature");
    }
}