using System.Text.Json.Nodes;

using Shirabe.Client.Studio;
using Shirabe.Metadata;

using Xunit;

namespace Shirabe.Tests;

public sealed class StudioSaveTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"shirabe-save-{Guid.NewGuid():N}");
    private readonly FakeFilePicker _picker = new();

    public StudioSaveTests()
    {
        SynchronizationContext.SetSynchronizationContext(null);
        Directory.CreateDirectory(_folder);
    }

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private static string Document(string title = "Song") =>
        DocumentTemplates.New(Guid.NewGuid(), "canonical", new DateTime(2026, 12, 17, 9, 0, 0, DateTimeKind.Utc), title)
            .ToJson();

    private string Write(string name, string content)
    {
        var path = Path.Combine(_folder, name);
        File.WriteAllText(path, content);
        return path;
    }

    private static string? Title(string path) => (string?)JsonNode.Parse(File.ReadAllText(path))!["fields"]!["title"];

    [Fact]
    public async Task A_file_with_one_document_opens_in_the_editor_and_save_writes_it_back()
    {
        var studio = new StudioViewModel(_picker);
        var path = Write("one.shirabe.json", Document());

        await studio.OpenPathAsync(path);
        var editor = studio.Editor!;
        editor.Form!.Title = "Changed";
        Assert.True(editor.HasUnsavedChanges);
        await editor.SaveCommand.ExecuteAsync(null);
        editor.Form.Title = "Again"; // and a second time, against what the first one wrote
        await editor.SaveCommand.ExecuteAsync(null);

        Assert.True(editor.HasFile);
        Assert.False(editor.HasUnsavedChanges);
        Assert.Equal("Again", Title(path));
        Assert.Equal("Again", Assert.Single(studio.Documents).Heading);
        Assert.Single(Directory.GetFiles(_folder)); // no temporary file is left
    }

    [Fact]
    public async Task Save_does_not_overwrite_a_file_that_changed_since_it_was_opened()
    {
        var studio = new StudioViewModel(_picker);
        var path = Write("one.shirabe.json", Document());
        await studio.OpenPathAsync(path);
        studio.Editor!.Form!.Title = "Mine";
        var other = $"[{Document("A")}, {Document("B")}]";
        File.WriteAllText(path, other);

        await studio.Editor.SaveCommand.ExecuteAsync(null);

        Assert.Equal(other, File.ReadAllText(path));
        Assert.NotNull(studio.Editor.Error);
        Assert.True(studio.Editor.HasUnsavedChanges);
    }

    [Fact]
    public async Task Several_documents_keep_the_list_and_offer_no_save_back()
    {
        var studio = new StudioViewModel(_picker);

        await studio.OpenPathAsync(Write("two.shirabe.json", $"[{Document("A")}, {Document("B")}]"));
        Assert.Null(studio.Editor);
        studio.EditDocumentCommand.Execute(studio.Documents[0]);

        Assert.False(studio.Editor!.HasFile);
        Assert.False(studio.Editor.SaveCommand.CanExecute(null));
    }

    [Fact]
    public async Task Unsaved_changes_are_not_replaced_by_another_document()
    {
        var studio = new StudioViewModel(_picker);
        await studio.OpenPathAsync(Write("one.shirabe.json", Document()));
        var editor = studio.Editor!;
        editor.Form!.Title = "Mine";

        await studio.OpenPathAsync(Write("two.shirabe.json", Document("Other")));
        await studio.NewDocumentCommand.ExecuteAsync(null);
        studio.OpenEditor(Document("Third"), null, "Third");

        Assert.Same(editor, studio.Editor);
        Assert.NotNull(studio.Error);

        editor.CloseCommand.Execute(null);
        await studio.OpenPathAsync(Path.Combine(_folder, "two.shirabe.json"));
        Assert.Equal("Other", studio.Editor!.Form!.Title);
        Assert.Null(studio.Error);
    }
}