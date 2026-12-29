using System.Collections.ObjectModel;

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

using Shirabe.Client.Localization;
using Shirabe.Core.Library;

namespace Shirabe.Client.ViewModels;

/// <summary>The dialog listing the songs excluded from a smart playlist, to take an exclusion back.</summary>
public partial class ExcludedSongsViewModel(IPlaylistStore store, Guid playlistId, IReadOnlyList<TrackSummary> songs)
    : DialogViewModel
{
    public ObservableCollection<TrackSummary> Songs { get; } = [.. songs];

    [ObservableProperty] public partial string? ErrorMessage { get; private set; }

    /// <summary>A song is allowed again.</summary>
    public event EventHandler? Changed;

    [RelayCommand]
    private async Task AllowAgainAsync(TrackSummary? song)
    {
        if (song is null) return;

        try
        {
            await store.SetChoiceAsync(playlistId, song.RecordingId, SongChoice.None);
        }
        catch (Exception ex)
        {
            ErrorMessage = Loc.Get("Playlists_ChangeFailed", ex.Message);
            return;
        }

        ErrorMessage = null;
        Songs.Remove(song);
        Changed?.Invoke(this, EventArgs.Empty);
        if (Songs.Count == 0) Close();
    }
}
