namespace Shirabe.Library.Model;

// Personal data: the scanner never writes these tables.

public class Playlist
{
    public Guid Id { get; init; } = Guid.CreateVersion7();

    public required string Name { get; set; }

    public string? Description { get; set; }

    /// <summary>Name of the cover the person chose, in the artwork folder; null: the cover of a song is shown.</summary>
    public string? CoverFile { get; set; }

    public long CreatedUtcTicks { get; set; }

    public long ModifiedUtcTicks { get; set; }

    public List<PlaylistEntry> Entries { get; } = [];
}

/// <summary>One place in a playlist. A song can be in a playlist more than once, so entries have their own identity.</summary>
public class PlaylistEntry
{
    public Guid Id { get; init; } = Guid.CreateVersion7();

    public Guid PlaylistId { get; set; }

    public Guid RecordingId { get; set; }

    public Recording Recording { get; set; } = null!;

    /// <summary>Order within the playlist, from 0 without gaps.</summary>
    public int Position { get; set; }
}