using Shirabe.Client.Services;
using Shirabe.Client.ViewModels;
using Shirabe.Core.Library;

using Xunit;

namespace Shirabe.Tests;

public class SongSortTests
{
    private readonly FakeLibrary _library = new();
    private readonly AppSettings _settings = new();
    private readonly SongsViewModel _songs;

    public SongSortTests()
    {
        SynchronizationContext.SetSynchronizationContext(null);
        _songs = new SongsViewModel(_library, new FakeScanner(), new FakeFolderPicker(),
            new PlayerViewModel(new FakeAudioPlayer()), settings: _settings);
        _library.Tracks =
        [
            Song("b", "Zed", "Two", 1, 2), Song("a", null, null, 3, null), Song("c", "abe", "One", null, 2),
            Song("d", "abe", "One", 2, 1),
        ];
    }

    private static TrackSummary Song(string title, string? artist, string? album, int? day, int? number) =>
        new(Guid.NewGuid(), title, artist, album, null, $"file:///{title}.flac")
        {
            TrackNumber = number,
            AddedAt = day is { } d ? new DateTimeOffset(2026, 12, d, 0, 0, 0, TimeSpan.Zero) : null,
        };

    private string Titles() => string.Concat(_songs.Tracks.Select(t => t.Title));

    [Theory]
    [InlineData(SongSort.Artist, "dcba", "bdca")] // no artist stays last; one album keeps its track order
    [InlineData(SongSort.Album, "dcba", "bdca")]
    [InlineData(SongSort.Added, "adbc", "cbda")] // first click is newest first, undated as the oldest
    public async Task A_column_sorts_and_a_second_press_turns_it_around(SongSort column, string first, string second)
    {
        await _songs.LoadAsync();

        _songs.SortByCommand.Execute(column);
        Assert.Equal(first, Titles());

        _songs.SortByCommand.Execute(column);
        Assert.Equal(second, Titles());
    }

    [Fact]
    public void Column_widths_are_kept_and_a_bad_file_gives_the_designed_ones()
    {
        _songs.ColumnWidths = [4, 2, 1, 1];
        Assert.Equal([4, 2, 1, 1], _songs.ColumnWidths!);

        foreach (double[] bad in new double[][] { [], [1, 2, 3], [1, 2, 0, 1], [1, -2, 3, 1], [1, 2, 3, double.NaN] })
        {
            _settings.SongColumnWidths = bad;
            Assert.Null(_songs.ColumnWidths);
        }
    }

    [Fact]
    public async Task Title_is_the_order_until_another_is_chosen_and_the_choice_is_kept()
    {
        await _songs.LoadAsync();
        Assert.Equal("abcd", Titles());
        Assert.NotNull(_songs.TitleOrder);

        _songs.SortByCommand.Execute(SongSort.Title);
        Assert.Equal("dcba", Titles());

        await _songs.LoadAsync(); // as after a restart: the order comes from the settings
        Assert.Equal("dcba", Titles());
        Assert.True(_settings.SongSortDescending);
    }
}