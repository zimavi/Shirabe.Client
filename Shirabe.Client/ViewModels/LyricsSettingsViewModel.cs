using System.Globalization;

using Shirabe.Client.Localization;
using Shirabe.Client.Services;

namespace Shirabe.Client.ViewModels;

public sealed class LyricsSettingsViewModel : SettingsPageViewModel
{
    public LyricsSettingsViewModel(AppSettings settings) : base("Lyrics_Title", "Lyrics_Description",
        "Icon.Settings.Lyrics")
    {
        Settings = settings;
        // The labels next to the sliders follow them.
        settings.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(AppSettings.LyricsTextSize)) OnPropertyChanged(nameof(TextSizeText));
            if (e.PropertyName == nameof(AppSettings.DesktopLyricsTextSize))
                OnPropertyChanged(nameof(DesktopTextSizeText));
            else if (e.PropertyName == nameof(AppSettings.LyricsDelayMs)) OnPropertyChanged(nameof(DelayText));
            else if (e.PropertyName == nameof(AppSettings.LyricsLinePosition))
                OnPropertyChanged(nameof(LinePositionText));
            else if (e.PropertyName == nameof(AppSettings.LyricsBlur)) OnPropertyChanged(nameof(BlurText));
            else if (e.PropertyName == nameof(AppSettings.ImmersiveLyricsBlur))
                OnPropertyChanged(nameof(ImmersiveBlurText));
            else if (e.PropertyName == nameof(AppSettings.ImmersiveLyricsSize))
                OnPropertyChanged(nameof(ImmersiveSizeText));
        };
        RefreshOnLanguageChange(nameof(TextSizeText), nameof(DelayText), nameof(LinePositionText), nameof(BlurText),
            nameof(ImmersiveBlurText), nameof(ImmersiveSizeText));
    }

    public AppSettings Settings { get; }

    public string TextSizeText => Loc.Get("Lyrics_TextSizeValue",
        string.Create(CultureInfo.InvariantCulture, $"{Settings.LyricsTextSize:0}"));

    public string LinePositionText => Loc.Get("Lyrics_PositionValue",
        string.Create(CultureInfo.InvariantCulture, $"{Settings.LyricsLinePosition:0}"));

    public string BlurText => Strength(Settings.LyricsBlur);

    public string ImmersiveBlurText => Strength(Settings.ImmersiveLyricsBlur);

    public string ImmersiveSizeText => Percent(Settings.ImmersiveLyricsSize);

    private static string Strength(double percent) => percent == 0 ? Loc.Get("Lyrics_BlurOff") : Percent(percent);

    private static string Percent(double percent) =>
        Loc.Get("Lyrics_PercentValue", string.Create(CultureInfo.InvariantCulture, $"{percent:0}"));

    public string DelayText => Settings.LyricsDelayMs switch
    {
        0 => Loc.Get("Lyrics_NoDelay"),
        var ms => Loc.Get("Lyrics_DelayValue",
            string.Create(CultureInfo.InvariantCulture, $"{(ms > 0 ? "+" : "")}{ms:0}")),
    };

    public string DesktopTextSizeText =>
        string.Create(CultureInfo.InvariantCulture, $"{Settings.DesktopLyricsTextSize:0}");
}