using System.Text.Json;

using Shirabe.Client.Immersive;
using Shirabe.Client.ViewModels;
using Shirabe.Core.Library;
using Shirabe.Core.Metadata;
using Shirabe.Metadata;

using Xunit;

namespace Shirabe.Tests;

public class SongDetailsViewModelTests
{
    private readonly PlayerViewModel _player;
    private readonly FakeFields _store = new();
    private readonly SongDetailsViewModel _details;

    public SongDetailsViewModelTests()
    {
        SynchronizationContext.SetSynchronizationContext(null);
        _player = new PlayerViewModel(new FakeAudioPlayer());
        _details = new SongDetailsViewModel(_player, _store);
    }

    private static TrackSummary Song(string title) =>
        new(Guid.NewGuid(), title, "A & B", "An album", TimeSpan.FromSeconds(185),
            new Uri(Path.Combine(Path.GetTempPath(), title + ".mp3")).AbsoluteUri,
            LinkUrl: "https://example.org/song", LinkLabel: "Its page")
        { Artists = [new CreditedArtist("A", "artist"), new CreditedArtist("B", "featured")] };

    private static FieldValue Field(string name, FieldType type, string json, bool multiple = false) =>
        new(new FieldDefinition("local:" + name.ToLowerInvariant(), type, multiple, name),
            JsonDocument.Parse(json).RootElement);

    private static string Text(DetailRow row) => $"{row.Label}: {string.Join(", ", row.Values.Select(v => v.Text))}";

    [Fact]
    public async Task It_shows_what_the_library_knows_and_the_persons_fields()
    {
        var song = Song("One");
        _store.Fields[song.RecordingId] =
        [
            Field("Mood", FieldType.Text, """["calm","late"]""", multiple: true),
            Field("Loved", FieldType.Boolean, "true"),
            Field("Notes", FieldType.Link, """{"url":"file:///tmp/notes.txt"}"""),
        ];
        await _player.PlayAsync(song);

        _details.IsActive = true;

        Assert.Equal(
            ["Title: One", "Artists: A", "Featuring: B", "Album: An album", "Length: 3:05", "Link: Its page"],
            _details.Rows.Select(Text));
        Assert.True(_details.Rows[^1].Values[0].IsLink);
        Assert.Equal(["Loved: Yes", "Mood: calm, late", "Notes: file:///tmp/notes.txt"], _details.Fields.Select(Text));
        Assert.False(_details.Fields[^1].Values[0].IsLink); // only https can be pressed
    }

    [Fact]
    public async Task It_loads_only_while_shown_and_follows_the_song()
    {
        var one = Song("One");
        var two = Song("Two");
        _store.Fields[one.RecordingId] = [Field("Loved", FieldType.Boolean, "false")];
        await _player.PlayAsync(one);
        Assert.Empty(_details.Rows);
        Assert.Equal(0, _store.Asked);

        _details.IsActive = true;
        Assert.True(_details.HasFields);

        await _player.PlayAsync(two);

        Assert.Equal("Title: Two", Text(_details.Rows[0]));
        Assert.False(_details.HasFields);
    }

    [Fact]
    public async Task A_database_that_cannot_be_read_is_said_and_the_rest_is_still_shown()
    {
        _store.Failure = new IOException("disk gone");
        await _player.PlayAsync(Song("One"));

        _details.IsActive = true;

        Assert.Contains("disk gone", _details.Error);
        Assert.NotEmpty(_details.Rows);
    }

    private sealed class FakeFields : IMetadataStore
    {
        public Dictionary<Guid, IReadOnlyList<FieldValue>> Fields { get; } = [];

        public Exception? Failure { get; set; }

        public int Asked { get; private set; }

        public Task<IReadOnlyList<FieldValue>> GetFieldsAsync(Guid recordingId,
            CancellationToken cancellationToken = default)
        {
            Asked++;
            return Failure is null
                ? Task.FromResult(Fields.GetValueOrDefault(recordingId) ?? [])
                : Task.FromException<IReadOnlyList<FieldValue>>(Failure);
        }

        public Task<IReadOnlyList<FieldDefinition>> GetDefinitionsAsync(CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task SaveDefinitionAsync(FieldDefinition definition, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task RemoveDefinitionAsync(string key, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task SetFieldAsync(Guid recordingId, string key, JsonElement value,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task RemoveFieldAsync(Guid recordingId, string key, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }
}