using System.Text.Json.Nodes;

using Shirabe.Client.Studio;
using Shirabe.Metadata;

using Xunit;

namespace Shirabe.Tests;

public sealed class StudioCustomFieldTests
{
    private static StudioEditorViewModel Editor(Action<JsonObject>? prepare = null)
    {
        var root = JsonNode.Parse(DocumentTemplates.New(Guid.NewGuid(), "personal",
            new DateTime(2026, 12, 17, 9, 0, 0, DateTimeKind.Utc)).ToJson())!.AsObject();
        prepare?.Invoke(root);
        return new StudioEditorViewModel(new FakeFilePicker(), null, null, "Heading", root.ToJsonString(), null);
    }

    private static CustomFieldRow Add(StudioEditorViewModel editor, string name, FieldType type, bool list = false)
    {
        var custom = editor.Form!.Custom;
        custom.NewName = name;
        custom.NewTypeIndex = (int)type;
        custom.NewIsList = list;
        custom.AddCommand.Execute(null);
        return custom.Rows[^1];
    }

    private static JsonNode Root(StudioEditorViewModel editor) => JsonNode.Parse(editor.Text)!;

    /// <summary>To Advanced and back, with the text changed, so that the form is built again.</summary>
    private static CustomFieldsViewModel Rebuild(StudioEditorViewModel editor)
    {
        editor.IsAdvanced = true;
        editor.Text += " ";
        editor.IsAdvanced = false;
        return editor.Form!.Custom;
    }

    [Fact]
    public void A_new_field_gets_a_definition_and_then_its_value()
    {
        var editor = Editor();

        var row = Add(editor, "Mood", FieldType.Text);

        Assert.Equal("text", (string?)Root(editor)["definitions"]!["local:mood"]!["type"]);
        Assert.False(Root(editor)["fields"]!.AsObject().ContainsKey("local:mood"));

        row.Editor!.Text = "calm";

        Assert.Equal("calm", (string?)Root(editor)["fields"]!["local:mood"]);
        Assert.True(editor.IsValid);
        Assert.Equal("Mood", Assert.Single(Rebuild(editor).Rows).Name);
    }

    [Fact]
    public void A_blank_value_keeps_the_field_and_removing_it_drops_both()
    {
        var editor = Editor();
        var row = Add(editor, "Mood", FieldType.Text);
        row.Editor!.Text = "calm";

        row.Editor.Text = "";

        Assert.False(Root(editor)["fields"]!.AsObject().ContainsKey("local:mood"));
        var again = Assert.Single(Rebuild(editor).Rows);

        again.RemoveCommand.Execute(null);

        Assert.Null(Root(editor)["definitions"]);
        Assert.Empty(Root(editor)["fields"]!.AsObject());
    }

    [Fact]
    public void A_value_of_the_wrong_kind_is_reported_and_stays_editable()
    {
        var editor = Editor();
        var row = Add(editor, "BPM", FieldType.Number);

        row.Editor!.Text = "fast";

        Assert.False(editor.IsValid);
        Assert.True(row.HasProblem);

        var again = Assert.Single(Rebuild(editor).Rows);
        Assert.Equal("fast", again.Editor!.Text);
        again.Editor.Text = "120";

        Assert.Equal(120, (double?)Root(editor)["fields"]!["local:bpm"]);
        Assert.True(editor.IsValid);
    }

    [Fact]
    public void A_yes_or_no_field_has_a_value_from_the_start()
    {
        var editor = Editor();

        var row = Add(editor, "Live", FieldType.Boolean, list: true);

        Assert.False((bool)Root(editor)["fields"]!["local:live"]!);
        row.Editor!.Flag = true;
        Assert.True((bool)Root(editor)["fields"]!["local:live"]!);
    }

    [Fact]
    public void A_link_that_keeps_its_address_keeps_everything_else()
    {
        var editor = Editor(root =>
        {
            root["definitions"] = new JsonObject
            { ["local:see"] = new JsonObject { ["type"] = "link", ["multiple"] = true } };
            root["fields"]!["local:see"] =
                new JsonArray(new JsonObject { ["url"] = "https://a.example", ["label"] = "A" });
        });
        var row = Assert.Single(editor.Form!.Custom.Rows);

        row.Editor!.Text = "https://a.example\nhttps://b.example";

        var links = Root(editor)["fields"]!["local:see"]!.AsArray();
        Assert.Equal("A", (string?)links[0]!["label"]);
        Assert.Equal("https://b.example", (string?)links[1]!["url"]);
    }

    [Fact]
    public void What_the_boxes_cannot_show_is_left_alone()
    {
        var editor = Editor(root =>
        {
            root["definitions"] = new JsonObject { ["local:odd"] = new JsonObject { ["type"] = "text" } };
            root["fields"]!["local:odd"] = 5;
            root["fields"]!["example.com:unknown"] = new JsonObject { ["a"] = 1 };
        });

        var rows = editor.Form!.Custom.Rows;

        Assert.Equal(2, rows.Count);
        Assert.All(rows, row => Assert.False(row.HasEditor));
        editor.Form.Title = "x";
        Assert.Equal(5, (int?)Root(editor)["fields"]!["local:odd"]);
    }

    [Fact]
    public void A_name_is_needed_and_used_only_once()
    {
        var editor = Editor();
        var custom = editor.Form!.Custom;

        custom.AddCommand.Execute(null);
        Assert.True(custom.HasNewError);

        Add(editor, "Mood", FieldType.Text);
        custom.NewName = "mood";
        custom.AddCommand.Execute(null);

        Assert.True(custom.HasNewError);
        Assert.Single(custom.Rows);
    }
}