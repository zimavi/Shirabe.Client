using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.Json.Serialization;

using CommunityToolkit.Mvvm.ComponentModel;

using Shirabe.Client.Christmas;
using Shirabe.Client.Immersive;
using Shirabe.Core.Playback;
using Shirabe.Rooms;

namespace Shirabe.Client.Services;

/// <summary>
/// The user's app settings. Every change is saved to the file it was loaded from, at once. A value missing from
/// the file keeps its default here, so adding a setting later needs no migration.
/// </summary>
public partial class AppSettings : ObservableObject
{
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    private string? _path;

    /// <summary>Bring back the last song, volume, shuffle and repeat at startup (see <see cref="SessionStore"/>).</summary>
    [ObservableProperty]
    public partial bool ResumeLastSession { get; set; } = true;

    /// <summary>
    /// Closing the window hides it and the music plays on from the tray; off, closing the window quits. Off by default on
    /// Linux, where many desktops (GNOME, some tiling setups) have no working tray to bring a hidden window back from.
    /// </summary>
    [ObservableProperty]
    public partial bool KeepRunningInTray { get; set; } = !OperatingSystem.IsLinux();

    /// <summary>Minimizing the main window opens the compact player.</summary>
    [ObservableProperty]
    public partial bool MiniPlayerOnMinimize { get; set; }

    /// <summary>The compact player stays above other windows.</summary>
    [ObservableProperty]
    public partial bool MiniPlayerPinned { get; set; }

    /// <summary>Where the compact player was last closed, in screen pixels (x, y); null before that.</summary>
    [ObservableProperty]
    public partial int[]? MiniPlayerPosition { get; set; }

    /// <summary>Size of the current line in the desktop lyrics window, in points.</summary>
    [ObservableProperty]
    public partial double DesktopLyricsTextSize { get; set; } = 22;

    /// <summary>Where the desktop lyrics were last closed: x and y in screen pixels, then the width; null before that.</summary>
    [ObservableProperty]
    public partial double[]? DesktopLyricsPlace { get; set; }

    /// <summary>The white tray icon instead of the coloured one.</summary>
    [ObservableProperty]
    public partial bool WhiteTrayIcon { get; set; } = !OperatingSystem.IsWindows();

    /// <summary>Keep the screen from dimming or sleeping while immersive mode is open and a song plays.</summary>
    [ObservableProperty]
    public partial bool KeepScreenAwake { get; set; } = true;

    /// <summary>What friends in a room see as this user's name; empty until they choose one.</summary>
    public string RoomNickname
    {
        get;
        set => SetProperty(ref field, value ?? "");
    } = "";

    /// <summary>The UDP port a room is hosted on; 0 picks a free one each time.</summary>
    public int RoomPort
    {
        get;
        set => SetProperty(ref field, Math.Clamp(value, 0, ushort.MaxValue));
    }

    /// <summary>How many may be in a room this user hosts, themselves counted.</summary>
    public int RoomSize
    {
        get;
        set => SetProperty(ref field, Math.Clamp(value, 2, RoomLimits.MaxMembers));
    } = RoomLimits.DefaultMembers;

    /// <summary>
    /// Rooms may ask outside services how to be reached: they learn this computer's address.
    /// </summary>
    [ObservableProperty]
    public partial bool RoomUseInternet { get; set; } = true;

    /// <summary>Send members of this user's rooms the songs they lack.</summary>
    [ObservableProperty]
    public partial bool RoomStreaming { get; set; }

    /// <summary>In someone's room, whether songs come and go as files or as smaller copies.</summary>
    [ObservableProperty]
    public partial RoomQuality RoomQuality { get; set; }

    /// <summary>While hosting, offer the room on the Discord card.</summary>
    [ObservableProperty]
    public partial bool RoomDiscordInvite { get; set; } = true;

    /// <summary>While hosting, ask the home router to forward the room's port (UPnP).</summary>
    [ObservableProperty]
    public partial bool RoomOpenPort { get; set; }

    /// <summary>STUN servers to use instead of the built-in ones, as <c>name:port</c>; empty for the built-in.</summary>
    public string RoomStunServers
    {
        get;
        set => SetProperty(ref field, value ?? "");
    } = "";

    /// <summary>DHT nodes to start from instead of the built-in ones; empty for the built-in.</summary>
    public string RoomDhtNodes
    {
        get;
        set => SetProperty(ref field, value ?? "");
    } = "";

