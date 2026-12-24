using CommunityToolkit.Mvvm.Input;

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
public sealed partial class CodecsSettingsViewModel : SettingsPageViewModel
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
    private readonly IFolderPicker? _folders;
    private readonly IFFmpegCheck? _ffmpeg;
    private FFmpegCheck? _check; // of the picked folder, while it is the chosen source

    /// <param name="video">What can decode pictures; null leaves their list out.</param>
    /// <param name="audio">What can decode sound; null leaves its list out.</param>
    /// <param name="folders">Lets the user pick FFmpeg's folder; null leaves that out.</param>
    /// <param name="ffmpeg">Tries a picked folder; null cannot say how it went.</param>
    public CodecsSettingsViewModel(AppSettings settings, ICodecSupport? video = null, ICodecSupport? audio = null,
        IFolderPicker? folders = null, IFFmpegCheck? ffmpeg = null)
        : base("Codecs_Title", "Codecs_Description", "Icon.Settings.Codecs")
    {
        Settings = settings;
        _video = video;
        _audio = audio;
        _folders = folders;
        _ffmpeg = ffmpeg;
        Check();
        settings.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is not (nameof(AppSettings.VideoCodecs) or nameof(AppSettings.FFmpegFolder))) return;

            Check();
            OnPropertyChanged(nameof(Video));
            OnPropertyChanged(nameof(IsCustom));
            OnPropertyChanged(nameof(FFmpegStatus));
            // The player learns of the change in a handler of its own, which may come after this one.
            OnUiThread(() => OnPropertyChanged(nameof(Video)));
        };
        RefreshOnLanguageChange(nameof(Video), nameof(Audio), nameof(FFmpegStatus));
    }

    public AppSettings Settings { get; }

    /// <summary>The note is about the system decoders of Windows and macOS; Linux plays through an FFmpeg.</summary>
    public bool ShowVideoNote => !OperatingSystem.IsLinux();

    /// <summary>A user's FFmpeg has wrappers for Linux and Windows; macOS has its own decoders.</summary>
    public bool CanUseFolder => OperatingSystem.IsLinux() || OperatingSystem.IsWindows();

    public bool IsCustom => Settings.VideoCodecs == VideoCodecSource.Custom;

    /// <summary>How the picked FFmpeg is doing, or what to do first; null when it is not the chosen source.</summary>
    public string? FFmpegStatus => !IsCustom ? null : Settings.FFmpegFolder is null ? Loc.Get("Codecs_FolderNone")
        : _check is null ? null : _check.State switch
        {
            FFmpegState.Loaded => Loc.Get("Codecs_FolderLoaded", _check.Version ?? ""),
            FFmpegState.NotFound => Loc.Get("Codecs_FolderNotFound"),
            FFmpegState.UnsupportedVersion => Loc.Get("Codecs_FolderTooOld"),
            FFmpegState.NoDecoder => Loc.Get("Codecs_FolderNoDecoder"),
            FFmpegState.RestartNeeded => Loc.Get("Codecs_FolderRestart"),
            _ => Loc.Get("Codecs_FolderLoadFailed"),
        };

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

    [RelayCommand]
    private async Task ChooseFolderAsync()
    {
        if (_folders is null) return;

        var folder = await _folders.PickFolderAsync();
        if (folder is not null) Settings.FFmpegFolder = folder;
    }

    // Loading runs the folder's libraries: only when the user has picked it and chosen it.
    private void Check() =>
        _check = IsCustom && Settings.FFmpegFolder is { } folder ? _ffmpeg?.Check(folder) : null;

    private IReadOnlyList<CodecRow> Rows(ICodecSupport? support, (string Name, string Codec)[] codecs) =>
        support is null ? [] : [.. codecs.Select(c => Row(c.Name, c.Codec, support.Supports(c.Codec)))];

    private CodecRow Row(string name, string codec, CodecSupport support) => support switch
    {
        CodecSupport.Bundled => new(name, Loc.Get("Codecs_Included")),
        CodecSupport.System => new(name, Loc.Get(
            Settings.VideoCodecs == VideoCodecSource.System ? "Codecs_FromSystem" : "Codecs_TurnedOff")),
        CodecSupport.Custom => new(name, Loc.Get("Codecs_FromFolder")),
        _ => new(name, Loc.Get("Codecs_Missing"), Hint(codec)),
    };

    private string? Hint(string codec) => codec switch
    {
        "h264" or "hevc" when OperatingSystem.IsLinux() && Settings.VideoCodecs == VideoCodecSource.System =>
            Loc.Get("Codecs_HintLinux"),
        "h264" when OperatingSystem.IsWindows() => Loc.Get("Codecs_HintWindowsH264"),
        "hevc" when OperatingSystem.IsWindows() => Loc.Get("Codecs_HintWindowsHevc"),
        _ => null,
    };
}