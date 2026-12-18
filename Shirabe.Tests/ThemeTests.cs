using Avalonia.Media;

using Shirabe.Client.Services;

using Xunit;

namespace Shirabe.Tests;

public sealed class ThemeTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "shirabe-themes-" + Guid.NewGuid());

    public ThemeTests() => Directory.CreateDirectory(_folder);

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private void Write(string file, string json) => File.WriteAllText(Path.Combine(_folder, file), json);

    [Fact]
    public void Parse_takes_the_colours_given_and_the_rest_from_dark()
    {
        var theme = Theme.Parse("""{ "name": " Midnight ", "background": "#000011", "accent": "#112233" }""",
            out var error);

        Assert.Null(error);
        Assert.NotNull(theme);
        Assert.Equal("Midnight", theme.Name);
        Assert.Equal(Color.Parse("#000011"), theme.Background);
        Assert.Equal(Color.Parse("#112233"), theme.Accent);
        Assert.Equal(Theme.Dark.Surface, theme.Surface);
    }

    [Theory]
    [InlineData("""{ "background": "#000000" }""", "name")]
    [InlineData("""{ "name": "   " }""", "name")]
    [InlineData("""{ "name": "X", "accent": "pinkish" }""", "accent")]
    [InlineData("""{ "name": "X", "accent": 5 }""", "accent")]
    [InlineData("""[1, 2]""", "name")]
    [InlineData("""{ "name": "X", """, "")]
    public void Parse_rejects_files_that_are_not_themes_and_says_why(string json, string mentions)
    {
        Assert.Null(Theme.Parse(json, out var error));
        Assert.Contains(mentions, error);
    }

    [Fact]
    public void Catalog_lists_built_in_themes_first_then_custom_ones_by_file_name()
    {
        Write("b.json", """{ "name": "Beta" }""");
        Write("a.json", """{ "name": "Alpha" }""");

        var catalog = ThemeCatalog.Load(_folder);

        Assert.Equal(["Dark", "OLED", "Tokyo Night", "Nord", "Dracula", "Catppuccin Mocha", "Alpha", "Beta"], catalog.Themes.Select(theme => theme.Name));
        Assert.Empty(catalog.Problems);
    }

    [Fact]
    public void Catalog_reports_unusable_files_and_name_clashes_but_keeps_the_good_ones()
    {
        Write("broken.json", "{ nope");
        Write("clash.json", """{ "name": "dark" }""");
        Write("good.json", """{ "name": "Good" }""");

        var catalog = ThemeCatalog.Load(_folder);

        Assert.Equal(["Dark", "OLED", "Tokyo Night", "Nord", "Dracula", "Catppuccin Mocha", "Good"], catalog.Themes.Select(theme => theme.Name));
        Assert.Equal(2, catalog.Problems.Count);
        Assert.Contains(catalog.Problems, problem => problem.StartsWith("broken.json:"));
        Assert.Contains(catalog.Problems,
            problem => problem.StartsWith("clash.json:") && problem.Contains("already exists"));
    }

    [Fact]
    public void A_missing_folder_means_only_the_built_in_themes()
    {
        var catalog = ThemeCatalog.Load(Path.Combine(_folder, "nothing-here"));

        Assert.Equal(6, catalog.Themes.Count);
        Assert.Empty(catalog.Problems);
    }

    [Fact]
    public void Find_ignores_case_and_falls_back_to_dark()
    {
        var catalog = ThemeCatalog.Load(_folder);

        Assert.Same(Theme.Oled, catalog.Find("oled"));
        Assert.Same(Theme.Dark, catalog.Find("a deleted theme"));
        Assert.Same(Theme.Dark, catalog.Find(null));
    }

    [Fact]
    public void Oled_has_a_true_black_background()
    {
        Assert.Equal(Colors.Black, Theme.Oled.Background);
        Assert.Equal(Theme.Dark.TextPrimary, Theme.Oled.TextPrimary);
    }

    [Fact]
    public void Built_in_themes_have_their_own_names_and_readable_text()
    {
        var themes = new ThemeCatalog([], []).Themes;

        Assert.Equal(themes.Count, themes.Select(theme => theme.Name).Distinct().Count());
        foreach (var theme in themes)
        {
            Assert.True(Contrast(theme.TextPrimary, theme.Surface) >= 7, theme.Name);
            Assert.True(Contrast(theme.TextSecondary, theme.Surface) >= 4.5, theme.Name);
            Assert.True(Contrast(Colors.White, theme.Accent) >= 3, theme.Name + " accent"); // white text on accent buttons
        }
    }

    private static double Contrast(Color a, Color b)
    {
        static double Channel(byte value)
        {
            var c = value / 255.0;
            return c <= 0.03928 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
        }

        static double Luminance(Color c) => 0.2126 * Channel(c.R) + 0.7152 * Channel(c.G) + 0.0722 * Channel(c.B);

        var (high, low) = (Luminance(a), Luminance(b));
        if (high < low) (high, low) = (low, high);
        return (high + 0.05) / (low + 0.05);
    }
}
