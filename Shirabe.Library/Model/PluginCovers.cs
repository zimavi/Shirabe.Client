namespace Shirabe.Library.Model;

/// <summary>
/// Where a plugin said the cover of a song with none of its own is. The picture itself is in the artwork cache, named as
/// linked pictures are; this can be found again, so it goes when its recording does.
/// </summary>
public class PluginCover
{
    public Guid Id { get; init; } = Guid.CreateVersion7();

    public Guid RecordingId { get; set; }

    public required string PluginId { get; set; }

    public required string Url { get; set; }

    public string? Sha256 { get; set; }
}