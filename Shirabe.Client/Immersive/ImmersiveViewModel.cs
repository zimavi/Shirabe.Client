using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

using Shirabe.Client.Localization;
using Shirabe.Client.ViewModels;

namespace Shirabe.Client.Immersive;

/// <summary>Immersive mode: the song that is playing, over the whole window.</summary>
public partial class ImmersiveViewModel : ViewModelBase
{
    public ImmersiveViewModel(PlayerViewModel player)
    {
        Player = player;
        Presentation = Present();
        player.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(PlayerViewModel.HasMedia)) ToggleCommand.NotifyCanExecuteChanged();

            if (e.PropertyName is nameof(PlayerViewModel.Title) or nameof(PlayerViewModel.Subtitle)
                or nameof(PlayerViewModel.Album) or nameof(PlayerViewModel.ArtworkPath)
                or nameof(PlayerViewModel.CurrentTrack))
                Presentation = Present();
        };
        RefreshOnLanguageChange(nameof(FullScreenText));
    }

    public PlayerViewModel Player { get; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ToggleCommand))]
    public partial bool IsOpen { get; private set; }

    /// <summary>The window fills the screen. The view applies it to the window, and follows what the window does.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FullScreenText))]
    public partial bool IsFullScreen { get; set; }

    /// <summary>What the full screen button will do now.</summary>
    public string FullScreenText => Loc.Get(IsFullScreen ? "Immersive_ExitFullScreen" : "Immersive_FullScreen");

    [ObservableProperty]
    public partial NowPlayingPresentation Presentation { get; private set; }

    /// <summary>Opens it, if there is a song to show, or closes it.</summary>
    [RelayCommand(CanExecute = nameof(CanToggle))]
    private void Toggle() => IsOpen = !IsOpen;

    private bool CanToggle() => IsOpen || Player.HasMedia;

    [RelayCommand]
    public void Close() => IsOpen = false;

    [RelayCommand]
    private void ToggleFullScreen() => IsFullScreen = !IsFullScreen;

    private NowPlayingPresentation Present() =>
        new(Player.Title, Player.Subtitle, Player.CurrentTrack?.Artists ?? [], Player.Album, Player.ArtworkPath);
}