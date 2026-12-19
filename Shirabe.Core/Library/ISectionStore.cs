using Shirabe.Core.Playback;

namespace Shirabe.Core.Library;

/// <summary>The part of a song the person chose to play on its own. Personal data, kept on this computer only.</summary>
public interface ISectionStore
{
    /// <summary>Null when the song has none, or is not in the library.</summary>
    Task<PlaybackSection?> GetSectionAsync(Guid recordingId, CancellationToken cancellationToken = default);

    /// <summary>Stores the section, replacing the song's earlier one. A song that is not in the library is not stored.</summary>
    Task SetSectionAsync(Guid recordingId, PlaybackSection section, CancellationToken cancellationToken = default);

    Task ClearSectionAsync(Guid recordingId, CancellationToken cancellationToken = default);
}