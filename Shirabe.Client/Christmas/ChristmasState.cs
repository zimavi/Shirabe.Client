using CommunityToolkit.Mvvm.ComponentModel;

using Shirabe.Client.Services;

namespace Shirabe.Client.Christmas;

/// <summary>When Christmas mode applies; the order is that of the drop-down list in the settings.</summary>
public enum ChristmasMode
{
    /// <summary>In season, see <see cref="ChristmasState.IsSeason"/>.</summary>
    Auto,
    On,
    Off,
}

/// <summary>
/// Whether Christmas mode is on right now, and which of its parts. Follows the settings while the app runs; the date
/// is the one it was made with.
/// </summary>
public sealed class ChristmasState : ObservableObject
{
    private readonly AppSettings _settings;
    private readonly bool _inSeason;

    public ChristmasState(AppSettings settings, DateOnly today)
    {
        _settings = settings;
        _inSeason = IsSeason(today);
        settings.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is not (nameof(AppSettings.Christmas) or nameof(AppSettings.ChristmasTheme)
                or nameof(AppSettings.ChristmasSnow) or nameof(AppSettings.ChristmasSounds)
                or nameof(AppSettings.ReduceMotion))) return;
            OnPropertyChanged(nameof(IsActive));
            OnPropertyChanged(nameof(IsThemed));
            OnPropertyChanged(nameof(AllowsSnow));
            OnPropertyChanged(nameof(IsSnowing));
            OnPropertyChanged(nameof(IsSounding));
        };
    }

    public bool IsActive => _settings.Christmas switch
    {
        ChristmasMode.On => true,
        ChristmasMode.Off => false,
        _ => _inSeason,
    };

    /// <summary>The festive colours stand in for the chosen theme.</summary>
    public bool IsThemed => IsActive && _settings.ChristmasTheme;

    /// <summary>The mode is on and nothing else forbids snow: "Reduce motion" does.</summary>
    public bool AllowsSnow => IsActive && !_settings.ReduceMotion;

    public bool IsSnowing => AllowsSnow && _settings.ChristmasSnow;

    public bool IsSounding => IsActive && _settings.ChristmasSounds;

    /// <summary>1 December to 7 January, both included.</summary>
    public static bool IsSeason(DateOnly date) => date.Month == 12 || date is { Month: 1, Day: <= 7 };

    /// <summary>A state that is only on when the user says "Always on": for callers that have no date, such as tests.</summary>
    public static ChristmasState OutOfSeason(AppSettings settings) => new(settings, new DateOnly(2000, 7, 1));
}