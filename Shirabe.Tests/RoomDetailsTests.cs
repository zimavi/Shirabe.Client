using Shirabe.Client.Services;
using Shirabe.Core.Library;
using Shirabe.Core.Metadata;
using Shirabe.Metadata;

using Xunit;

namespace Shirabe.Tests;

public class RoomDetailsTests
{
    [Fact]
    public async Task ThePersonalLayer_NeverLeaves_NotEvenInsideTheTags()
    {
        var song = new TrackSummary(Guid.NewGuid(), "T", null, null, null, "file:///x.flac");

        var details = await RoomDetails.ReadAsync(new Tags(), new Documents(), song);

        Assert.Equal("Genre", Assert.Single(details!.Tags).Name);
        Assert.Equal("shared", Assert.Single(details.Documents));
    }

    private sealed class Tags : IFileTags
    {
        public Task<IReadOnlyList<FileTag>> ReadFileTagsAsync(Guid recordingId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<FileTag>>(
            [
                new(FileTag.TagsGroup, "Genre", "Pop"),
                new(FileTag.TagsGroup, "SHIRABE_METADATA", "mine"),
                new(FileTag.AudioGroup, "Format", "FLAC"),
            ]);
    }

    private sealed class Documents : IDocumentStore
    {
        public Task<IReadOnlyList<StoredDocument>> GetDocumentsAsync(Guid recordingId,
            CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<StoredDocument>>(
        [
            new(DocumentOrigin.Applied, "personal", "mine", 1, 0, default),
            new(DocumentOrigin.Sidecar, "canonical", "shared", 1, 0, default),
            new(DocumentOrigin.Sidecar, "community", "broken", 1, 2, default),
        ]);

        public Task<IReadOnlyList<string>> RefreshFromFileAsync(Guid recordingId,
            CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<string> WriteToFileAsync(Guid recordingId, MetadataDocument document, string origin,
            CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<IReadOnlyList<ApplyOutcome>> ApplyAsync(Guid recordingId, MetadataDocument document, bool dryRun,
            CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
