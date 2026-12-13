using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

using Shirabe.Client.Localization;
using Shirabe.Client.Services;
using Shirabe.Client.ViewModels;
using Shirabe.Core.Lyrics;
using Shirabe.Core.Metadata;

namespace Shirabe.Client.Immersive;

/// <summary>Immersive mode: the song that is playing, over the whole window.</summary>
public partial class ImmersiveViewModel : ViewModelBase
{
    private readonly AppSettings _settings;

    /// <param name="lyricsSource">Where lyrics come from. Null: there are none.</param>
    /// <param name="metadata">Where the person's own fields come from. Null: the details panel shows none.</param>
    public ImmersiveViewModel(PlayerViewModel player, ILyricsSource? lyricsSource, AppSettings settings,
        IMetadataStore? metadata = null)
    {
        Details = new SongDetailsViewModel(player, metadata);
        _settings = settings;
        Player = player;
        Lyrics = new LyricsViewModel(player, lyricsSource, settings, immersive: true);
        Lyrics.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(LyricsViewModel.IsMissing)) OnPanelChanged();
        };
        settings.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(AppSettings.ImmersivePanel)) OnPanelChanged();
            if (e.PropertyName == nameof(AppSettings.ImmersiveReaction)) OnPropertyChanged(nameof(Reaction));
        };
        Presentation = Present();
        player.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(PlayerViewModel.HasMedia)) ToggleCommand.NotifyCanExecuteChanged();

            if (e.PropertyName is nameof(PlayerViewModel.Title) or nameof(PlayerViewModel.Subtitle)
                or nameof(PlayerViewModel.Album) or nameof(PlayerViewModel.ArtworkPath)
                or nameof(PlayerViewModel.CurrentTrack))
                Presentation = Present();
        };
        RefreshOnLanguageChange(nameof(FullScreenText), nameof(LyricsText));
    }

    public PlayerViewModel Player { get; }

    /// <summary>How strongly the background moves to the sound.</summary>
    public ImmersiveReaction Reaction => _settings.ImmersiveReaction;

    /// <summary>The lyrics panel of immersive mode, which scrolls on its own, apart from the side panel's.</summary>
    public LyricsViewModel Lyrics { get; }

    public SongDetailsViewModel Details { get; }

    /// <summary>Nothing has been done for a while, so the controls are out of sight. The view says so.</summary>
    [ObservableProperty]
    public partial bool IsIdle { get; set; }

    /// <summary>The panel the person chose.</summary>
    public ImmersivePanel Panel
    {
        get => _settings.ImmersivePanel;
        private set => _settings.ImmersivePanel = value;
    }

    /// <summary>The panel that is shown: none in place of lyrics a song does not have, so that the cover is centred.</summary>
    public ImmersivePanel EffectivePanel => IsLyricsMissing ? ImmersivePanel.None : Panel;

    public bool HasPanel => EffectivePanel != ImmersivePanel.None;

    public bool IsLyricsShown => EffectivePanel == ImmersivePanel.Lyrics;

    public bool IsQueueShown => EffectivePanel == ImmersivePanel.Queue;

    public bool IsDetailsShown => EffectivePanel == ImmersivePanel.Details;

    public bool IsLyricsChosen => Panel == ImmersivePanel.Lyrics;

    /// <summary>The lyrics are chosen, and the song turned out to have none.</summary>
    public bool IsLyricsMissing => IsLyricsChosen && Lyrics.IsMissing;

    /// <summary>The tooltip of the lyrics button.</summary>
    public string LyricsText => Loc.Get(IsLyricsMissing ? "LyricsPanel_NoLyrics" : "Player_Lyrics");

    /// <summary>Shows the lyrics beside the cover, or puts them away.</summary>
    [RelayCommand]
    private void ToggleLyrics() => Toggle(ImmersivePanel.Lyrics);

    [RelayCommand]
    private void ToggleQueue() => Toggle(ImmersivePanel.Queue);

    [RelayCommand]
    private void ToggleDetails() => Toggle(ImmersivePanel.Details);

    private void Toggle(ImmersivePanel panel) => Panel = Panel == panel ? ImmersivePanel.None : panel;

    private void OnPanelChanged()
    {
        ActivatePanels();
        foreach (var property in (string[])
                 [
                     nameof(Panel), nameof(EffectivePanel), nameof(HasPanel), nameof(IsLyricsShown),
                     nameof(IsQueueShown), nameof(IsDetailsShown),
                     nameof(IsLyricsChosen), nameof(IsLyricsMissing), nameof(LyricsText)
                 ])
            OnPropertyChanged(property);
    }

    partial void OnIsOpenChanged(bool value) => ActivatePanels();

    // Only the panel that can be seen looks anything up.
    private void ActivatePanels()
    {
        Lyrics.IsActive = IsOpen && IsLyricsChosen;
        Details.IsActive = IsOpen && Panel == ImmersivePanel.Details;
    }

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