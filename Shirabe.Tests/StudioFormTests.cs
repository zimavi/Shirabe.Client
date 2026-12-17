using System.Text.Json.Nodes;

using Shirabe.Client.Studio;
using Shirabe.Metadata;

using Xunit;

namespace Shirabe.Tests;

public sealed class StudioFormTests
{
    private static StudioEditorViewModel Editor(Action<JsonObject>? prepare = null)
    {
        var root = JsonNode.Parse(DocumentTemplates.New(Guid.NewGuid(), "canonical",
            new DateTime(2026, 12, 17, 9, 0, 0, DateTimeKind.Utc), "Song", "Artist", "Album").ToJson())!.AsObject();
        prepare?.Invoke(root);
        return new StudioEditorViewModel(new FakeFilePicker(), null, null, "Heading", root.ToJsonString(), null);
    }

    private static JsonObject Fields(StudioEditorViewModel editor) =>
        JsonNode.Parse(editor.Text)!["fields"]!.AsObject();

    [Fact]
    public void Typing_in_the_form_changes_the_text_and_keeps_the_form()
    {
        var editor = Editor();
        var form = editor.Form!;

        form.Title = "New title";

        Assert.Equal("New title", (string?)Fields(editor)["title"]);
        Assert.Same(form, editor.Form);
        Assert.True(editor.IsValid);
        Assert.False(editor.IsAdvanced);
    }

    [Fact]
    public void A_blank_field_removes_its_member()
    {
        var editor = Editor();
        var credit = (CreditRow)editor.Form!.Credits.Rows[0];

        editor.Form.Title = "";
        credit.ArtistName = "";

        Assert.False(Fields(editor).ContainsKey("title"));
        Assert.False(Fields(editor)["credits"]![0]!.AsObject().ContainsKey("artist"));
        Assert.True(credit.HasProblem);
        Assert.False(editor.IsValid);
    }

    [Fact]
    public void What_the_form_does_not_show_survives_an_edit()
    {
        var editor = Editor(root =>
        {
            root["fields"]!["credits"]![0]!["artist"]!["future"] = 1;
            root["fields"]!["presentation"] = new JsonObject { ["tracks"] = new JsonObject() };
        });

        ((CreditRow)editor.Form!.Credits.Rows[0]).ArtistName = "Other";

        Assert.True(editor.Form.HasPresentation);
        Assert.Equal(1, (int?)Fields(editor)["credits"]![0]!["artist"]!["future"]);
        Assert.NotNull(Fields(editor)["presentation"]!["tracks"]);
    }

    [Fact]
    public void Rows_can_be_added_moved_duplicated_and_removed()
    {
        var editor = Editor();
        var credits = editor.Form!.Credits;

        credits.AddCommand.Execute(null);
        var added = (CreditRow)credits.Rows[1];
        added.Role = "vocals";
        added.ArtistName = "Singer";
        added.MoveUpCommand.Execute(null);

        Assert.Equal("Singer", (string?)Fields(editor)["credits"]![0]!["artist"]!["name"]);
        Assert.Same(added, credits.Rows[0]);

        added.DuplicateCommand.Execute(null);
        Assert.Equal(3, Fields(editor)["credits"]!.AsArray().Count);

        foreach (var row in credits.Rows.ToList()) row.RemoveCommand.Execute(null);
        Assert.False(Fields(editor).ContainsKey("credits"));

        credits.AddCommand.Execute(null); // and the field comes back
        Assert.Single(Fields(editor)["credits"]!.AsArray());
    }

    [Fact]
    public void A_number_is_written_as_a_number_and_a_bad_one_is_reported_on_its_row()
    {
        var editor = Editor();
        var release = (ReleaseRow)editor.Form!.Releases.Rows[0];

        release.Disc = "2";
        Assert.Equal(2, (int?)Fields(editor)["releases"]![0]!["disc"]);
        Assert.False(release.HasProblem);

        release.Disc = "two";
        Assert.StartsWith("disc:", release.Problem);
        Assert.False(editor.IsValid);
    }

    [Fact]
    public void A_list_the_form_cannot_read_is_left_alone()
    {
        var editor = Editor(root => root["fields"]!["credits"] = "someone");

        Assert.False(editor.Form!.Credits.IsEditable);
        Assert.False(editor.Form.Credits.AddCommand.CanExecute(null));
        editor.Form.Title = "x";
        Assert.Equal("someone", (string?)Fields(editor)["credits"]);
    }

    [Fact]
    public void Broken_json_keeps_the_editor_in_advanced_and_fixing_it_rebuilds_the_form()
    {
        var editor = Editor();
        var good = editor.Text;
        editor.IsAdvanced = true;

        editor.Text = "{";
        editor.IsAdvanced = false;

        Assert.True(editor.IsAdvanced);
        Assert.Null(editor.Form);
        Assert.NotNull(editor.Error);

        editor.Text = good.Replace("Song", "Typed");
        editor.IsAdvanced = false;

        Assert.False(editor.IsAdvanced);
        Assert.Equal("Typed", editor.Form!.Title);
    }
}