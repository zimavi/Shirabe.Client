using System.Globalization;
using System.Runtime;

using Shirabe.Core.Playback;

namespace Shirabe.Client.Services;

/// <summary>
/// For finding out what the garbage collector does to playback, before deciding how much help it needs. Off unless the
/// environment variable <see cref="Variable"/> names a file; then a row of numbers is appended to it every few seconds:
/// the heap, collections, pause times, and the player's own dropout counters. Meant for a long listening session in any
/// build, so it writes a file instead of the console.
/// </summary>
public sealed class GcLog : IDisposable
{
    public const string Variable = "SHIRABE_GC_LOG";

    internal const string Header =
        "utc,player,gc_mode,heap_mb,loh_mb,gen0,gen1,gen2,pause_total_ms,blocking_gen2_index,blocking_gen2_pause_ms," +
        "underruns,late_callbacks,longest_gap_ms,longest_callback_ms,buffered_ms";

    private readonly string _path;
    private readonly IAudioPlayer _player;
    private readonly Timer _timer;
    private bool _headerChecked;

    /// <returns>Null when the variable is not set.</returns>
    public static GcLog? FromEnvironment(IAudioPlayer player) =>
        Environment.GetEnvironmentVariable(Variable) is { Length: > 0 } path
            ? new GcLog(path, player, TimeSpan.FromSeconds(5))
            : null;

    internal GcLog(string path, IAudioPlayer player, TimeSpan interval)
    {
        (_path, _player) = (path, player);
        _timer = new Timer(_ => Sample(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        _timer.Change(TimeSpan.Zero, interval);
    }

    public void Dispose() => _timer.Dispose();

    // The first collection's index is 0 and has no pause: those columns read 0 until a collection of that kind happened.
    internal static string Row(DateTimeOffset now, PlaybackState state, PlaybackDiagnostics? audio)
    {
        var last = GC.GetGCMemoryInfo(GCKind.Any);
        var blocking = GC.GetGCMemoryInfo(GCKind.FullBlocking);
        var loh = last.GenerationInfo.Length > 3 ? last.GenerationInfo[3].SizeAfterBytes : 0;
        var pause = blocking.PauseDurations.Length > 0 ? blocking.PauseDurations[0] : TimeSpan.Zero;

        return string.Join(',', now.ToString("O", CultureInfo.InvariantCulture), state,
            GCSettings.LatencyMode, Mb(GC.GetTotalMemory(forceFullCollection: false)), Mb(loh),
            GC.CollectionCount(0), GC.CollectionCount(1), GC.CollectionCount(2), Ms(GC.GetTotalPauseDuration()),
            blocking.Index, Ms(pause), audio?.Underruns, audio?.LateCallbacks, Ms(audio?.LongestCallbackGap),
            Ms(audio?.LongestCallback), Ms(audio?.Buffered));
    }

    private static string Mb(long bytes) => (bytes / 1048576.0).ToString("0.0", CultureInfo.InvariantCulture);

    // Empty for a player that cannot say.
    private static string Ms(TimeSpan? time) =>
        time is { } t ? t.TotalMilliseconds.ToString("0.0", CultureInfo.InvariantCulture) : "";

    private void Sample()
    {
        try
        {
            var text = Row(DateTimeOffset.UtcNow, _player.State, (_player as IAudioDiagnostics)?.GetDiagnostics()) +
                       Environment.NewLine;
            var header = !_headerChecked && (!File.Exists(_path) || new FileInfo(_path).Length == 0);
            File.AppendAllText(_path, header ? Header + Environment.NewLine + text : text);
            _headerChecked = true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The file is most likely open in an editor or a spreadsheet, which blocks appending: skip this row, try
            // again at the next one. A measurement must never get in the way of the app.
        }
        catch (Exception ex) when (ex is NotSupportedException or ArgumentException or ObjectDisposedException)
        {
            Dispose(); // not a usable path: there is nothing to retry
        }
    }
}
