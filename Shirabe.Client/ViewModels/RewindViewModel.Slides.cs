using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

using Shirabe.Client.Localization;
using Shirabe.Core.Library;

namespace Shirabe.Client.ViewModels;

public partial class RewindViewModel
{
    /// <summary>The slides over the page, or null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsPageShown))]
    public partial RewindStoryViewModel? Story { get; private set; }

    public bool IsPageShown => Story is null;

    [RelayCommand]
    private void PlayStory()
    {
        if (Recap is not { Plays: > 0 } recap || Selected is not { } choice) return;

        var story = new RewindStoryViewModel(Slides(recap, choice.Name), !settings.ReduceMotion, FileName(choice.Period),
            picker, folderPicker);
        story.Closed += (_, _) => Story = null;
        Story = story;
    }

    [RelayCommand]
    private void CloseStory() => Story = null;

    private static string PlayCount(int count) => Loc.Get("Rewind_PlayCount", count);

    private static string Duration(TimeSpan time) =>
        Loc.Get("Rewind_Duration", (int)time.TotalHours, time.Minutes);

    private static string Day(DateOnly date) => date.ToString("M", Loc.Instance.InUse);

    private static string Change(int plays) => plays.ToString("+0;-0;0", Loc.Instance.InUse);

    private static List<RewindFact> SessionAndRepeat(Rewind recap)
    {
        var facts = new List<RewindFact>();
        if (recap.LongestSession is { Plays: > 1 } session)
            facts.Add(new(Loc.Get("Rewind_Session"),
                $"{Duration(session.Length)}\n{Day(DateOnly.FromDateTime(session.StartedAt.DateTime))} · {PlayCount(session.Plays)}"));
        if (recap.Repeat is { } repeat)
            facts.Add(new(Loc.Get("Rewind_Repeat"),
                $"{repeat.Song.Name}\n{Day(repeat.Date)} · {PlayCount(repeat.Song.Plays)}"));
        return facts;
    }

    // What there is nothing to say about gets no slide.
    private List<RewindSlide> Slides(Rewind recap, string period)
    {
        var culture = Loc.Instance.InUse;
        var slides = new List<RewindSlide>();

        void Add(string heading, string big, Func<RewindSlide, RewindSlide>? fill = null)
        {
            var slide = new RewindSlide(slides.Count % 4, Loc.Get(heading), big);
            slides.Add(fill?.Invoke(slide) ?? slide);
        }

        static RewindFact Fact(string label, object value) => new(Loc.Get(label), value.ToString()!);
        static IReadOnlyList<RewindItem> Best(IReadOnlyList<RewindItem> items) => [.. items.Take(OnCard)];

        string[] covers = [.. recap.Albums.Concat(recap.Songs).Select(i => i.ArtworkPath).OfType<string>().Distinct()];
        // Repeated to twelve, so that a few covers still fill the wall.
        string[] collage = covers.Length == 0 ? [] : [.. Enumerable.Range(0, 12).Select(i => covers[i % covers.Length])];
        RewindFact[] totals =
        [
            Fact("Rewind_Plays", recap.Plays), Fact("Rewind_TimeListened", ListenedText),
            Fact("Nav_Songs", recap.SongCount), Fact("Nav_Artists", recap.ArtistCount),
        ];

        Add("Rewind_Title", period,
            slide => slide with { Caption = Loc.Get("Rewind_Intro"), Facts = totals, Collage = collage });

        Add("Rewind_Plays", $"{recap.Plays}", slide => slide with
        {
            Caption = $"{Loc.Get("Rewind_TimeListened")}: {ListenedText}",
            Facts =
            [
                Fact("Rewind_DaysPlayed", recap.DaysPlayed),
                Fact("Rewind_PerDay", ((double)recap.Plays / recap.DaysPlayed).ToString("0.#", culture)),
                Fact("Rewind_Streak", recap.LongestStreak),
            ],
            BarsTitle = Loc.Get(IsByDay ? "Rewind_ByDay" : "Rewind_ByMonth"),
            Bars = TimelineBars,
        });

        foreach (var (top, span, one, list) in new[]
                 {
                     (recap.Songs, recap.TopSongSpan, "Rewind_TopSong", "Rewind_TopSongs"),
                     (recap.Artists, recap.TopArtistSpan, "Rewind_TopArtist", "Rewind_TopArtists"),
                     (recap.Albums, recap.TopAlbumSpan, "Rewind_TopAlbum", "Rewind_TopAlbums"),
                 })
        {
            if (top.Count == 0 || span is null) continue;

            var first = top[0];
            Add(one, first.Name, slide => slide with
            {
                Caption = first.Artist,
                HasCover = true,
                ArtworkPath = first.ArtworkPath,
                Facts =
                [
                    Fact("Rewind_Plays", first.Plays),
                    Fact("Rewind_Share", (100.0 * first.Plays / recap.Plays).ToString("0", culture) + "%"),
                    Fact("Rewind_DaysPlayed", span.Days),
                    Fact("Rewind_Between", span.First == span.Last
                        ? Day(span.First)
                        : $"{Day(span.First)} – {Day(span.Last)}"),
                ],
                RowsTitle = top.Count > 1 ? Loc.Get(list) : null,
                Rows = top.Count > 1 ? Best(top) : null,
            });
        }

        if (recap.BusiestDay is { } busiest)
        {
            Add("Rewind_BusiestDay", Day(busiest.Date), slide => slide with
            {
                Caption = PlayCount(busiest.Plays),
                Facts = SessionAndRepeat(recap),
                BarsTitle = Loc.Get("Rewind_ByHour"),
                Bars = HourBars,
            });
        }

        if (recap.Discoveries is { SongCount: > 0 } or { ArtistCount: > 0 })
        {
            var found = recap.Discoveries;
            Add("Rewind_NewSongs", $"{found.SongCount}", slide => slide with
            {
                Caption = $"{Loc.Get("Rewind_NewArtists")}: {found.ArtistCount}",
                RowsTitle = found.SongCount > 0 ? Loc.Get("Rewind_NewSongs") : null,
                Rows = found.SongCount > 0 ? Best(found.Songs) : null,
                MoreRowsTitle = found.ArtistCount > 0 ? Loc.Get("Rewind_NewArtists") : null,
                MoreRows = found.ArtistCount > 0 ? Best(found.Artists) : null,
            });
        }

        if (recap.Previous is { } previous)
            Add("Rewind_Compared", Change(recap.Plays - previous.Plays), slide => slide with
            {
                Facts =
                [
                    Fact("Rewind_Before", previous.Plays), Fact("Rewind_Plays", recap.Plays),
                    Fact("Rewind_TimeBefore", Duration(previous.Listened)),
                    Fact("Rewind_TimeListened", ListenedText),
                ],
            });

        if (recap.Personality is { } personality)
            Add("Rewind_Personality", Loc.Get($"Rewind_{personality}"), slide => slide with
            {
                Caption = Loc.Get($"Rewind_{personality}Text"),
                BarsTitle = Loc.Get("Rewind_ByHour"),
                Bars = HourBars,
            });

        // Everything on one picture, to keep or share.
        Add("Rewind_Title", period, slide => slide with
        {
            Facts = totals,
            RowsTitle = Loc.Get("Rewind_TopSongs"),
            Rows = Best(recap.Songs),
            MoreRowsTitle = Loc.Get("Rewind_TopArtists"),
            MoreRows = Best(recap.Artists),
            Collage = collage,
        });

        return slides;
    }
}