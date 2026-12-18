using CommunityToolkit.Mvvm.ComponentModel;

using Shirabe.Client.Christmas;
using Shirabe.Client.Services;
using Shirabe.Core.Playback;

namespace Shirabe.Client.ViewModels;

/// <summary>The settings page: a list of <see cref="SettingsPageViewModel"/> and the one that is open.</summary>
public partial class SettingsViewModel : ViewModelBase
{
    /// <param name="output">Where the sound goes, for the Audio page; null when there is no player that can tell.</param>
    /// <param name="christmas">The seasonal mode; null counts as outside the season.</param>
    /// <param name="videoCodecs">What the Codecs page asks about pictures; null when nothing shows them.</param>
    /// <param name="audioCodecs">The same about sound.</param>
    /// <param name="folders">Lets the Codecs page pick a folder of FFmpeg.</param>
    /// <param name="ffmpeg">Tries that folder.</param>
    public SettingsViewModel(AppSettings settings, ThemeCatalog themes, IAudioOutput? output = null,
        PlayerViewModel? player = null, LastFmViewModel? lastFm = null, ChristmasState? christmas = null,
        PluginsSettingsViewModel? plugins = null, IFilePicker? files = null, EqualizerPresetStore? presets = null,
        ICodecSupport? videoCodecs = null, ICodecSupport? audioCodecs = null, IFolderPicker? folders = null,
        IFFmpegCheck? ffmpeg = null)
    {
        Settings = settings;
        Christmas = christmas ?? ChristmasState.OutOfSeason(settings);
        General = new GeneralSettingsViewModel(settings);
        // To add a settings page: write its view model and view, then list it here.
        Pages =
        [
            General,
            new AudioSettingsViewModel(settings, output, player, files, presets),
            new CodecsSettingsViewModel(settings, videoCodecs, audioCodecs, folders, ffmpeg),
            new AppearanceSettingsViewModel(settings, themes, Christmas),
            new LyricsSettingsViewModel(settings),
            new ShortcutsSettingsViewModel(settings),
            new ConnectionsSettingsViewModel(settings, lastFm ?? new LastFmViewModel()),
            plugins ?? new PluginsSettingsViewModel(),
            new AboutViewModel(),
        ];
        SelectedPage = Pages[0];
    }

    /// <summary>The settings the pages edit; other parts of the app read them too.</summary>
    public AppSettings Settings { get; }

    /// <summary>The seasonal mode; the window reads it too.</summary>
    public ChristmasState Christmas { get; }

    public IReadOnlyList<SettingsPageViewModel> Pages { get; }

    /// <summary>The first page, which is given the listening history once the library is open.</summary>
    public GeneralSettingsViewModel General { get; }

    [ObservableProperty] public partial SettingsPageViewModel SelectedPage { get; set; }
}