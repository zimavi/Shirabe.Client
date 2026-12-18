using System.Collections.ObjectModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

using Shirabe.Client.ViewModels;
using Shirabe.Metadata;

namespace Shirabe.Client.Studio;

/// <summary>
/// The fields of one document, edited in place in its JSON: whatever the form does not show stays as it was. A blank field
/// removes its member, and a value of the wrong shape is left alone until the person types over it.
/// </summary>
public sealed class StudioFormViewModel : ViewModelBase
{
    private readonly Action _changed;

    public StudioFormViewModel(MetadataDocument document, Action changed)
    {
        Document = document;
        _changed = changed;

        var root = document.Root;
        Identifiers = new FormSection(root, "subject", "identifiers", (n, s) => new IdentifierRow(n, s),
            () => new JsonObject(), changed);
        Credits = new FormSection(root, "fields", "credits", (n, s) => new CreditRow(n, s),
            () => new JsonObject { ["role"] = "artist" }, changed);
        Releases = new FormSection(root, "fields", "releases", (n, s) => new ReleaseRow(n, s),
            () => new JsonObject(), changed);
        Artwork = new FormSection(root, "fields", "artwork", (n, s) => new LinkRow(n, s),
            () => new JsonObject { ["role"] = "front" }, changed);
        Video = new FormSection(root, "fields", "video", (n, s) => new LinkRow(n, s), () => new JsonObject(), changed);
        Links = new FormSection(root, "fields", "links", (n, s) => new LinkRow(n, s), () => new JsonObject(), changed);
        Custom = new CustomFieldsViewModel(document, changed);
    }

    public MetadataDocument Document { get; }

    public static IReadOnlyList<string> Layers { get; } = [.. StandardVocabulary.Layers];

    public static IReadOnlyList<string> SourceKinds { get; } = [.. StandardVocabulary.SourceKinds];

    public static IReadOnlyList<string> Roles { get; } = [.. StandardVocabulary.CoreRoles];

    public static IReadOnlyList<string> ArtworkRoles { get; } = [.. StandardVocabulary.LinkRoles];

    public static IReadOnlyList<string> Schemes { get; } = [.. StandardVocabulary.IdentifierSchemes];

    public static IReadOnlyList<string> Licenses { get; } =
        ["CC0-1.0", "CC-BY-4.0", "CC-BY-SA-4.0", "all-rights-reserved", "unknown"];

    // A drop-down with a fixed list writes null when the document has a value it does not offer: that is not an edit.
    public string Layer { get => Get("layer"); set { if (value is not null) Set(value, "layer"); } }

    public string SourceKind
    {
        get => Get("source", "kind");
        set { if (value is not null) Set(value, "source", "kind"); }
    }

    public string SourceName { get => Get("source", "name"); set => Set(value, "source", "name"); }

    public string SubjectId => Get("subject", "id");

    public string Title { get => Get("fields", "title"); set => Set(value, "fields", "title"); }

    public string Description { get => Get("fields", "description"); set => Set(value, "fields", "description"); }

    /// <summary>The form has no editor for a timeline: it is kept, and edited as JSON.</summary>
    public bool HasPresentation => Document.HasPresentation;

    public FormSection Identifiers { get; }
    public FormSection Credits { get; }
    public FormSection Releases { get; }
    public FormSection Artwork { get; }
    public FormSection Video { get; }
    public FormSection Links { get; }
    public CustomFieldsViewModel Custom { get; }

    /// <summary>Puts each problem on the row it is about.</summary>
    public void ShowProblems(IReadOnlyList<DocumentProblem> problems)
    {
        foreach (var section in new[] { Identifiers, Credits, Releases, Artwork, Video, Links })
            section.ShowProblems(problems);
        Custom.ShowProblems(problems);
    }

    private string Get(params string[] path) => FormJson.Get(Document.Root, path);

    private void Set(string? value, params string[] path)
    {
        if (FormJson.Set(Document.Root, value, number: false, path)) _changed();
    }
}

