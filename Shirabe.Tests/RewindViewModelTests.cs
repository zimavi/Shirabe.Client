using Shirabe.Client.Services;
using Shirabe.Client.ViewModels;
using Shirabe.Core.Library;

using Xunit;

namespace Shirabe.Tests;

public class RewindViewModelTests
{
    private readonly FakeLibrary _library = new();
    private readonly PlayRecorderTests.History _history = new();
    private readonly AppSettings _settings = new();
    private readonly RewindViewModel _rewind;

    public RewindViewModelTests() => _rewind = new RewindViewModel(_library, _history, _settings);

    private Task Played(int year, int month) => _history.AddAsync(new Play(Guid.NewGuid(), Guid.NewGuid(),
        new DateTimeOffset(year, month, 3, 20, 0, 0, TimeSpan.Zero), TimeSpan.FromMinutes(90), default, "Song", null,
        null, null), TestContext.Current.CancellationToken);

    [Fact]
    public async Task OffersEachYearAndMonthWithPlaysNewestFirst()
    {
        await Played(2025, 12);
        await Played(2026, 1);
        await Played(2026, 3);

        await _rewind.LoadAsync();

        Assert.Equal(
            [new(2026), new(2026, 3), new(2026, 1), new(2025), new RewindPeriod(2025, 12)],
            _rewind.Periods.Select(c => c.Period));
        Assert.Equal(2, _rewind.Recap!.Plays);
        Assert.Equal("3 h 0 min", _rewind.ListenedText);
        Assert.Equal(12, _rewind.TimelineBars.Count);
    }

    [Fact]
    public async Task KeepsTheChosenPeriodAndCountsWhatCameSince()
    {
        await Played(2026, 3);
        await _rewind.LoadAsync();
        _rewind.Selected = _rewind.Periods[1];
        Assert.Equal(31, _rewind.TimelineBars.Count);

        await Played(2026, 3);
        await _rewind.LoadAsync();

        Assert.Equal(new RewindPeriod(2026, 3), _rewind.Selected!.Period);
        Assert.Equal(2, _rewind.Recap!.Plays);
    }