    /// <summary>What members of this user's rooms may do, unless set apart.</summary>
    [ObservableProperty]
    public partial RoomPermission RoomPermission { get; set; } = RoomPermission.Listen;

    /// <summary>Show the song that is playing on the user's Discord profile.</summary>
    [ObservableProperty]
    public partial bool DiscordPresenceEnabled { get; set; } = true;

    /// <summary>Ask the iTunes Search API for a cover to show on the Discord card (sends artist and album text).</summary>
    [ObservableProperty]
    public partial bool CoverLookupEnabled { get; set; } = true;

    /// <summary>Send what plays to the connected Last.fm account (see <see cref="Scrobbler"/>).</summary>
    [ObservableProperty]
    public partial bool ScrobblingEnabled { get; set; } = true;

    /// <summary>Keep a history of what was listened to, on this computer only (see <see cref="PlayRecorder"/>).</summary>
    [ObservableProperty]
    public partial bool KeepPlayHistory { get; set; } = true;

    /// <summary>
    /// Download the covers that a song's metadata or an imported playlist file links to (the host of the link sees the
    /// user's address).
    /// </summary>
    [ObservableProperty]
    public partial bool DownloadArtworkEnabled { get; set; } = true;

    /// <summary>Download the video that a song's metadata links to, when Video is chosen for it (the host sees the user's address).</summary>
    [ObservableProperty]
    public partial bool DownloadVideosEnabled { get; set; } = true;

    /// <summary>Ask GitHub, once at startup, whether a newer version has been released (see <see cref="UpdateNotifier"/>).</summary>
    [ObservableProperty]
    public partial bool CheckForUpdatesEnabled { get; set; } = true;

    /// <summary>Which releases the update check offers.</summary>
    [ObservableProperty]
    [JsonConverter(typeof(JsonStringEnumConverter<UpdateChannel>))]
    public partial UpdateChannel UpdateChannel { get; set; }

    /// <summary>Show what changed on the first start after an update (see <see cref="Changelog"/>).</summary>
    [ObservableProperty]
    public partial bool ShowChangelogAfterUpdate { get; set; } = true;

    /// <summary>The version that ran last; null before this was remembered.</summary>
    [ObservableProperty]
    public partial string? LastRunVersion { get; set; }

    /// <summary>The order of the Albums page.</summary>
    [ObservableProperty]
    [JsonConverter(typeof(JsonStringEnumConverter<AlbumSort>))]
    public partial AlbumSort AlbumSort { get; set; }

    /// <summary>The order of the Songs page.</summary>
    [ObservableProperty]
    [JsonConverter(typeof(JsonStringEnumConverter<SongSort>))]
    public partial SongSort SongSort { get; set; }

    [ObservableProperty] public partial bool SongSortDescending { get; set; }

    /// <summary>The shares of the Songs page's title, artist, album and date columns as last dragged; null: as designed.</summary>
    [ObservableProperty]
    public partial double[]? SongColumnWidths { get; set; }

    /// <summary>The panel immersive mode was last left with.</summary>
    [ObservableProperty]
    [JsonConverter(typeof(JsonStringEnumConverter<ImmersivePanel>))]
    public partial ImmersivePanel ImmersivePanel { get; set; } = ImmersivePanel.Lyrics;

    /// <summary>How strongly the background of immersive mode moves to the sound.</summary>
    [ObservableProperty]
    [JsonConverter(typeof(JsonStringEnumConverter<ImmersiveReaction>))]
    public partial ImmersiveReaction ImmersiveReaction { get; set; } = ImmersiveReaction.Subtle;

    /// <summary>Immersive mode shows the video of a song that has one, in place of its cover.</summary>
    [ObservableProperty]
    public partial bool ImmersiveVideo { get; set; }

    /// <summary>Decode video on the graphics hardware where that can be had.</summary>
    [ObservableProperty]
    public partial bool VideoHardwareDecoding { get; set; } = true;

    [ObservableProperty]
    [JsonConverter(typeof(JsonStringEnumConverter<VideoCodecSource>))]
    public partial VideoCodecSource VideoCodecs { get; set; } = VideoCodecSource.System;

    /// <summary>
    /// The folder of FFmpeg's libraries that <see cref="VideoCodecSource.Custom"/> uses; a full path. Only the settings page
    /// sets it: loading a folder's libraries runs their code.
    /// </summary>
    [ObservableProperty]
    public partial string? FFmpegFolder { get; set; }

