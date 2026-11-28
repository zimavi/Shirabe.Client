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
}