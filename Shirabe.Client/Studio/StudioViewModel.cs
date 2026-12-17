using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

using Shirabe.Client.Localization;
using Shirabe.Client.Services;
using Shirabe.Client.ViewModels;
using Shirabe.Core.Library;
using Shirabe.Core.Metadata;
using Shirabe.Metadata;

namespace Shirabe.Client.Studio;

/// <summary>
/// Studio: works with Shirabe Metadata documents. For now only on this computer: open a <c>.shirabe.json</c> file, see
/// whether it follows the standard and what it says, and apply it to a song of the library. Nothing is uploaded.
/// </summary>
/// <param name="library">The songs a document can be applied to. Null: documents can only be looked at.</param>
/// <param name="documents">Where applying puts the document. Null: documents can only be looked at.</param>
public partial class StudioViewModel(IFilePicker filePicker, ILibrary? library = null, IDocumentStore? documents = null)
    : ViewModelBase
{
    /// <summary>Larger files are refused: a document is a few kilobytes, and this keeps a wrong file from being read whole.</summary>
    private const long MaxFileBytes = 4 * 1024 * 1024;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDocuments), nameof(ShowDocuments), nameof(ShowEmptyState))]
    public partial IReadOnlyList<StudioDocumentViewModel> Documents { get; set; } = [];

    /// <summary>The file the documents come from.</summary>
    [ObservableProperty]
    public partial string? FilePath { get; set; }

    /// <summary>Why the file could not be opened at all.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError), nameof(ShowEmptyState))]
    public partial string? Error { get; set; }

    /// <summary>The dialog for choosing the song to apply a document to, while it is open.</summary>
    [ObservableProperty]
    public partial StudioApplyViewModel? Applying { get; set; }

    /// <summary>The editor, while a document is being written or changed. It takes the place of the opened documents.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEditing), nameof(ShowDocuments), nameof(ShowEmptyState))]
    public partial StudioEditorViewModel? Editor { get; set; }

    /// <summary>The dialog for choosing the song (and layer) of a new document, while it is open.</summary>
    [ObservableProperty]
    public partial SongPickerViewModel? Picking { get; set; }

    public bool IsEditing => Editor is not null;

    public bool HasDocuments => Documents.Count > 0;

    public bool ShowDocuments => HasDocuments && !IsEditing;

    public bool HasError => Error is not null;

    public bool ShowEmptyState => !HasDocuments && !HasError && !IsEditing;

    [RelayCommand]
    private async Task OpenAsync()
    {
        var path = await filePicker.PickOpenAsync("Open a metadata document", "Shirabe metadata", "*.json");
        if (path is not null) await OpenPathAsync(path);
    }

    /// <summary>Opens and checks the documents in a file. A file that cannot be read is reported, never thrown.</summary>
    public async Task OpenPathAsync(string path)
    {
        if (HasUnsavedWork()) return;

        Error = null;
        try
        {
            if (new FileInfo(path).Length > MaxFileBytes)
            {
                Fail(path,
                    $"The file is larger than {MaxFileBytes / 1024 / 1024} MB, which is far more than a metadata document.");
                return;
            }

            var json = await File.ReadAllTextAsync(path);
            if (!MetadataDocument.TryParseFile(json, out var found, out var error))
            {
                Fail(path, error!);
                return;
            }

            Editor = null;
            FilePath = path;
            _fileText = json;
            Documents = [.. found.Select(Card)];
            if (Documents.Count == 1) EditDocument(Documents[0]); // nothing to choose from
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Fail(path, ex is FileNotFoundException ? "The file was not found." : ex.Message);
        }
    }

    /// <summary>
    /// Starts a new document. With a library the person chooses the song and the layer, and the song's tags prefill it; without
    /// one it is a blank personal document.
    /// </summary>
    [RelayCommand]
    private async Task NewDocumentAsync()
    {
        if (HasUnsavedWork()) return;

        if (library is null)
        {
            OpenEditor(DocumentTemplates.New(Guid.NewGuid(), "personal", DateTime.UtcNow).ToJson(), null,
                "New document");
            return;
        }

        IReadOnlyList<TrackSummary> songs;
        try
        {
            songs = await library.GetTracksAsync();
        }
        catch (Exception ex)
        {
            Error = $"Could not load the library: {ex.Message}";
            return;
        }

        var picker = new SongPickerViewModel(songs, "New document for a song", "Create", chooseLayer: true);
        picker.Picked += (_, _) =>
        {
            Picking = null;
            if (picker.SelectedSong is not { } song) return;

            var template = DocumentTemplates.New(song.RecordingId, picker.SelectedLayer, DateTime.UtcNow, song.Title,
                song.Artists, song.Album);
            OpenEditor(template.ToJson(), song, $"New {picker.SelectedLayer} document for \"{song.Title}\"");
        };
        picker.Closed += (_, _) => Picking = null;
        Picking = picker;
    }

    /// <summary>
    /// Edits an opened document in the editor. "Save" writes back to the file only when this is all the file holds.
    /// </summary>
    [RelayCommand]
    private void EditDocument(StudioDocumentViewModel? document)
    {
        if (document is null) return;

        (string, string)? file = Documents is [var only] && ReferenceEquals(only, document) && FilePath is { } path
            ? (path, _fileText)
            : null;
        OpenEditor(document.Json, null, Loc.Get("Studio_Editing", document.Heading), file);
    }

    private string _fileText = "";

    private StudioDocumentViewModel Card(MetadataDocument document) =>
        new(document, library is not null && documents is not null);

    private bool HasUnsavedWork()
    {
        if (Editor is not { HasUnsavedChanges: true }) return false;

        Error = Loc.Get("Studio_Unsaved");
        return true;
    }

    /// <summary>Opens the editor on a document. Also how the properties dialog hands over a document of a song.</summary>
    public void OpenEditor(string json, TrackSummary? target, string heading, (string Path, string Content)? file = null)
    {
        if (HasUnsavedWork()) return;

        var editor = new StudioEditorViewModel(filePicker, documents, library, heading, json, target, file);
        editor.Closed += (_, _) =>
        {
            Editor = null;
            Error = null;
            if (!HasDocuments) FilePath = null;
        };
        // The card behind the editor shows what the file holds now.
        editor.SavedBack += (_, content) =>
        {
            _fileText = content;
            if (MetadataDocument.TryParseFile(content, out var saved, out string? _)) Documents = [.. saved.Select(Card)];
        };
        Editor = editor;
    }

    /// <summary>Opens the dialog for choosing the song a document is applied to.</summary>
    [RelayCommand]
    private async Task ApplyToSongAsync(StudioDocumentViewModel? document)
    {
        if (document is not { CanApply: true } || library is null || documents is null) return;

        IReadOnlyList<TrackSummary> songs;
        try
        {
            songs = await library.GetTracksAsync();
        }
        catch (Exception ex)
        {
            Error = $"Could not load the library: {ex.Message}";
            return;
        }

        var dialog = new StudioApplyViewModel(documents, songs, document.Document, document.Heading);
        dialog.Closed += (_, _) => Applying = null;
        Applying = dialog;
    }

    private void Fail(string path, string message)
    {
        FilePath = path;
        Documents = [];
        Error = message;
    }
}