    /// <summary>Size of the lyrics text in points; the lyrics panel keeps it between 12 and 32.</summary>
    [ObservableProperty]
    public partial double LyricsTextSize { get; set; } = 17;

    /// <summary>Show the background vocals of lyrics that have them.</summary>
    [ObservableProperty]
    public partial bool ShowBackgroundVocals { get; set; } = true;

    /// <summary>Show the dots that mark an instrumental break in timed lyrics.</summary>
    [ObservableProperty]
    public partial bool ShowPauseMarkers { get; set; } = true;

    /// <summary>
    /// How strongly the lyrics panel blurs the lines of timed lyrics that the song has passed, in percent; 0 is not at all.
    /// </summary>
    public double LyricsBlur
    {
        get;
        set => SetProperty(ref field, Percent(value, 0, 100));
    } = 30;

    /// <summary><see cref="LyricsBlur"/> for immersive mode.</summary>
    public double ImmersiveLyricsBlur
    {
        get;
        set => SetProperty(ref field, Percent(value, 0, 100));
    } = 30;

    /// <summary>The size of the lyrics in immersive mode, in percent of the size that fits its window; 50 to 200.</summary>
    public double ImmersiveLyricsSize
    {
        get;
        set => SetProperty(ref field, Percent(value, 50, 200));
    } = 100;

    private static double Percent(double value, double min, double max) => Math.Clamp(Math.Round(value), min, max);

    /// <summary>The on/off switch that came before the strengths: read from an older file, never written.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? BlurPassedLyrics
    {
        get => null;
        set
        {
            if (value == false) LyricsBlur = ImmersiveLyricsBlur = 0;
        }
    }

    /// <summary>Show the line of timed lyrics being sung a little larger.</summary>
    [ObservableProperty]
    public partial bool EnlargeCurrentLyric { get; set; } = true;

    /// <summary>
    /// How far down the lyrics panel the current line is kept, in percent. The panel keeps it between 20 and 60.
    /// </summary>
    [ObservableProperty]
    public partial double LyricsLinePosition { get; set; } = 35;

    /// <summary>Show the translation under each line of lyrics that have one.</summary>
    [ObservableProperty]
    public partial bool ShowLyricsTranslation { get; set; } = true;

    /// <summary>Show the romanization under each line of lyrics that have one.</summary>
    [ObservableProperty]
    public partial bool ShowLyricsRomanization { get; set; } = true;

    /// <summary>
    /// How much later than the player's clock the lyrics move, in milliseconds (the sound leaves the device a little after
    /// the position it reports). Negative moves them earlier. The lyrics panel keeps it between -1000 and 1000.
    /// </summary>
    [ObservableProperty]
    public partial double LyricsDelayMs { get; set; }

    /// <summary>Take the accent colour from the cover of the song that is playing.</summary>
    [ObservableProperty]
    public partial bool FollowCoverAccent { get; set; } = true;

    /// <summary>Turns off the fade and slide animations (see the <c>.motion</c> class in Styles/Controls.axaml).</summary>
    [ObservableProperty]
    public partial bool ReduceMotion { get; set; }

    /// <summary>Language tag such as "uk" or "pt-BR"; empty follows the system's language.</summary>
    [ObservableProperty]
    public partial string Language { get; set; } = "";

    /// <summary>Id of the audio output device (see <see cref="IAudioOutput"/>); "" is the system's default.</summary>
    [AllowNull] // a hand-edited file
    public string OutputDevice
    {
        get;
        set => SetProperty(ref field, value ?? "");
    } = "";

    /// <summary>Show the playback speed button in the player bar. Off, songs play at normal speed.</summary>
    [ObservableProperty]
    public partial bool PlaybackSpeedControl { get; set; }

    /// <summary>How fast songs play while <see cref="PlaybackSpeedControl"/> is on, 0.5 to 2.</summary>
    public double PlaybackSpeed
    {
        get;
        set => SetProperty(ref field, Math.Round(Math.Clamp(value, 0.5, 2), 2));
    } = 1;

    /// <summary>Changing the speed leaves the pitch alone.</summary>
    [ObservableProperty]
    public partial bool KeepPitch { get; set; }

