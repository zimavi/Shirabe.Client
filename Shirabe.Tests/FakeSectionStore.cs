using Shirabe.Core.Library;
using Shirabe.Core.Playback;

namespace Shirabe.Tests;

internal sealed class FakeSectionStore : ISectionStore
{
    public Dictionary<Guid, PlaybackSection> Sections { get; } = [];

    /// <summary>Makes reading a song's section wait until the source is completed.</summary>
    public Dictionary<Guid, TaskCompletionSource<PlaybackSection?>> Gates { get; } = [];

    public Task<PlaybackSection?> GetSectionAsync(Guid recordingId, CancellationToken cancellationToken = default) =>
        Gates.TryGetValue(recordingId, out var gate)
            ? gate.Task
            : Task.FromResult(Sections.GetValueOrDefault(recordingId));

    public Task SetSectionAsync(Guid recordingId, PlaybackSection section, CancellationToken cancellationToken = default)
    {
        Sections[recordingId] = section;
        return Task.CompletedTask;
    }

    public Task ClearSectionAsync(Guid recordingId, CancellationToken cancellationToken = default)
    {
        Sections.Remove(recordingId);
        return Task.CompletedTask;
    }
}