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
    public async Task SavesThePictureWhereAskedAndSaysWhenItCannot()
    {
        var picker = new Picker { Path = "card.png" };
        var rewind = new RewindViewModel(_library, _history, _settings, picker);
        await Played(2026, 3);
        await rewind.LoadAsync();
        rewind.Selected = rewind.Periods[1];
        var written = new List<string>();

        await rewind.SaveImageAsync(written.Add);
        Assert.Equal("Shirabe Rewind 2026-03.png", picker.Suggested);
        Assert.Equal(["card.png"], written);

        await rewind.SaveImageAsync(_ => throw new IOException("disk full"));
        Assert.Contains("disk full", rewind.ErrorMessage);

        picker.Path = null; // cancelled
        await rewind.SaveImageAsync(written.Add);
        Assert.Single(written);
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