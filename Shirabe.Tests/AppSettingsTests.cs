using Shirabe.Client.Christmas;
using Shirabe.Client.Services;
using Shirabe.Core.Playback;

using Xunit;

namespace Shirabe.Tests;

public sealed class AppSettingsTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "shirabe-settings-" + Guid.NewGuid());
    private string SettingsFile => Path.Combine(_folder, "settings.json");

    public void Dispose()
    {
        if (Directory.Exists(_folder)) Directory.Delete(_folder, recursive: true);
    }

    [Fact]
    public void Equalizer_bands_saved_before_slopes_and_switches_existed_load_as_before()
    {
        Directory.CreateDirectory(_folder);
        File.WriteAllText(SettingsFile,
            """{"ParametricBands":[{"Type":1,"Frequency":120,"Gain":3,"Q":0.7},{"Type":0,"Frequency":1000,"Gain":-2,"Q":1.4}]}""");

        var bands = AppSettings.Load(SettingsFile).ParametricBands;

        Assert.Equal(
            [new EqualizerBand(EqualizerFilter.LowShelf, 120, 3, 0.7), new EqualizerBand(EqualizerFilter.Peak, 1000, -2, 1.4)],
            bands);
        Assert.All(bands, band => Assert.Equal((12, true), (band.Slope, band.Enabled)));
    }

    [Fact]
    public void Without_a_file_the_defaults_apply_and_nothing_is_written()
    {
        var settings = AppSettings.Load(SettingsFile);

        Assert.True(settings.ResumeLastSession);
        Assert.True(settings.Gapless);
        Assert.Equal(0, settings.PitchSemitones);
        Assert.False(settings.ReduceMotion);
        Assert.Equal(!OperatingSystem.IsLinux(), settings.KeepRunningInTray); // no tray to rely on by default on Linux
        Assert.Equal(!OperatingSystem.IsWindows(), settings.WhiteTrayIcon);
        Assert.True(settings.DiscordPresenceEnabled);
        Assert.True(settings.CoverLookupEnabled);
        Assert.True(settings.DownloadArtworkEnabled);
        Assert.True(settings.DownloadVideosEnabled);
        Assert.Equal((17, true, true, 0),
            (settings.LyricsTextSize, settings.ShowBackgroundVocals, settings.ShowPauseMarkers,
                settings.LyricsDelayMs));
        Assert.True(settings.FollowCoverAccent);
        Assert.Equal("Dark", settings.ThemeName);
        Assert.Equal((ChristmasMode.Auto, true, true),
            (settings.Christmas, settings.ChristmasTheme, settings.ChristmasSnow));
        Assert.False(settings.ChristmasSounds);
        Assert.False(File.Exists(SettingsFile));
    }

    [Fact]
    public void A_change_is_saved_at_once_and_loaded_next_time()
    {
        var settings = AppSettings.Load(SettingsFile);

        settings.FollowCoverAccent = false;
        settings.ThemeName = "OLED";
        settings.Christmas = ChristmasMode.On;
        settings.ChristmasTheme = false;
        settings.ChristmasSnow = false;
        settings.ChristmasSounds = true;
        settings.Gapless = false;
        settings.PitchSemitones = -3;
        settings.KeepRunningInTray = !settings.KeepRunningInTray;

        var again = AppSettings.Load(SettingsFile);
        Assert.Equal(settings.KeepRunningInTray, again.KeepRunningInTray);
        Assert.False(again.FollowCoverAccent);
        Assert.Equal("OLED", again.ThemeName);
        Assert.Equal((ChristmasMode.On, false, false),
            (again.Christmas, again.ChristmasTheme, again.ChristmasSnow));
        Assert.True(again.ChristmasSounds);
        Assert.False(again.Gapless);
        Assert.Equal(-3, again.PitchSemitones);
        Assert.True(again.DiscordPresenceEnabled); // untouched
        Assert.False(File.Exists(SettingsFile + ".tmp"));
    }

    [Fact]
    public void A_setting_missing_from_the_file_keeps_its_default()
    {
        Directory.CreateDirectory(_folder);
        File.WriteAllText(SettingsFile, """{ "DiscordPresenceEnabled": false, "SomethingFromANewerVersion": 1 }""");

        var settings = AppSettings.Load(SettingsFile);

        Assert.False(settings.DiscordPresenceEnabled);
        Assert.True(settings.CoverLookupEnabled);
    }

    [Fact]
    public void A_damaged_file_gives_the_defaults_instead_of_failing()
    {
        Directory.CreateDirectory(_folder);
        File.WriteAllText(SettingsFile, "{ not json");

        var settings = AppSettings.Load(SettingsFile);

        Assert.True(settings.DiscordPresenceEnabled);
    }

    [Fact]
    public void Settings_that_were_not_loaded_from_a_file_do_not_touch_the_disk()
    {
        var settings = new AppSettings();

        settings.ThemeName = "OLED";

        Assert.False(Directory.Exists(_folder));
    }
}