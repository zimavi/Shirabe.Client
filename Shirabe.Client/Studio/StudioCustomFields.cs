using System.Collections.ObjectModel;
using System.Text.Json;
using System.Text.Json.Nodes;

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

using Shirabe.Client.Localization;
using Shirabe.Client.ViewModels;
using Shirabe.Metadata;

namespace Shirabe.Client.Studio;

/// <summary>
/// The extension fields of a document and their definitions. A value is edited the way the properties dialog edits it;
/// one the boxes cannot show is only listed, and edited as JSON.
/// </summary>
public sealed partial class CustomFieldsViewModel : ViewModelBase
{
    private readonly JsonObject _root;
    private readonly Action _changed;

    public CustomFieldsViewModel(MetadataDocument document, Action changed)
    {
        (_root, _changed) = (document.Root, changed);

        IsEditable = _root["fields"] is null or JsonObject && _root["definitions"] is null or JsonObject;
        if (!IsEditable) return;

        var definitions = document.Definitions;
        foreach (var key in Keys.Where(FieldKey.IsExtension))
        {
            var value = (_root["fields"] as JsonObject)?[key];
            Rows.Add(new CustomFieldRow(this, key, definitions.GetValueOrDefault(key), value));
        }
    }

    public bool IsEditable { get; }

    public ObservableCollection<CustomFieldRow> Rows { get; } = [];

    [ObservableProperty] public partial string NewName { get; set; } = "";

    /// <summary>The chosen <see cref="FieldType"/>, as its number: the drop-down lists them in that order.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanBeList))]
    public partial int NewTypeIndex { get; set; }

    [ObservableProperty] public partial bool NewIsList { get; set; }

    public bool CanBeList => (FieldType)NewTypeIndex != FieldType.Boolean;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNewError))]
    public partial string? NewError { get; set; }

    public bool HasNewError => NewError is not null;

    /// <summary>Every name the document uses, with a value or only a definition.</summary>
    private IEnumerable<string> Keys =>
        (_root["fields"] as JsonObject ?? []).Select(f => f.Key)
        .Union((_root["definitions"] as JsonObject ?? []).Select(d => d.Key));

    [RelayCommand(CanExecute = nameof(IsEditable))]
    private void Add()
    {
        var label = NewName.Trim();
        NewError = label.Length == 0 ? Loc.Get("Studio_FieldNameMissing")
            : Rows.Any(r => string.Equals(r.Name, label, StringComparison.CurrentCultureIgnoreCase))
                ? Loc.Get("Studio_FieldExists", label)
                : null;
        if (NewError is not null) return;

        var key = FieldKey.FromLabel(label, Keys);
        var definition = new FieldDefinition(key, (FieldType)NewTypeIndex, NewIsList && CanBeList, label);

        var entry = new JsonObject { ["type"] = definition.TypeName };
        if (definition.Multiple) entry["multiple"] = true;
        entry["label"] = label;
        Object("definitions")[key] = entry;

        // A switch always says something, so a yes/no field starts with its value.
        JsonNode? value = definition.Type == FieldType.Boolean ? JsonValue.Create(false) : null;
        if (value is not null) Object("fields")[key] = value;

        Rows.Add(new CustomFieldRow(this, key, definition, value));
        NewName = "";
        _changed();
    }

    internal void Remove(CustomFieldRow row)
    {
        (_root["fields"] as JsonObject)?.Remove(row.Key);
        if (_root["definitions"] is JsonObject definitions)
        {
            definitions.Remove(row.Key);
            if (definitions.Count == 0) _root.Remove("definitions");
        }

        Rows.Remove(row);
        _changed();
    }

    internal void Write(string key, JsonNode? value)
    {
        if (value is null) (_root["fields"] as JsonObject)?.Remove(key);
        else Object("fields")[key] = value;
        _changed();
    }

    internal void ShowProblems(IReadOnlyList<DocumentProblem> problems)
    {
        foreach (var row in Rows)
        {
            var own = problems.Where(p => IsAt(p.Path, $"fields.{row.Key}") || IsAt(p.Path, $"definitions.{row.Key}"))
                .Select(p => p.Message);
            var text = string.Join(Environment.NewLine, own);
            row.Problem = text.Length == 0 ? null : text;
        }

        static bool IsAt(string path, string at) =>
            path == at || path.StartsWith(at + ".", StringComparison.Ordinal) ||
            path.StartsWith(at + "[", StringComparison.Ordinal);
    }

    private JsonObject Object(string member)
    {
        if (_root[member] is not JsonObject found) _root[member] = found = new JsonObject();
        return found;
    }
}

public sealed partial class CustomFieldRow : ViewModelBase
{
    private readonly CustomFieldsViewModel _owner;

    /// <summary>The value as it was, put back when the boxes say the same again: nothing about it is lost.</summary>
    private readonly JsonNode? _original;

    internal CustomFieldRow(CustomFieldsViewModel owner, string key, FieldDefinition? definition, JsonNode? value)
    {
        (_owner, Key, _original) = (owner, key, value?.DeepClone());
        Name = definition?.DisplayName ?? key;

        var element = value is null ? (JsonElement?)null : JsonSerializer.SerializeToElement(value);
        if (definition is not null && (element is null || FieldEditorViewModel.CanShow(definition, element.Value)))
        {
            Editor = new FieldEditorViewModel(definition, element, isNewDefinition: false);
            Editor.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName is nameof(Editor.Text) or nameof(Editor.Flag)) _owner.Write(Key, Value(Editor));
            };
        }
        else
        {
            Raw = value?.ToJsonString() ?? "";
        }
    }

    public string Key { get; }

    public string Name { get; }

    /// <summary>Null when the field has no usable definition, or a value the boxes cannot show.</summary>
    public FieldEditorViewModel? Editor { get; }

    public bool HasEditor => Editor is not null;

    public string Raw { get; } = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasProblem))]
    public partial string? Problem { get; set; }

    public bool HasProblem => Problem is not null;

    [RelayCommand]
    private void Remove() => _owner.Remove(this);

    private JsonNode? Value(FieldEditorViewModel editor)
    {
        if (!editor.IsChanged) return _original?.DeepClone();

        // What does not fit the type is written as typed, so the standard's check reports it and nothing is saved.
        if (!editor.TryBuild(out var built, out _))
        {
            var lines = editor.Text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            return editor.Definition.Multiple
                ? new JsonArray([.. lines.Select(line => (JsonNode)JsonValue.Create(line))])
                : JsonValue.Create(editor.Text.Trim());
        }

        if (built is not { } value) return null;
        var node = JsonNode.Parse(value.GetRawText())!;
        if (editor.Definition.Type != FieldType.Link) return node;

        // A link whose address did not change keeps its label, hash and everything else.
        var written = (_original is JsonArray list ? [.. list] : new[] { _original }).OfType<JsonObject>().ToList();
        JsonNode Kept(JsonNode link) =>
            written.FirstOrDefault(w => w["url"]?.ToJsonString() == link["url"]?.ToJsonString())?.DeepClone() ??
            link.DeepClone();

        return node is JsonArray links ? new JsonArray([.. links.Select(link => Kept(link!))]) : Kept(node);
    }
}