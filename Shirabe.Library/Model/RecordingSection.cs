namespace Shirabe.Library.Model;

// Personal data: the scanner never writes this table. At most one row per recording.
public class RecordingSection
{
    public Guid Id { get; init; } = Guid.CreateVersion7();

    public Guid RecordingId { get; set; }

    public Recording Recording { get; set; } = null!;

    // Milliseconds, as in PlayEntry.
    public long StartMs { get; set; }

    public long EndMs { get; set; }

    public bool Enabled { get; set; }
}