using Shirabe.Client.Immersive;
using Shirabe.Client.Localization;
using Shirabe.Client.Services;
using Shirabe.Core.Playback;

namespace Shirabe.Client.ViewModels;

/// <summary>One codec in the lists of the Codecs page.</summary>
/// <param name="Status">Where its decoder comes from, or that there is none.</param>
/// <param name="Hint">How to get a missing one; null when there is nothing to say.</param>
public sealed record CodecRow(string Name, string Status, string? Hint = null);

/// <summary>How video is decoded, and which codecs can be played.</summary>
public sealed class CodecsSettingsViewModel : SettingsPageViewModel
{
    // Codecs go by their own names in every language; beside each, FFmpeg's name for it.
    private static readonly (string Name, string Codec)[] VideoNames =
    [
        ("H.264 (AVC)", "h264"), ("H.265 (HEVC)", "hevc"), ("AV1", "av1"), ("VP9", "vp9"), ("VP8", "vp8"),
        ("Theora", "theora"),
    ];

    private static readonly (string Name, string Codec)[] AudioNames =
    [
        ("AAC", "aac"), ("ALAC", "alac"), ("FLAC", "flac"), ("MP3", "mp3"), ("Opus", "opus"), ("Vorbis", "vorbis"),
        ("WMA", "wmav2"), ("Monkey's Audio (APE)", "ape"), ("Musepack", "musepack8"), ("TTA", "tta"),
        ("WavPack", "wavpack"), ("DSD", "dsd_lsbf"), ("PCM (WAV, AIFF)", "pcm_s16le"), ("AC-3", "ac3"),
        ("E-AC-3", "eac3"), ("DTS", "dts"), ("Dolby TrueHD", "truehd"),
    ];

    private readonly ICodecSupport? _video;
    private readonly ICodecSupport? _audio;

    /// <param name="video">What can decode pictures; null leaves their list out.</param>
    /// <param name="audio">What can decode sound; null leaves its list out.</param>
    public CodecsSettingsViewModel(AppSettings settings, ICodecSupport? video = null, ICodecSupport? audio = null)
        : base("Codecs_Title", "Codecs_Description", "Icon.Settings.Codecs")
    {
        Settings = settings;
        _video = video;
        _audio = audio;
        settings.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(AppSettings.VideoCodecs)) OnPropertyChanged(nameof(Video));
        };
        RefreshOnLanguageChange(nameof(Video), nameof(Audio));
    }

    public AppSettings Settings { get; }

    /// <summary>On Linux there are neither system codecs nor decoding on the graphics card to choose.</summary>
    public bool CanChooseDecoders => !OperatingSystem.IsLinux();

    /// <summary><see cref="AppSettings.VideoCodecs"/> as the index of the drop-down list.</summary>
    public int VideoCodecsIndex
    {
        get => (int)Settings.VideoCodecs;
        set
        {
            if (value >= 0) Settings.VideoCodecs = (VideoCodecSource)value; // -1: no selection for a moment
        }
    }

    public bool HasVideo => _video is not null;

    public bool HasAudio => _audio is not null;

    // Asked anew each time: a codec can be installed while the program runs.
    public IReadOnlyList<CodecRow> Video => Rows(_video, VideoNames);

    public IReadOnlyList<CodecRow> Audio => Rows(_audio, AudioNames);

    private IReadOnlyList<CodecRow> Rows(ICodecSupport? support, (string Name, string Codec)[] codecs) =>
        support is null ? [] : [.. codecs.Select(c => Row(c.Name, c.Codec, support.Supports(c.Codec)))];

    private CodecRow Row(string name, string codec, CodecSupport support) => support switch
    {
        CodecSupport.Bundled => new(name, Loc.Get("Codecs_Included")),
        CodecSupport.System => new(name, Loc.Get(
            Settings.VideoCodecs == VideoCodecSource.System ? "Codecs_FromSystem" : "Codecs_TurnedOff")),
        _ => new(name, Loc.Get("Codecs_Missing"), Hint(codec)),
    };

    private static string? Hint(string codec) => codec switch
    {
        "h264" or "hevc" when OperatingSystem.IsLinux() => Loc.Get("Codecs_HintLinux"),
        "h264" when OperatingSystem.IsWindows() => Loc.Get("Codecs_HintWindowsH264"),
        "hevc" when OperatingSystem.IsWindows() => Loc.Get("Codecs_HintWindowsHevc"),
        _ => null,
    };
}