using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

using Shirabe.Client.Localization;
using Shirabe.Client.Services;
using Shirabe.Core.Library;

namespace Shirabe.Client.ViewModels;

/// <summary>
/// The dialog that creates a playlist or edits its name, description and cover. Nothing is stored until Save.
/// </summary>
public partial class PlaylistEditorViewModel : DialogViewModel
{
    private static readonly string[] PicturePatterns = ["*.jpg", "*.jpeg", "*.png", "*.gif", "*.bmp", "*.webp"];

    private readonly IPlaylistStore _store;
    private readonly PlaylistSummary? _playlist;
    private readonly IReadOnlyList<Guid>? _songs;
    private readonly IFilePicker? _filePicker;

    // The playlist a Save that failed halfway had already created: saving again must not make a second one.
    private Guid? _createdId;

    // What Save has to do with the cover: set this file, remove the cover, or (neither) leave it alone.
    private string? _chosenPicture;
    private bool _removePicture;

    /// <param name="playlist">The playlist to edit; null creates a new one.</param>
    /// <param name="songs">What a new playlist holds from the start.</param>
    /// <param name="filePicker">Null: no picture can be chosen.</param>
    /// <param name="smart">The rules, for a smart playlist; null for an ordinary one.</param>
    /// <param name="copyOf">A new playlist starts with this one's name, description and chosen cover.</param>
    public PlaylistEditorViewModel(IPlaylistStore store, PlaylistSummary? playlist = null,
        IReadOnlyList<Guid>? songs = null, IFilePicker? filePicker = null, SmartRulesViewModel? smart = null,
        PlaylistSummary? copyOf = null)
    {
        Smart = smart;
        _store = store;
        _playlist = playlist;
        _songs = songs;
        _filePicker = filePicker;
        Name = playlist?.Name ?? "";
        Description = playlist?.Description;
        if (copyOf is not null)
        {
            Name = copyOf.Name;
            Description = copyOf.Description;
            if (copyOf.HasCustomCover) _chosenPicture = copyOf.ArtworkPath;
        }

        if (smart is not null)
            smart.PresetChosen += (_, name) =>
            {
                // A name the person typed stays.
                if (string.IsNullOrWhiteSpace(Name) || Name == _presetName) Name = name;
                _presetName = name;
            };
    }

    private string? _presetName;

    public SmartRulesViewModel? Smart { get; }

    public double DialogWidth => Smart is null ? 520 : 720;

    public string Title => Loc.Get(_playlist is null
        ? Smart is null ? "Playlists_New" : "Smart_New"
        : "Playlists_EditTitle");

    public string SaveText => Loc.Get(_playlist is null ? "Playlists_Create" : "Common_Save");

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    public partial string Name { get; set; }

    [ObservableProperty] public partial string? Description { get; set; }

    [ObservableProperty] public partial string? ErrorMessage { get; private set; }

    /// <summary>
    /// The picture to show in the dialog; null for none. After removing a chosen cover this is empty, although the
    /// playlist will show the cover of a song once saved.
    /// </summary>
    public string? PreviewPath => _chosenPicture ?? (_removePicture ? null : _playlist?.ArtworkPath);

    public bool CanChoosePicture => _filePicker is not null;

    private bool CanRemovePicture() =>
        _chosenPicture is not null || (!_removePicture && _playlist?.HasCustomCover == true);

    /// <summary>The playlist was stored; carries its id. Raised after <see cref="DialogViewModel.Closed"/>.</summary>
    public event EventHandler<Guid>? Saved;

    [RelayCommand]
    private async Task ChoosePictureAsync()
    {
        if (_filePicker is null) return;

        var path = await _filePicker.PickOpenAsync(Loc.Get("Playlists_ChoosePicture"), Loc.Get("Playlists_Pictures"),
            PicturePatterns);
        if (path is null) return;

        _chosenPicture = path;
        _removePicture = false;
        PictureChanged();
    }

    [RelayCommand(CanExecute = nameof(CanRemovePicture))]
    private void RemovePicture()
    {
        _chosenPicture = null;
        _removePicture = _playlist?.HasCustomCover == true || _createdId is not null;
        PictureChanged();
    }

    private void PictureChanged()
    {
        ErrorMessage = null;
        OnPropertyChanged(nameof(PreviewPath));
        RemovePictureCommand.NotifyCanExecuteChanged();
    }

    private bool CanSave() => !string.IsNullOrWhiteSpace(Name);

    [RelayCommand(CanExecute = nameof(CanSave))]
    private async Task SaveAsync()
    {
        Guid id;
        try
        {
            var existing = _playlist?.Id ?? _createdId;
            id = existing ?? (_createdId = Smart is null
                ? await _store.CreateAsync(Name, _songs)
                : await _store.CreateSmartAsync(Name, Smart.Build())).Value;
            if (Smart is not null && existing is not null) await _store.SetRulesAsync(id, Smart.Build());
            // The picture first, as it is what most likely fails: then nothing else of an edit has changed yet.
            if (_chosenPicture is not null || _removePicture) await _store.SetCoverAsync(id, _chosenPicture);
            await _store.UpdateAsync(id, Name, Description);
        }
        catch (InvalidDataException)
        {
            ErrorMessage = Loc.Get("Playlists_PictureUnusable");
            return;
        }
        catch (Exception ex)
        {
            // The dialog stays open, so what was typed is not lost.
            ErrorMessage = Loc.Get("Playlists_ChangeFailed", ex.Message);
            return;
        }

        Close();
        Saved?.Invoke(this, id);
    }

    protected override void Cancel()
    {
        Close();
        // A new playlist whose picture or description failed is there all the same, and the pages have to show it.
        if (_createdId is { } id) Saved?.Invoke(this, id);
    }
}