/// <summary>One list of the document (credits, releases, ...) as rows. An emptied list is removed from the document.</summary>
public sealed partial class FormSection : ViewModelBase
{
    private readonly JsonObject _root;
    private readonly string _owner;
    private readonly string _member;
    private readonly Func<JsonObject, FormSection, FormRow> _row;
    private readonly Func<JsonObject> _blank;

    public FormSection(JsonObject root, string owner, string member, Func<JsonObject, FormSection, FormRow> row,
        Func<JsonObject> blank, Action changed)
    {
        (_root, _owner, _member, _row, _blank, Changed) = (root, owner, member, row, blank, changed);

        // A list the form cannot read is not touched: rows would drop or reorder what it does not understand.
        var ownerNode = root[owner];
        var written = (ownerNode as JsonObject)?[member];
        IsEditable = ownerNode is null or JsonObject &&
                     (written is null || written is JsonArray list && list.All(item => item is JsonObject));

        if (IsEditable && written is JsonArray items)
            foreach (var item in items)
                Rows.Add(row((JsonObject)item!, this));
    }

    internal Action Changed { get; }

    internal string Member => _member;

    /// <summary>False when the document has something else under this name: it can only be fixed as JSON.</summary>
    public bool IsEditable { get; }

    public ObservableCollection<FormRow> Rows { get; } = [];

    [RelayCommand(CanExecute = nameof(IsEditable))]
    private void Add() => Insert(Rows.Count, _blank());

    internal void Duplicate(FormRow row) => Insert(Rows.IndexOf(row) + 1, (JsonObject)row.Node.DeepClone());

    internal void Remove(FormRow row)
    {
        var index = Rows.IndexOf(row);
        if (index < 0) return;

        var list = List!;
        list.RemoveAt(index);
        Rows.RemoveAt(index);
        if (list.Count == 0) ((JsonObject)_root[_owner]!).Remove(_member);
        Changed();
    }

    internal void Move(FormRow row, int by)
    {
        var from = Rows.IndexOf(row);
        var to = from + by;
        if (from < 0 || to < 0 || to >= Rows.Count) return;

        var list = List!;
        var node = list[from];
        list.RemoveAt(from);
        list.Insert(to, node);
        Rows.Move(from, to);
        Changed();
    }

    internal void ShowProblems(IReadOnlyList<DocumentProblem> problems)
    {
        for (var i = 0; i < Rows.Count; i++)
        {
            var path = $"{_owner}.{_member}[{i}]";
            var own = problems.Where(p => p.Path == path || p.Path.StartsWith(path + ".", StringComparison.Ordinal))
                .Select(p => p.Path == path ? p.Message : $"{p.Path[(path.Length + 1)..]}: {p.Message}");
            var text = string.Join(Environment.NewLine, own);
            Rows[i].Problem = text.Length == 0 ? null : text;
        }
    }

    private JsonArray? List => (_root[_owner] as JsonObject)?[_member] as JsonArray;

    private void Insert(int index, JsonObject node)
    {
        if (_root[_owner] is not JsonObject owner) _root[_owner] = owner = new JsonObject();
        if (owner[_member] is not JsonArray list) owner[_member] = list = new JsonArray();

        list.Insert(index, node);
        Rows.Insert(index, _row(node, this));
        Changed();
    }
}

public abstract partial class FormRow(JsonObject node, FormSection section) : ViewModelBase
{
    internal JsonObject Node { get; } = node;

    /// <summary>What the standard says about this row, or null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasProblem))]
    public partial string? Problem { get; set; }

    public bool HasProblem => Problem is not null;

    [RelayCommand]
    private void Remove() => section.Remove(this);

    [RelayCommand]
    private void Duplicate() => section.Duplicate(this);

    [RelayCommand]
    private void MoveUp() => section.Move(this, -1);

    [RelayCommand]
    private void MoveDown() => section.Move(this, 1);

