namespace Shirabe.Library.Model;

// Personal data: the scanner never writes this table. See Shirabe.Core.Library.Play for what the fields mean.
public class PlayEntry
{
    public Guid Id { get; init; }

    /// <summary>Null for a song that was never in this library: one sent into a room.</summary>
    public Guid? RecordingId { get; set; }

    public Recording? Recording { get; set; }

    /// <summary>UTC ticks: SQLite cannot compare or sort a DateTimeOffset.</summary>
    public long StartedUtcTicks { get; set; }

    public int UtcOffsetMinutes { get; set; }

    // Milliseconds, so that SQLite can add them up.
    public long ListenedMs { get; set; }

    public long HeardMs { get; set; }

    public required string Title { get; set; }

    public string? Artist { get; set; }

    public string? Album { get; set; }

    public TimeSpan? Duration { get; set; }
}