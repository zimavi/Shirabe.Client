using Microsoft.Data.Sqlite;

using Shirabe.Core.Playback;
using Shirabe.Library;

using Xunit;

namespace Shirabe.Tests;

public class SectionStoreTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"shirabe-test-{Guid.NewGuid():N}");

    public SectionStoreTests() => Directory.CreateDirectory(Path.Combine(_root, "music"));

    public void Dispose()
    {
        SqliteConnection.ClearAllPools(); // SQLite keeps the file open otherwise
        Directory.Delete(_root, recursive: true);
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private async Task<(LocalLibrary Library, Guid RecordingId)> OpenAsync()
    {
        TestAudio.WriteWav(Path.Combine(_root, "music", "song.wav"), 1);
        var library = LocalLibrary.Open(Path.Combine(_root, "db", "library.db"));
        await library.ScanFolderAsync(Path.Combine(_root, "music"), cancellationToken: Token);
        return (library, Assert.Single(await library.GetTracksAsync(Token)).RecordingId);
    }

    private static PlaybackSection Part(double start, double end, bool enabled = true) =>
        new(TimeSpan.FromSeconds(start), TimeSpan.FromSeconds(end), enabled);

    [Fact]
    public async Task A_song_has_no_section_until_one_is_stored()
    {
        var (library, id) = await OpenAsync();

        Assert.Null(await library.GetSectionAsync(id, Token));
    }

    [Fact]
    public async Task A_section_is_stored_replaced_and_cleared()
    {
        var (library, id) = await OpenAsync();

        await library.SetSectionAsync(id, Part(30.5, 70), Token);
        Assert.Equal(Part(30.5, 70), await library.GetSectionAsync(id, Token));

        await library.SetSectionAsync(id, Part(10, 20, enabled: false), Token); // replaced, still one row
        Assert.Equal(Part(10, 20, enabled: false), await library.GetSectionAsync(id, Token));

        await library.ClearSectionAsync(id, Token);
        Assert.Null(await library.GetSectionAsync(id, Token));
    }

    [Fact]
    public async Task A_song_that_is_not_in_the_library_stores_nothing()
    {
        var (library, _) = await OpenAsync();
        var stranger = Guid.CreateVersion7();

        await library.SetSectionAsync(stranger, Part(1, 5), Token);

        Assert.Null(await library.GetSectionAsync(stranger, Token));
    }

    [Fact]
    public async Task Removing_a_song_erases_its_section()
    {
        var (library, id) = await OpenAsync();
        await library.SetSectionAsync(id, Part(1, 5), Token);

        await library.RemoveAsync([id], Token);

        Assert.Null(await library.GetSectionAsync(id, Token));
    }

    [Fact]
    public async Task A_rescan_leaves_the_section_alone()
    {
        var (library, id) = await OpenAsync();
        await library.SetSectionAsync(id, Part(1, 5), Token);

        await library.ScanFolderAsync(Path.Combine(_root, "music"), cancellationToken: Token);

        Assert.Equal(Part(1, 5), await library.GetSectionAsync(id, Token));
    }
}

public class PlaybackSectionTests
{
    private static PlaybackSection Part(double start, double end, bool enabled = true) =>
        new(TimeSpan.FromSeconds(start), TimeSpan.FromSeconds(end), enabled);

    [Theory]
    [InlineData(10, 20, 100, true)]
    [InlineData(10, 10.5, 100, false)] // under the minimum length
    [InlineData(10, 101, 100, false)] // past the end of the song
    [InlineData(-1, 20, 100, false)]
    [InlineData(0, 100, 100, true)]
    public void Validity_follows_length_and_the_song(double start, double end, double duration, bool valid) =>
        Assert.Equal(valid, Part(start, end).IsValid(TimeSpan.FromSeconds(duration)));

    [Fact]
    public void Validity_without_a_known_duration_has_no_upper_limit() =>
        Assert.True(Part(10, 5000).IsValid(null));

    [Fact]
    public void The_end_is_reached_at_or_past_it_and_only_while_enabled()
    {
        Assert.False(Part(10, 20).IsOver(TimeSpan.FromSeconds(19.99)));
        Assert.True(Part(10, 20).IsOver(TimeSpan.FromSeconds(20)));
        Assert.True(Part(10, 20).IsOver(TimeSpan.FromSeconds(90))); // a seek beyond it
        Assert.False(Part(10, 20, enabled: false).IsOver(TimeSpan.FromSeconds(90)));
    }

    [Fact]
    public void A_section_to_the_end_of_the_song_leaves_the_end_to_the_engine()
    {
        Assert.True(Part(10, 100).EndsWithSong(TimeSpan.FromSeconds(100)));
        Assert.False(Part(10, 99).EndsWithSong(TimeSpan.FromSeconds(100)));
        Assert.False(Part(10, 100).EndsWithSong(null));
    }
}

public class SectionTimeTests
{
    [Theory]
    [InlineData(65, "1:05")]
    [InlineData(65.5, "1:05.5")]
    [InlineData(65.25, "1:05.25")]
    [InlineData(65.05, "1:05.05")]
    [InlineData(0, "0:00")]
    [InlineData(3723, "1:02:03")]
    [InlineData(33.333, "0:33.33")]
    public void A_time_is_written_with_only_the_digits_it_needs(double seconds, string text) =>
        Assert.Equal(text, SectionTime.Format(TimeSpan.FromSeconds(seconds)));

    [Theory]
    [InlineData("1:05", 65)]
    [InlineData(" 1:05.5 ", 65.5)]
    [InlineData("1:05,5", 65.5)] // a decimal comma
    [InlineData("1:02:03", 3723)]
    [InlineData("75", 75)]
    [InlineData("75.5", 75.5)]
    [InlineData("0:00", 0)]
    [InlineData("90:00", 5400)]
    public void A_time_is_read_in_the_shapes_people_write_it(string text, double seconds) =>
        Assert.Equal(TimeSpan.FromSeconds(seconds), SectionTime.Parse(text));

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData(null)]
    [InlineData("abc")]
    [InlineData("1:75")]
    [InlineData("1:2:3:4")]
    [InlineData("-1:05")]
    [InlineData("1.5:05")]
    [InlineData("1:05.5.5")]
    [InlineData("NaN")]
    public void Anything_else_is_not_a_time(string? text) => Assert.Null(SectionTime.Parse(text));

    [Theory]
    [InlineData(65.25)]
    [InlineData(3723)]
    [InlineData(0.5)]
    public void What_is_written_is_read_back(double seconds) =>
        Assert.Equal(TimeSpan.FromSeconds(seconds), SectionTime.Parse(SectionTime.Format(TimeSpan.FromSeconds(seconds))));
}