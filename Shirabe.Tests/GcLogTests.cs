using Shirabe.Client.Services;
using Shirabe.Core.Playback;

using Xunit;

namespace Shirabe.Tests;

public sealed class GcLogTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"shirabe-gclog-{Guid.NewGuid():N}");

    public GcLogTests() => Directory.CreateDirectory(_folder);

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private static string[] Columns(string line) => line.Split(',');

    [Fact]
    public void A_row_has_a_value_for_every_column_and_the_players_figures_in_the_last_ones()
    {
        var audio = new PlaybackDiagnostics(3, 2, TimeSpan.FromMilliseconds(31.5), TimeSpan.FromMilliseconds(4),
            TimeSpan.FromMilliseconds(900));

        var row = Columns(GcLog.Row(DateTimeOffset.UtcNow, PlaybackState.Playing, audio));

        Assert.Equal(Columns(GcLog.Header).Length, row.Length);
        Assert.Equal("Playing", row[1]);
        Assert.Equal(["3", "2", "31.5", "4.0", "900.0"], row[^5..]);
        Assert.True(double.Parse(row[3], System.Globalization.CultureInfo.InvariantCulture) > 0); // heap_mb
    }

    [Fact]
    public void A_player_that_cannot_say_leaves_its_columns_empty()
    {
        var row = Columns(GcLog.Row(DateTimeOffset.UtcNow, PlaybackState.Stopped, audio: null));

        Assert.Equal(Columns(GcLog.Header).Length, row.Length);
        Assert.All(row[^5..], column => Assert.Equal("", column));
    }

    [Fact]
    public async Task It_writes_the_header_once_and_then_a_row_at_every_interval()
    {
        var path = Path.Combine(_folder, "gc.csv");

        using (new GcLog(path, new DiagnosedFake(), TimeSpan.FromMilliseconds(30)))
            await WaitFor(() => Lines(path).Length >= 4);

        var lines = Lines(path);
        Assert.Equal(GcLog.Header, lines[0]);
        Assert.All(lines.Skip(1), line => Assert.Equal(Columns(GcLog.Header).Length, Columns(line).Length));
        Assert.DoesNotContain(lines.Skip(1), line => line == GcLog.Header);
    }

    [Fact]
    public async Task A_second_run_appends_below_the_first_without_another_header()
    {
        var path = Path.Combine(_folder, "gc.csv");
        for (var run = 0; run < 2; run++)
        {
            using var log = new GcLog(path, new DiagnosedFake(), TimeSpan.FromMilliseconds(30));
            await WaitFor(() => Lines(path).Length >= 2 * (run + 1));
        }

        Assert.Single(Lines(path), line => line == GcLog.Header);
    }

    [Fact]
    public async Task A_file_that_cannot_be_written_is_skipped_without_taking_the_app_down()
    {
        // The folder is not there, so every write fails; the timer's thread must not take the app down with it.
        using var log = new GcLog(Path.Combine(_folder, "missing", "gc.csv"), new DiagnosedFake(),
            TimeSpan.FromMilliseconds(20));

        await Task.Delay(300, TestContext.Current.CancellationToken);

        Assert.False(Directory.Exists(Path.Combine(_folder, "missing")));
    }

    [Fact]
    public async Task A_file_held_open_by_someone_else_loses_rows_but_not_the_log()
    {
        var path = Path.Combine(_folder, "gc.csv");
        File.WriteAllText(path, "");
        using var log = new GcLog(path, new DiagnosedFake(), TimeSpan.FromMilliseconds(20));

        await using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read)) // a spreadsheet open on it
            await Task.Delay(200, TestContext.Current.CancellationToken);
        await WaitFor(() => Lines(path).Length >= 3);

        var lines = Lines(path);
        Assert.Equal(GcLog.Header, lines[0]);
    }

    // Reads without getting in the writer's way, which would turn a sample into a skipped row.
    private static string[] Lines(string path)
    {
        if (!File.Exists(path)) return [];
        using var reader = new StreamReader(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite));
        return reader.ReadToEnd().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
    }

    private static async Task WaitFor(Func<bool> done)
    {
        var until = DateTime.UtcNow.AddSeconds(10);
        while (!done())
        {
            Assert.True(DateTime.UtcNow < until, "The log was not written in time.");
            await Task.Delay(20, TestContext.Current.CancellationToken);
        }
    }

    private sealed class DiagnosedFake : FakeAudioPlayer, IAudioDiagnostics
    {
        public PlaybackDiagnostics? GetDiagnostics() => new(0, 0, TimeSpan.Zero, TimeSpan.Zero, TimeSpan.Zero);
    }
}