    protected string Get(params string[] path) => FormJson.Get(Node, path);

    protected void Set(string? value, string[] path, bool number = false, [CallerMemberName] string name = "")
    {
        if (!FormJson.Set(Node, value, number, path)) return;

        OnPropertyChanged(name);
        section.Changed();
    }
}

public sealed class IdentifierRow(JsonObject node, FormSection section) : FormRow(node, section)
{
    public string Scheme { get => Get("scheme"); set => Set(value, ["scheme"]); }
    public string Value { get => Get("value"); set => Set(value, ["value"]); }
}

public sealed class CreditRow(JsonObject node, FormSection section) : FormRow(node, section)
{
    public string Role { get => Get("role"); set => Set(value, ["role"]); }
    public string ArtistName { get => Get("artist", "name"); set => Set(value, ["artist", "name"]); }
    public string ArtistId { get => Get("artist", "id"); set => Set(value, ["artist", "id"]); }
    public string Note { get => Get("note"); set => Set(value, ["note"]); }
}

public sealed class ReleaseRow(JsonObject node, FormSection section) : FormRow(node, section)
{
    public string Title { get => Get("title"); set => Set(value, ["title"]); }
    public string Date { get => Get("date"); set => Set(value, ["date"]); }
    public string Disc { get => Get("disc"); set => Set(value, ["disc"], number: true); }
    public string Track { get => Get("track"); set => Set(value, ["track"], number: true); }
    public string Id { get => Get("id"); set => Set(value, ["id"]); }
}

/// <summary>A link of <c>artwork</c>, <c>video</c> or <c>links</c>; only artwork shows the role.</summary>
public sealed class LinkRow(JsonObject node, FormSection section) : FormRow(node, section)
{
    public bool HasRole { get; } = section.Member == "artwork";

    public string Url { get => Get("url"); set => Set(value, ["url"]); }
    public string Role { get => Get("role"); set => Set(value, ["role"]); }
    public string Label { get => Get("label"); set => Set(value, ["label"]); }
    public string Mime { get => Get("mime"); set => Set(value, ["mime"]); }
    public string Sha256 { get => Get("sha256"); set => Set(value, ["sha256"]); }
    public string Width { get => Get("width"); set => Set(value, ["width"], number: true); }
    public string Height { get => Get("height"); set => Set(value, ["height"], number: true); }
    public string License { get => Get("rights", "license"); set => Set(value, ["rights", "license"]); }
    public string Holder { get => Get("rights", "holder"); set => Set(value, ["rights", "holder"]); }
    public string Evidence { get => Get("rights", "evidence"); set => Set(value, ["rights", "evidence"]); }
}

/// <summary>Reading and writing one value of a document as the text of a box.</summary>
internal static class FormJson
{
    public static string Get(JsonObject start, string[] path)
    {
        JsonNode? node = start;
        foreach (var key in path) node = (node as JsonObject)?[key];

        return node is JsonValue value
            ? value.TryGetValue<string>(out var text) ? text : value.ToJsonString()
            : "";
    }

    /// <summary>False when nothing changed. Something that is not an object on the way is never replaced.</summary>
    public static bool Set(JsonObject start, string? text, bool number, string[] path)
    {
        text ??= "";
        if (Get(start, path) == text) return false;

        var parent = start;
        foreach (var key in path[..^1])
        {
            if (parent[key] is null) parent[key] = new JsonObject();
            if (parent[key] is not JsonObject next) return false;
            parent = next;
        }

        var leaf = path[^1];
        if (string.IsNullOrWhiteSpace(text))
        {
            var removed = parent.Remove(leaf);
            // An artist or rights object that only this box filled goes with it.
            if (path.Length > 1 && path[0] is "artist" or "rights" && parent.Count == 0) start.Remove(path[0]);
            return removed;
        }

        parent[leaf] = number && long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var whole)
            ? JsonValue.Create(whole)
            : JsonValue.Create(text);
        return true;
    }
}