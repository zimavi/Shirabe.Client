using System.Text.Json;

using Microsoft.Data.Sqlite;

using Shirabe.Client.Plugins;
using Shirabe.Client.ViewModels;
using Shirabe.Core.Library;
using Shirabe.Library;
using Shirabe.PluginHost;
using Shirabe.Plugins;

using Xunit;

namespace Shirabe.Tests;

/// <summary>"Find metadata..." in the properties of a song: what plugins may offer, and that only the person applies it.</summary>
public sealed class PluginMetadataTests : PluginHostTestBase
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Document(string title = "Found title", string layer = "community", string more = "") => $$"""
        { "format": "shirabe.metadata", "version": "0.1",
          "subject": { "type": "recording", "id": "0192f0a8-7c1e-7a53-9d0e-3b6f2a1c4d55" },
          "layer": "{{layer}}", "source": { "kind": "import", "name": "Test", "created": "2026-03-02T09:00:00Z" }, "revision": 1,
          "fields": { "title": "{{title}}"{{more}} } }
        """;

    private void Offers(string file, params string?[][] candidates)
    {
        var folder = Path.Combine(_root, "plugin-data", Id);
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, file), JsonSerializer.Serialize(candidates));
    }

    private static TrackSummary Song() => new(Guid.NewGuid(), "Song", "Artist", "Album", null, "file:///music/song.flac");

    private static async Task<List<FoundMetadata>> Find(PluginManager manager)
    {
        var found = new List<FoundMetadata>();
        await foreach (var result in new PluginMetadataSource(manager).FindAsync(Song(), cancellationToken: Ct)) found.Add(result);
        return found;
    }

    [Fact]
    public async Task Every_provider_is_asked_and_the_results_are_listed_in_order()
    {
        var manager = await InstalledAndRunning();
        Offers("candidates.json", ["First", "1991", Document("A")], ["Second", null, Document("B")]);
        Offers("more.json", ["Third\non two lines", " ", Document("C")]);

        var found = await Find(manager);

        Assert.Equal(["First", "Second", "Third on two lines"], found.Select(f => f.Title));
        Assert.Equal(["1991", null, null], found.Select(f => f.Description));
        Assert.All(found, f => Assert.Equal("Test plugin", f.PluginName));
        Assert.Equal("community", found[0].Document.Layer);
    }

    public static TheoryData<string, string> Refused => new()
    {
        { "a personal document", Document(layer: "personal") },
        { "a canonical document", Document(layer: "canonical") },
        { "not json", "{ not json" },
        { "two documents", $"[ {Document()}, {Document()} ]" },
        { "a file link", Document(more: """, "artwork": [ { "url": "file:///C:/cover.png", "role": "front" } ]""") },
        { "too large", Document(new string('a', 1024 * 1024)) },
    };

    [Theory]
    [MemberData(nameof(Refused))]
    public async Task Anything_but_a_valid_community_document_is_refused_and_logged(string what, string json)
    {
        var manager = await InstalledAndRunning();
        Offers("candidates.json", [what, null, json], ["Good", null, Document()]);

        Assert.Equal(["Good"], (await Find(manager)).Select(f => f.Title));
        Assert.Contains(_services.Logs, line => line.Contains("refused"));
    }

    [Fact]
    public async Task A_result_without_a_title_is_refused_and_a_plugin_that_lost_its_permission_is_not_asked()
    {
        var manager = await InstalledAndRunning();
        Offers("candidates.json", [" ", null, Document()]);
        Assert.Empty(await Find(manager));

        manager.SetPermission(Id, PluginPermissions.MetadataProvide, false);
        Assert.False(new PluginMetadataSource(manager).IsAvailable);
    }

    // A library with one song, and the plugin offering one document for it.
    private async Task<(PluginManager Manager, LocalLibrary Library, TrackSummary Song)> LibraryAndPlugin()
    {
        var manager = await InstalledAndRunning();
        Offers("candidates.json", ["Result", null, Document()]);
        var music = Path.Combine(_work, "music");
        Directory.CreateDirectory(music);
        File.Copy(Path.Combine(AppContext.BaseDirectory, "Fixtures", "a1.flac"), Path.Combine(music, "a1.flac"));
        var library = LocalLibrary.Open(Path.Combine(_work, "library", "library.db"));
        await library.ScanFolderAsync(music, cancellationToken: Ct);
        return (manager, library, Assert.Single(await library.GetTracksAsync(Ct)));
    }

    [Fact]
    public async Task A_result_changes_nothing_until_it_is_applied_and_then_the_page_behind_reads_again()
    {
        SynchronizationContext.SetSynchronizationContext(null);
        var (manager, library, song) = await LibraryAndPlugin();
        var songs = new SongsViewModel(library, library, new FakeFolderPicker(), new PlayerViewModel(new FakeAudioPlayer()),
            track => new PropertiesViewModel(library, library, track, null, library, new PluginMetadataSource(manager)));
        await songs.LoadAsync();
        await songs.ShowPropertiesCommand.ExecuteAsync(song);
        var dialog = songs.Properties!;
        Assert.True(dialog.CanFindMetadata);
        Assert.True(dialog.HasDocumentsSection);

        await dialog.FindMetadataCommand.ExecuteAsync(null);
        Assert.Null(dialog.SearchStatus);
        await dialog.PreviewFoundCommand.ExecuteAsync(Assert.Single(dialog.Found));

        Assert.True(dialog.Apply!.CanApply);
        Assert.Empty(await library.GetDocumentsAsync(song.RecordingId, Ct));

        await dialog.Apply.ApplyCommand.ExecuteAsync(null);

        Assert.Equal("community", Assert.Single(dialog.Documents).Stored.Layer);
        for (var i = 0; i < 500 && songs.Tracks[0].Title != "Found title"; i++) await Task.Delay(10, Ct);
        Assert.Equal("Found title", songs.Tracks[0].Title);
        SqliteConnection.ClearAllPools();
    }

    [Fact]
    public async Task Nothing_found_is_said_and_closing_the_dialog_ends_a_search()
    {
        SynchronizationContext.SetSynchronizationContext(null);
        var (manager, library, song) = await LibraryAndPlugin();
        var dialog = new PropertiesViewModel(library, library, song, null, library, new PluginMetadataSource(manager));

        Offers("candidates.json");
        await dialog.FindMetadataCommand.ExecuteAsync(null);
        Assert.Empty(dialog.Found);
        Assert.Equal("No plugin found anything for this song.", dialog.SearchStatus);

        Behave("metadata-throw"); // a failure is not "nothing found"
        await dialog.FindMetadataCommand.ExecuteAsync(null);
        Assert.Equal("No answer from Test plugin. The plugin's log in Settings > Plugins says why.", dialog.SearchStatus);

        Behave("metadata-hang");
        var searching = dialog.FindMetadataCommand.ExecuteAsync(null);
        Assert.False(dialog.FindMetadataCommand.CanExecute(null)); // one search at a time
        dialog.CancelCommand.Execute(null);

        await searching.WaitAsync(TimeSpan.FromSeconds(5), Ct); // well before the ten seconds a call is given
        SqliteConnection.ClearAllPools();
    }
}