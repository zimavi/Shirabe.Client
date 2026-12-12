namespace Shirabe.Library.Model;

/// <summary>A folder the person added, so that it can be scanned again. Songs do not depend on it.</summary>
public class MusicFolder
{
    public Guid Id { get; init; } = Guid.CreateVersion7();

    /// <summary>The full path, without a trailing separator.</summary>
    public required string Path { get; set; }
}