    [Fact]
    public async Task SavesOneSlideOrAllOfThemWithoutReplacingAnything()
    {
        var folder = Directory.CreateTempSubdirectory("shirabe-rewind-");
        try
        {
            var picker = new Picker { Path = "one.png" };
            var folders = new FakeFolderPicker { Choice = folder.FullName };
            var rewind = new RewindViewModel(_library, _history, _settings, picker, folders);
            await Played(2026, 3);
            await rewind.LoadAsync();
            rewind.Selected = rewind.Periods[1];
            rewind.PlayStoryCommand.Execute(null);
            var story = rewind.Story!;
            var written = new List<string>();
            void Write(RewindSlide slide, string path)
            {
                Assert.True(story.IsPaused);
                written.Add(Path.GetFileName(path));
                if (Path.IsPathRooted(path)) File.WriteAllText(path, "");
            }

            await story.SaveSlideAsync(Write);
            Assert.Equal("Shirabe Rewind 2026-03 - 01.png", picker.Suggested);
            Assert.Equal("Saved to one.png", story.SaveMessage);
            Assert.False(story.IsPaused);

            await story.SaveAllAsync(Write);
            await story.SaveAllAsync(Write);
            Assert.Equal(2 * story.Slides.Count, folder.GetFiles().Length);
            Assert.Contains("Shirabe Rewind 2026-03 - 01 (2).png", written);

            await story.SaveAllAsync((_, _) => throw new IOException("disk full"));
            Assert.Contains("disk full", story.SaveMessage);

            folders.Choice = null; // cancelled
            await story.SaveAllAsync(Write);
            Assert.Null(story.SaveMessage);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task SinglesOutTheHighlightsAndComparesWithTheMonthBefore()
    {
        await Played(2026, 2);
        await Played(2026, 3);
        await Played(2026, 3);
        await _rewind.LoadAsync();
        _rewind.Selected = _rewind.Periods[1];

        Assert.Contains(new RewindFact("Plays against the time before", "+1"), _rewind.Highlights);
        Assert.Contains(new RewindFact("Busiest day", "March 3\nPlays: 2"), _rewind.Highlights);
        Assert.False(_rewind.HasDiscoveries); // the same song all along
    }

    [Fact]
    public async Task LaysTheHoursOutByWeekdayAndShadesThemAgainstTheMostPlayed()
    {
        await Played(2026, 3);
        await _rewind.LoadAsync();

        var rows = _rewind.WeekRows;

        Assert.Equal(7, rows.Count);
        Assert.All(rows, row => Assert.Equal(24, row.Hours.Count));
        var played = Assert.Single(rows.SelectMany(row => row.Hours), cell => cell.Level > 0);
        Assert.Equal(4, played.Level);
        Assert.EndsWith("Plays: 1", played.Description);
    }

    private sealed class Picker : IFilePicker
    {
        public string? Path { get; set; }
        public string? Suggested { get; private set; }

        public Task<string?> PickSaveAsync(string title, string suggestedName, string description,
            params string[] patterns)
        {
            Suggested = suggestedName;
            return Task.FromResult(Path);
        }

        public Task<string?> PickOpenAsync(string title, string description, params string[] patterns) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<string>> PickOpenManyAsync(string title, string description,
            params string[] patterns) => throw new NotSupportedException();
    }

    [Fact]
    public async Task SlidesAdvanceByThemselvesUntilTheLastAndCloseOnEscape()
    {
        SynchronizationContext.SetSynchronizationContext(null);
        await Played(2026, 3);
        var home = new HomeViewModel(library: _library, history: _history);
        var shell = new MainViewModel(null, null, null, home: home, rewind: _rewind);
        home.OpenRewindCommand.Execute(null);

        _rewind.PlayStoryCommand.Execute(null);
        var story = _rewind.Story!;
        // Nothing about discoveries or the year before: there is nothing earlier than this one play.
        Assert.DoesNotContain(story.Slides, s => s.Heading is "Songs new to you" or "Plays against the time before");
        Assert.All(story.Slides, s => Assert.DoesNotContain("Rewind_", s.Heading + s.Big + s.Caption));

        story.Tick(TimeSpan.FromSeconds(4));
        Assert.Equal((0, 0.5), (story.Index, story.Segments[0].Fill));
        story.IsPaused = true;
        story.Tick(TimeSpan.FromSeconds(12));
        Assert.Equal(0, story.Index);
        story.IsPaused = false;
        for (var i = 0; i < story.Slides.Count + 2; i++) story.Tick(TimeSpan.FromSeconds(8));
        Assert.Equal(story.Slides.Count - 1, story.Index);
        Assert.False(story.NextCommand.CanExecute(null));

        Assert.True(shell.GoBack());
        Assert.Null(_rewind.Story);
        Assert.Same(_rewind, shell.CurrentPage);
    }

    [Fact]
    public async Task SlidesStayPutWithReducedMotion()
    {
        _settings.ReduceMotion = true;
        await Played(2026, 3);
        await _rewind.LoadAsync();
        _rewind.PlayStoryCommand.Execute(null);

        _rewind.Story!.Tick(TimeSpan.FromMinutes(1));

        Assert.Equal(0, _rewind.Story.Index);
    }

    [Fact]
    public void OpensFromTheStartPageAndLeadsBackThere()
    {
        SynchronizationContext.SetSynchronizationContext(null);
        var home = new HomeViewModel(library: _library, history: _history);
        var shell = new MainViewModel(null, null, null, home: home, rewind: _rewind);

        home.OpenRewindCommand.Execute(null);
        Assert.Same(_rewind, shell.CurrentPage);
        Assert.True(shell.IsHomeSelected);

        Assert.True(shell.GoBack());
        Assert.Same(home, shell.CurrentPage);
    }

    [Fact]
    public async Task SaysWhenThereIsNothingAndWhenHistoryIsOff()
    {
        _settings.KeepPlayHistory = false;

        await _rewind.LoadAsync();

        Assert.True(_rewind.IsEmpty);
        Assert.True(_rewind.IsHistoryOff);
        Assert.False(_rewind.HasRecap);
    }
}