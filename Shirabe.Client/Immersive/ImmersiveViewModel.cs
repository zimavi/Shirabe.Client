using System.Diagnostics;

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

using Shirabe.Client.Localization;
using Shirabe.Client.Services;
using Shirabe.Client.ViewModels;
using Shirabe.Core.Lyrics;
using Shirabe.Core.Metadata;
using Shirabe.Core.Playback;

namespace Shirabe.Client.Immersive;

/// <summary>Immersive mode: the song that is playing, over the whole window.</summary>
public partial class ImmersiveViewModel : ViewModelBase
{
    private readonly AppSettings _settings;
    private bool _videoFailed; // the loaded song's video could not be read, so it counts as having none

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
            if (e.PropertyName == nameof(LyricsViewModel.Caption))
                OnPropertyChanged(nameof(Caption));
        };
        settings.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(AppSettings.ImmersivePanel)) OnPanelChanged();
            if (e.PropertyName == nameof(AppSettings.ImmersiveReaction)) OnPropertyChanged(nameof(Reaction));
            if (e.PropertyName == nameof(AppSettings.ImmersiveVideo)) OnPanelChanged();
            if (e.PropertyName == nameof(AppSettings.VideoHardwareDecoding) && Video is not null)
                Video.HardwareDecoding = settings.VideoHardwareDecoding; // from the next time a video is opened
            if (e.PropertyName is nameof(AppSettings.VideoCodecs) or nameof(AppSettings.FFmpegFolder) && Video is not null)
                SetVideoCodecs(); // from the next song
            if (e.PropertyName == nameof(AppSettings.DownloadVideosEnabled) && Video is not null)
            {
                Video.DownloadLinks = settings.DownloadVideosEnabled;
                OnPanelChanged();
            }
        };
        if (Video is not null)
        {
            Video.HardwareDecoding = settings.VideoHardwareDecoding;
            SetVideoCodecs();
            Video.DownloadLinks = settings.DownloadVideosEnabled;
            Video.DownloadChanged += (_, _) => OnUiThread(() =>
            {
                OnPropertyChanged(nameof(DownloadText));
                OnPropertyChanged(nameof(IsDownloadShown));
            });
            Video.VideoChanged += (_, _) => OnUiThread(() => SetVideoFailed(false));
            Video.Failed += (_, reason) => OnUiThread(() =>
            {
                Trace.WriteLine($"The video cannot be shown: {reason}");
                SetVideoFailed(true);
            });
        }
        Presentation = Present();
        player.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(PlayerViewModel.HasMedia)) ToggleCommand.NotifyCanExecuteChanged();

            if (e.PropertyName is nameof(PlayerViewModel.Title) or nameof(PlayerViewModel.Subtitle)
                or nameof(PlayerViewModel.Album) or nameof(PlayerViewModel.ArtworkPath)
                or nameof(PlayerViewModel.CurrentTrack))
                Presentation = Present();
        };
        RefreshOnLanguageChange(nameof(FullScreenText), nameof(LyricsText), nameof(DownloadText));
    }

    public PlayerViewModel Player { get; }

    /// <summary>How strongly the background moves to the sound.</summary>
    public ImmersiveReaction Reaction => _settings.ImmersiveReaction;

    /// <summary>The lyrics panel of immersive mode, which scrolls on its own, apart from the side panel's.</summary>
    public LyricsViewModel Lyrics { get; }

    public SongDetailsViewModel Details { get; }

    public IVideoPlayer? Video => Player.Video;

    /// <summary>The song has a video, or one to download, so there is a choice between it and the cover.</summary>
    public bool HasVideo => !_videoFailed && (Video?.Video is not null || Video?.Downloadable == true);

    /// <summary>Video is the chosen half of the switch.</summary>
    public bool IsVideoChosen => HasVideo && _settings.ImmersiveVideo;

    /// <summary>The video is chosen and on this computer: it fills the view in place of the cover.</summary>
    public bool IsVideoShown => IsVideoChosen && Video?.Video is not null;

    /// <summary>What is said while the chosen video is on its way; null when none is.</summary>
    public string? DownloadText => IsVideoChosen && Video?.Downloading is { } done
        ? done > 0
            ? Loc.Get("Immersive_VideoDownloadingPercent", (int)Math.Round(done * 100))
            : Loc.Get("Immersive_VideoDownloading")
        : null;

    public bool IsDownloadShown => DownloadText is not null;

    /// <summary>Pictures are being drawn: not while immersive mode is closed.</summary>
    public bool IsVideoRunning => IsOpen && IsVideoShown;

    /// <summary>The moving background is only drawn where no video covers it.</summary>
    public bool IsBackdropShown => IsOpen && !IsVideoShown;

    /// <summary>What is drawn over the video while lyrics are chosen; null for none.</summary>
    public LyricCaption? Caption => IsVideoShown && IsLyricsChosen ? Lyrics.Caption : null;

    /// <summary>Nothing has been done for a while, so the controls are out of sight. The view says so.</summary>
    [ObservableProperty]
    public partial bool IsIdle { get; set; }

    /// <summary>The panel the person chose.</summary>
    public ImmersivePanel Panel
    {
        get => _settings.ImmersivePanel;
        private set => _settings.ImmersivePanel = value;
    }

    /// <summary>
    /// The panel that is shown: none in place of lyrics a song does not have, so that the cover is centred, and none for
    /// lyrics over a video, which shows them as a <see cref="Caption"/>.
    /// </summary>
    public ImmersivePanel EffectivePanel =>
        IsLyricsChosen && (Lyrics.IsMissing || IsVideoShown) ? ImmersivePanel.None : Panel;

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

    [RelayCommand]
    private void ShowSong() => _settings.ImmersiveVideo = false;

    [RelayCommand]
    private void ShowVideo() => _settings.ImmersiveVideo = true;

    // The folder only counts while it is the chosen source.
    private void SetVideoCodecs()
    {
        Video!.SystemCodecs = _settings.VideoCodecs == VideoCodecSource.System;
        Video.FFmpegFolder = _settings.VideoCodecs == VideoCodecSource.Custom ? _settings.FFmpegFolder : null;
    }

    private void SetVideoFailed(bool failed)
    {
        _videoFailed = failed;
        OnPanelChanged();
    }

    // What is shown: the panel, and whether a video stands where the cover does.
    private void OnPanelChanged()
    {
        ActivatePanels();
        foreach (var property in (string[])
                 [
                     nameof(Panel), nameof(EffectivePanel), nameof(HasPanel), nameof(IsLyricsShown),
                     nameof(IsQueueShown), nameof(IsDetailsShown),
                     nameof(IsLyricsChosen), nameof(IsLyricsMissing), nameof(LyricsText), nameof(HasVideo),
                     nameof(IsVideoShown), nameof(IsVideoRunning), nameof(IsBackdropShown), nameof(Caption),
                     nameof(IsVideoChosen), nameof(DownloadText), nameof(IsDownloadShown)
                 ])
            OnPropertyChanged(property);
    }

    partial void OnIsOpenChanged(bool value)
    {
        ActivatePanels();
        OnPropertyChanged(nameof(IsVideoRunning));
        OnPropertyChanged(nameof(IsBackdropShown));
    }

    // Only the panel that can be seen looks anything up.
    private void ActivatePanels()
    {
        Lyrics.IsActive = IsOpen && IsLyricsChosen;
        Details.IsActive = IsOpen && Panel == ImmersivePanel.Details;
        // Nothing is decoded unless it can be seen; a paused song only holds the few pictures already decoded.
        _ = Video?.SetActiveAsync(IsOpen && _settings.ImmersiveVideo);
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