using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

using Shirabe.Client.Localization;
using Shirabe.Core.Library;

namespace Shirabe.Client.ViewModels;

/// <summary>The dialog that creates a playlist or renames one. Nothing is stored until Save.</summary>
public partial class PlaylistEditorViewModel : ViewModelBase
{
    private readonly IPlaylistStore _store;
    private readonly PlaylistSummary? _playlist;
    private readonly IReadOnlyList<Guid>? _songs;

    /// <param name="playlist">The playlist to rename; null creates a new one.</param>
    /// <param name="songs">What a new playlist holds from the start.</param>
    public PlaylistEditorViewModel(IPlaylistStore store, PlaylistSummary? playlist = null,
        IReadOnlyList<Guid>? songs = null)
    {
        _store = store;
        _playlist = playlist;
        _songs = songs;
        Name = playlist?.Name ?? "";
    }

    public string Title => Loc.Get(_playlist is null ? "Playlists_New" : "Playlists_RenameTitle");

    public string SaveText => Loc.Get(_playlist is null ? "Playlists_Create" : "Playlists_Save");

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    public partial string Name { get; set; }

    [ObservableProperty] public partial string? ErrorMessage { get; private set; }

    /// <summary>The playlist was stored; carries its id. Raised after <see cref="Closed"/>.</summary>
    public event EventHandler<Guid>? Saved;

    /// <summary>The dialog is done, saved or not.</summary>
    public event EventHandler? Closed;

    private bool CanSave() => !string.IsNullOrWhiteSpace(Name);

    [RelayCommand(CanExecute = nameof(CanSave))]
    private async Task SaveAsync()
    {
        Guid id;
        try
        {
            if (_playlist is null) id = await _store.CreateAsync(Name, _songs);
            else
            {
                id = _playlist.Id;
                await _store.UpdateAsync(id, Name, _playlist.Description);
            }
        }
        catch (Exception ex)
        {
            // The dialog stays open, so what was typed is not lost.
            ErrorMessage = Loc.Get("Playlists_ChangeFailed", ex.Message);
            return;
        }

        Closed?.Invoke(this, EventArgs.Empty);
        Saved?.Invoke(this, id);
    }

    [RelayCommand]
    private void Cancel() => Closed?.Invoke(this, EventArgs.Empty);
}