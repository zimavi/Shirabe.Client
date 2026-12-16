using Shirabe.Client.Christmas;
using Shirabe.Client.Immersive;
using Shirabe.Client.Localization;
using Shirabe.Client.Services;

namespace Shirabe.Client.ViewModels;

public sealed class AppearanceSettingsViewModel : SettingsPageViewModel
{
    private readonly string? _themesFolder;

    public AppearanceSettingsViewModel(AppSettings settings, ThemeCatalog themes, ChristmasState? christmas = null)
        : base("Appearance_Title", "Appearance_Description", "Icon.Settings.Appearance")
    {
        Settings = settings;
        Christmas = christmas ?? ChristmasState.OutOfSeason(settings);
        _themesFolder = themes.Folder;
        ThemeNames = [.. themes.Themes.Select(theme => theme.Name)];
        ThemeProblems = string.Join('\n', themes.Problems);
        RefreshOnLanguageChange(nameof(CustomThemesHint));
    }

    public AppSettings Settings { get; }

    public ChristmasState Christmas { get; }

    /// <summary><see cref="AppSettings.Christmas"/> as the index of the drop-down list.</summary>
    public int ChristmasModeIndex
    {
        get => (int)Settings.Christmas;
        set
        {
            if (value >= 0) Settings.Christmas = (ChristmasMode)value; // -1: the list has no selection for a moment
        }
    }

    /// <summary>The video decoder has no hardware path on Linux, so there is nothing to switch there.</summary>
    public bool CanDecodeInHardware => !OperatingSystem.IsLinux();

    /// <summary><see cref="AppSettings.ImmersiveReaction"/> as the index of the drop-down list.</summary>
    public int ImmersiveReactionIndex
    {
        get => (int)Settings.ImmersiveReaction;
        set
        {
            if (value >= 0) Settings.ImmersiveReaction = (ImmersiveReaction)value;
        }
    }

    public IReadOnlyList<string> ThemeNames { get; }

    public string CustomThemesHint =>
        Loc.Get("Appearance_CustomThemesHint", _themesFolder ?? Loc.Get("Appearance_ThemesFolder"));

    /// <summary>Theme files that could not be used and why, one per line.</summary>
    public string ThemeProblems { get; }

    public bool HasThemeProblems => ThemeProblems.Length > 0;
}