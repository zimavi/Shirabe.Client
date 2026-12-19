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