    /// <summary>How far the pitch is moved, in semitones from -12 to 12, while <see cref="PlaybackSpeedControl"/> is on.</summary>
    public int PitchSemitones
    {
        get;
        set => SetProperty(ref field, Math.Clamp(value, -12, 12));
    }

    /// <summary>Add a room reverb to whatever is playing.</summary>
    [ObservableProperty]
    public partial bool Reverb { get; set; }

    /// <summary>Start the next song the moment the current one ends, with no pause. Crossfade does so as well.</summary>
    [ObservableProperty]
    public partial bool Gapless { get; set; } = true;

    /// <summary>How long a song fades into the next one, in seconds; 0 is off.</summary>
    public int CrossfadeSeconds
    {
        get;
        set => SetProperty(ref field, Math.Clamp(value, 0, 12));
    }

    [ObservableProperty] public partial bool EqualizerEnabled { get; set; }

    /// <summary>The bands of the parametric equalizer. Not saved yet: those of the sliders there used to be.</summary>
    [AllowNull] // a hand-edited file
    public EqualizerBand[] ParametricBands
    {
        get => field ??= ParametricEq.Fit(ParametricEq.FromGains(EqualizerGains ?? []));
        set => SetProperty(ref field, value is null ? null : ParametricEq.Fit(value));
    }

    /// <summary>Level of the equalized sound in dB.</summary>
    public double EqualizerPreamp
    {
        get;
        set => SetProperty(ref field,
            Math.Round(Math.Clamp(value, -ParametricEq.MaxPreamp, ParametricEq.MaxPreamp), 1));
    }

    /// <summary>The ten sliders of earlier versions. Read once, and kept in the file for those versions.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double[]? EqualizerGains { get; set; }

    /// <summary>Even out loudness with the ReplayGain tags of the files.</summary>
    [ObservableProperty]
    [JsonConverter(typeof(JsonStringEnumConverter<NormalizationMode>))]
    public partial NormalizationMode Normalization { get; set; }

    /// <summary>The volume slider follows a curve, with finer steps among the quiet levels.</summary>
    [ObservableProperty]
    public partial bool ExponentialVolume { get; set; }

    /// <summary>Percent the volume changes per notch of the mouse wheel.</summary>
    public int VolumeScrollStep
    {
        get;
        set => SetProperty(ref field, Math.Clamp(value, 1, 25));
    } = 1;

    /// <summary>The keys the user changed, by action name; read and write them through <see cref="Services.Shortcuts"/>.</summary>
    [AllowNull] // a hand-edited file can hold "Shortcuts": null
    public Dictionary<string, string> Shortcuts
    {
        get;
        set => SetProperty(ref field, value ?? []);
    } = [];

    /// <summary>Name of the chosen <see cref="Theme"/>.</summary>
    [ObservableProperty]
    public partial string ThemeName { get; set; } = Theme.Dark.Name;

    /// <summary>When the seasonal look applies (see <see cref="ChristmasState"/>).</summary>
    [ObservableProperty]
    [JsonConverter(typeof(JsonStringEnumConverter<ChristmasMode>))]
    public partial ChristmasMode Christmas { get; set; }

    /// <summary>Show seasonal colours in place of the chosen theme while Christmas mode is on.</summary>
    [ObservableProperty]
    public partial bool ChristmasTheme { get; set; } = true;

    /// <summary>Let snow fall over the window while Christmas mode is on.</summary>
    [ObservableProperty]
    public partial bool ChristmasSnow { get; set; } = true;

    /// <summary>Quiet interface sounds in Christmas mode; off until asked for, in an app that is about listening.</summary>
    [ObservableProperty]
    public partial bool ChristmasSounds { get; set; }

    /// <summary>Loads <paramref name="path"/>, or the defaults when there is no usable file there.</summary>
    public static AppSettings Load(string path)
    {
        AppSettings settings;
        try
        {
            settings = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path)) ?? new AppSettings();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            // shortcut: an unreadable file is replaced by the defaults on the next change, keep a .bad copy if this ever holds more than toggles
            settings = new AppSettings();
        }

        settings._path = path; // after loading, so reading the file does not write it back
        return settings;
    }

    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        Save();
    }

    private void Save()
    {
        if (_path is null) return;

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            var temp = _path + ".tmp"; // write beside, then swap, so a crash cannot leave half a file
            File.WriteAllText(temp, JsonSerializer.Serialize(this, Options));
            File.Move(temp, _path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The setting still applies for this session.
        }
    }
}