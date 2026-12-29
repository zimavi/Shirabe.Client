using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

using Shirabe.Client.Localization;
using Shirabe.Client.Services;
using Shirabe.Core.Library;

namespace Shirabe.Client.ViewModels;

/// <summary>A month or year that has plays, as the list of periods names it.</summary>
public sealed record RewindChoice(RewindPeriod Period, string Name)
{
    public override string ToString() => Name;
}

/// <summary>One bar of a chart. <paramref name="Description"/> is what a screen reader and the tooltip say.</summary>
public sealed record RewindBar(string Label, string Description, int Value, double Height);

/// <param name="Level">0 for no plays, else 1 to 4 by how close it comes to the most played hour.</param>
public sealed record RewindCell(string Description, int Level)
{
    /// <summary>How solid the accent colour is over the empty square.</summary>
    public double Strength => Level switch { 0 => 0, 1 => 0.3, 2 => 0.5, 3 => 0.75, _ => 1 };
}

public sealed record RewindWeekRow(string Day, IReadOnlyList<RewindCell> Hours);

/// <summary>The recap of what was listened to in a month or a year.</summary>
public partial class RewindViewModel(ILibrary library, IPlayHistory history, AppSettings settings,
    IFilePicker? picker = null, IFolderPicker? folderPicker = null) : ViewModelBase
{
    private const double TallestBar = 96;
    private const int OnCard = 5;

    private IReadOnlyList<Listen> _listens = [];
    private IReadOnlyList<TrackSummary> _tracks = [];
    private IReadOnlyList<AlbumSummary> _albums = [];

    /// <summary>Where "back" leads.</summary>
    public Func<Task>? Return { get; set; }

    public event EventHandler? HistorySettingsRequested;

    /// <summary>Newest first: each year, then its months.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<RewindChoice> Periods { get; private set; } = [];

    [ObservableProperty]
    public partial RewindChoice? Selected { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasRecap), nameof(ListenedText), nameof(TimelineBars), nameof(HourBars),
        nameof(WeekRows),
        nameof(IsByDay), nameof(Highlights), nameof(PersonalityName), nameof(PersonalityText),
        nameof(HasDiscoveries), nameof(NewSongs), nameof(NewArtists))]
    public partial Rewind? Recap { get; private set; }

    public bool HasRecap => Recap is not null;

    [ObservableProperty]
    public partial bool IsEmpty { get; private set; }

    [ObservableProperty]
    public partial bool IsHistoryOff { get; private set; }

    [ObservableProperty]
    public partial string? ErrorMessage { get; private set; }

    public string ListenedText => Recap is { } recap
        ? Loc.Get("Rewind_Duration", (int)recap.Listened.TotalHours, recap.Listened.Minutes)
        : "";

    /// <summary>The busiest day and the rest; empty when there is nothing to single out.</summary>
    public IReadOnlyList<RewindFact> Highlights
    {
        get
        {
            if (Recap is not { BusiestDay: { } busiest } recap) return [];

            List<RewindFact> facts =
            [
                new(Loc.Get("Rewind_BusiestDay"), $"{Day(busiest.Date)}\n{PlayCount(busiest.Plays)}"),
                .. SessionAndRepeat(recap),
            ];
            if (recap.Previous is { } previous)
                facts.Add(new(Loc.Get("Rewind_Compared"), Change(recap.Plays - previous.Plays)));
            return facts;
        }
    }

    public string? PersonalityName => Recap?.Personality is { } p ? Loc.Get($"Rewind_{p}") : null;

    public string? PersonalityText => Recap?.Personality is { } p ? Loc.Get($"Rewind_{p}Text") : null;

    public bool HasDiscoveries => Recap?.Discoveries is { SongCount: > 0 } or { ArtistCount: > 0 };

    public IReadOnlyList<RewindItem> NewSongs => [.. Recap?.Discoveries?.Songs.Take(OnCard) ?? []];

    public IReadOnlyList<RewindItem> NewArtists => [.. Recap?.Discoveries?.Artists.Take(OnCard) ?? []];

    public bool IsByDay => Selected?.Period.Month is not null;

    public IReadOnlyList<RewindBar> TimelineBars
    {
        get
        {
            if (Recap is null) return [];

            var months = Loc.Instance.InUse.DateTimeFormat.AbbreviatedMonthNames;
            return Bars(Recap.Timeline, i => IsByDay ? $"{i + 1}" : months[i]);
        }
    }

    public IReadOnlyList<RewindWeekRow> WeekRows
    {
        get
        {
            if (Recap is not { } recap) return [];

            var format = Loc.Instance.InUse.DateTimeFormat;
            var most = Math.Max(1, recap.WeekHours.Max());
            return
            [
                .. Enumerable.Range(0, 7).Select(row =>
                {
                    var day = ((int)format.FirstDayOfWeek + row) % 7;
                    return new RewindWeekRow(format.AbbreviatedDayNames[day],
                    [
                        .. Enumerable.Range(0, 24).Select(hour =>
                        {
                            var plays = recap.WeekHours[day * 24 + hour];
                            return new RewindCell(
                                Loc.Get("Rewind_HourCell", format.DayNames[day], hour, plays),
                                (4 * plays + most - 1) / most);
                        }),
                    ]);
                }),
            ];
        }
    }

    public IReadOnlyList<int> HourLabels { get; } = [.. Enumerable.Range(0, 24)];

    public IReadOnlyList<RewindBar> HourBars => Recap is null ? [] : Bars(Recap.Hours, i => $"{i}");

    // shortcut: reads the whole history and library on each visit; query by period when that gets noticeable
    public async Task LoadAsync()
    {
        Story = null; // a visit starts on the page
        IsHistoryOff = !settings.KeepPlayHistory;
        try
        {
            var plays = await history.GetPlaysAsync(DateTimeOffset.MinValue);
            _tracks = await library.GetTracksAsync();
            _albums = await library.GetAlbumsAsync();
            _listens =
            [
                .. plays.Select(p => new Listen(p.StartedAt, p.Artist, p.Title, p.Album, p.RecordingId, p.Listened))
            ];
            ErrorMessage = null;
        }
        catch (Exception ex)
        {
            _listens = [];
            ErrorMessage = Loc.Get("Songs_LoadFailed", ex.Message);
        }

        var before = Selected?.Period;
        Periods = [.. Choices(_listens)];
        Selected = Periods.FirstOrDefault(c => c.Period == before) ?? Periods.FirstOrDefault();
        IsEmpty = Periods.Count == 0 && ErrorMessage is null;
        Rebuild(); // the same choice as before raises no change, and the plays may be new
    }

    private static string FileName(RewindPeriod period) =>
        $"Shirabe Rewind {period.Year}" + (period.Month is { } month ? $"-{month:00}" : "");

    partial void OnSelectedChanged(RewindChoice? value) => Rebuild();

    private void Rebuild() =>
        Recap = Selected is { } choice ? Rewind.Build(choice.Period, _listens, _tracks, _albums) : null;

    private static IEnumerable<RewindChoice> Choices(IReadOnlyList<Listen> listens)
    {
        var culture = Loc.Instance.InUse;
        var months = listens.Select(l => (l.StartedAt.Year, l.StartedAt.Month)).Distinct();
        foreach (var year in months.GroupBy(m => m.Year).OrderByDescending(g => g.Key))
        {
            yield return new RewindChoice(new RewindPeriod(year.Key), $"{year.Key}");
            foreach (var (_, month) in year.OrderByDescending(m => m.Month))
                yield return new RewindChoice(new RewindPeriod(year.Key, month),
                    new DateTime(year.Key, month, 1).ToString("Y", culture));
        }
    }

    private static IReadOnlyList<RewindBar> Bars(IReadOnlyList<int> counts, Func<int, string> label)
    {
        var most = Math.Max(1, counts.Max());
        return [.. counts.Select((n, i) => new RewindBar(label(i), $"{label(i)}: {n}", n, TallestBar * n / most))];
    }

    [RelayCommand]
    private Task BackAsync() => Return?.Invoke() ?? Task.CompletedTask;

    [RelayCommand]
    private void OpenHistorySettings() => HistorySettingsRequested?.Invoke(this, EventArgs.Empty);
}