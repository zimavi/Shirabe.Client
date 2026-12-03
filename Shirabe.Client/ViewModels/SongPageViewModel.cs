using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

using Shirabe.Core.Library;

namespace Shirabe.Client.ViewModels;

/// <summary>A page that lists songs, and so can open the properties of one over itself.</summary>
public abstract partial class SongPageViewModel(Func<TrackSummary, PropertiesViewModel>? propertiesFactory)
    : ViewModelBase
{
    /// <summary>The open properties dialog, or null. It is shown over the page.</summary>
    [ObservableProperty]
    public partial PropertiesViewModel? Properties { get; set; }

    /// <summary>Raised when the person wants to edit a document of a song in Studio. The shell shows Studio.</summary>
    public event EventHandler<StudioEditRequest>? EditInStudioRequested;

    /// <summary>Opens the properties dialog (custom fields and file tags) of a song, over this page.</summary>
    [RelayCommand(CanExecute = nameof(CanShowProperties))]
    private async Task ShowPropertiesAsync(TrackSummary? track)
    {
        if (track is null || propertiesFactory is null) return;

        var dialog = propertiesFactory(track);
        dialog.Closed += (_, _) => Properties = null;
        dialog.DocumentKept += async (_, _) => await LoadAsync();
        dialog.CanEditInStudio = EditInStudioRequested is not null;
        dialog.EditRequested += (_, document) =>
        {
            Properties = null;
            EditInStudioRequested?.Invoke(this, new StudioEditRequest(track, document));
        };
        Properties = dialog;
        await dialog.LoadAsync();
    }

    private bool CanShowProperties() => propertiesFactory is not null;

    /// <summary>Reads what the page lists again. Says so itself when that fails.</summary>
    public abstract Task LoadAsync();

    /// <summary>Where "back" leads when another page sent the person here; null: to this page's own list.</summary>
    public Func<Task>? Return
    {
        get;
        set
        {
            field = value;
            OnReturnChanged();
        }
    }

    protected virtual void OnReturnChanged()
    {
    }

    /// <summary>"Add to playlist" for the songs of this page; the shell sets it. Null: there are no playlists.</summary>
    public PlaylistActions? PlaylistActions { get; set; }

    /// <summary>The person pressed an artist's name. The shell shows that artist.</summary>
    public event EventHandler<string>? ArtistRequested;

    /// <summary>The person opened an album that another page shows. The shell shows it.</summary>
    public event EventHandler<AlbumSummary>? AlbumRequested;

    [RelayCommand]
    private void ShowArtist(string? name)
    {
        if (name is not null) ArtistRequested?.Invoke(this, name);
    }

    protected void RequestAlbum(AlbumSummary album) => AlbumRequested?.Invoke(this, album);
}