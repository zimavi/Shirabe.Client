using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;

using Shirabe.Client.Christmas;
using Shirabe.Client.ViewModels;

namespace Shirabe.Client.Services;

/// <summary>
/// Puts the chosen theme and accent on the running app by replacing the colour tokens of Styles/Theme.axaml
/// (views use DynamicResource, so they follow at once). The accent is the cover's colour while that is switched on
/// and the song has a colourful cover; otherwise the theme's own. Christmas colours stand in for the chosen
/// theme while <see cref="ChristmasState.IsThemed"/>.
/// </summary>
public sealed class Appearance
{
    private readonly Application _app;
    private readonly AppSettings _settings;
    private readonly ThemeCatalog _themes;
    private readonly ChristmasState _christmas;
    private readonly ColorPaletteResources _palette; // Fluent's own controls (selection, focus, popups)
    private readonly SolidColorBrush _accentBrush = new(Theme.Dark.Accent); // one brush, so its colour can fade
    private readonly SolidColorBrush _accentSoftBrush = new(Theme.Dark.Accent);
    private const byte PanelAlpha = 0xB8; // 72%
    private const byte AccentSoftAlpha = 0x47; // 28%
    private Color? _coverAccent;

    public Appearance(Application app, AppSettings settings, ThemeCatalog themes, ChristmasState christmas,
        PlayerViewModel? player)
    {
        _app = app;
        _settings = settings;
        _themes = themes;
        _christmas = christmas;
        _palette = app.Styles.OfType<FluentTheme>().First().Palettes[ThemeVariant.Dark]!;

        app.Resources["AccentBrush"] = _accentBrush;
        app.Resources["AccentSoftBrush"] = _accentSoftBrush;
        // The chosen entry of a drop-down list, under Fluent's own names.
        app.Resources["ComboBoxItemBackgroundSelected"] = _accentSoftBrush;
        app.Resources["ComboBoxItemBackgroundSelectedPointerOver"] = _accentSoftBrush;
        app.Resources["ComboBoxItemBackgroundSelectedPressed"] = _accentSoftBrush;

        settings.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(AppSettings.ThemeName) or nameof(AppSettings.FollowCoverAccent)) Apply();
            if (e.PropertyName == nameof(AppSettings.ReduceMotion)) UpdateMotion();
        };

        christmas.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ChristmasState.IsThemed)) Apply();
        };

        if (player is not null)
        {
            player.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName != nameof(PlayerViewModel.ArtworkPath)) return;

                var cover = ArtworkBitmaps.Load(player.ArtworkPath, 48);
                _coverAccent = cover is null ? null : CoverAccent.FromBitmap(cover);
                Apply();
            };
        }

        Apply(); // before the fade is switched on, so the first colour is not faded to from the default
        UpdateMotion();
    }

    // The accent fades to its new colour, unless "Reduce motion" is on.
    private void UpdateMotion()
    {
        foreach (var brush in new[] { _accentBrush, _accentSoftBrush })
        {
            brush.Transitions = _settings.ReduceMotion
                ? null
                :
                [
                    new ColorTransition
                    {
                        Property = SolidColorBrush.ColorProperty,
                        Duration = TimeSpan.FromMilliseconds(350),
                        Easing = new CubicEaseOut()
                    }
                ];
        }
    }

    private void Apply()
    {
        var theme = _christmas.IsThemed ? Theme.Christmas : _themes.Find(_settings.ThemeName);
        Set("AppBackgroundBrush", theme.Background);
        Set("SidebarBrush", theme.Sidebar);
        Set("PanelBrush", Color.FromArgb(PanelAlpha, theme.Sidebar.R, theme.Sidebar.G, theme.Sidebar.B));
        Set("SurfaceBrush", theme.Surface);
        Set("SurfaceHoverBrush", theme.SurfaceHover);
        Set("DividerBrush", theme.Divider);
        Set("TextPrimaryBrush", theme.TextPrimary);
        Set("TextSecondaryBrush", theme.TextSecondary);
        Set("TrackBrush", theme.Track);
        Set("ThemeAccentBrush", theme.Accent);
        // Fluent draws menus, submenus and drop-downs from these names; styles cannot reach all their parts.
        Set("MenuFlyoutPresenterBackground", theme.Sidebar);
        Set("MenuFlyoutPresenterBorderBrush", theme.Divider);
        Set("MenuFlyoutItemBackgroundPointerOver", theme.SurfaceHover);
        Set("MenuFlyoutItemBackgroundPressed", theme.SurfaceHover);
        Set("ComboBoxDropDownBackground", theme.Sidebar);
        Set("ComboBoxDropDownBorderBrush", theme.Divider);
        Set("ComboBoxItemBackgroundPointerOver", theme.SurfaceHover);
        Set("ComboBoxItemBackgroundPressed", theme.SurfaceHover);
        Set("ComboBoxBackground", theme.Surface);
        Set("ComboBoxBackgroundPointerOver", theme.SurfaceHover);
        Set("ComboBoxBackgroundPressed", theme.SurfaceHover);
        Set("ComboBoxBorderBrush", theme.Divider);
        Set("ComboBoxBorderBrushPointerOver", theme.Divider);
        Set("ComboBoxBorderBrushPressed", theme.Divider);
        // Plain buttons mostly sit on Surface cards (SettingRow), so they rest one step lighter than those.
        Set("ButtonBackground", theme.SurfaceHover);
        Set("ButtonBackgroundPointerOver", theme.Track);
        Set("ButtonBackgroundPressed", theme.SurfaceHover);
        // Text boxes match the drop-downs beside them; the accent border of a focused box is Fluent's own.
        Set("TextControlBackground", theme.Surface);
        Set("TextControlBackgroundPointerOver", theme.SurfaceHover);
        Set("TextControlBackgroundFocused", theme.Surface);
        Set("TextControlBorderBrush", theme.Divider);
        Set("TextControlBorderBrushPointerOver", theme.Divider);
        // Expanders also sit on Surface cards, so they take the darker sidebar colour to stand out there.
        Set("ExpanderHeaderBackground", theme.Sidebar);
        Set("ExpanderHeaderBackgroundPointerOver", theme.SurfaceHover);
        Set("ExpanderHeaderBackgroundPressed", theme.SurfaceHover);
        Set("ExpanderHeaderBorderBrush", theme.Divider);
        Set("ExpanderHeaderBorderBrushPointerOver", theme.Divider);
        Set("ExpanderHeaderBorderBrushPressed", theme.Divider);
        Set("ExpanderContentBackground", theme.Sidebar);
        Set("ExpanderContentBorderBrush", theme.Divider);
        // Fields on Surface cards (Studio) are sunk below the card; colours, so a brush can be made from them in XAML.
        _app.Resources["FieldColor"] = theme.Background;
        _app.Resources["FieldHoverColor"] = theme.Sidebar;
        _app.Resources["OutlineColor"] = theme.Track;
        _palette.RegionColor = theme.Background;

        var accent = (_settings.FollowCoverAccent ? _coverAccent : null) ?? theme.Accent;
        _accentBrush.Color = accent;
        _accentSoftBrush.Color = Color.FromArgb(AccentSoftAlpha, accent.R, accent.G, accent.B);
        _palette.Accent = accent; // Fluent's own controls (switches, selection) change at once; they cannot fade
    }

    private void Set(string key, Color color) => _app.Resources[key] = new SolidColorBrush(color);
}