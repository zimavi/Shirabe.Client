using Shirabe.Client.Services;
using Shirabe.Client.ViewModels;
using Shirabe.Core.Playback;

using Xunit;

namespace Shirabe.Tests;

public sealed class EqualizerPresetTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("shirabe-presets");
    private readonly AppSettings _settings = new();

    private string Folder => Path.Combine(_root.FullName, "presets");

    public void Dispose() => _root.Delete(recursive: true);

    private static EqualizerPreset Warm(string name = "Warm") => new(name, -3.5,
    [
        new(EqualizerFilter.LowShelf, 100, 4, 0.7),
        new(EqualizerFilter.HighPass, 30, 0, ParametricEq.FlatQ, Slope: 24),
        new(EqualizerFilter.Notch, 50, 0, 5, Enabled: false),
    ]);

    private EqualizerPresetStore Store()
    {
        var store = new EqualizerPresetStore(Folder);
        store.Reload();
        return store;
    }

    [Fact]
    public void A_preset_survives_being_written_and_read()
    {
        var preset = Warm();

        var back = EqualizerPreset.Parse(preset.ToJson(), out var error);

        Assert.Null(error);
        Assert.Equal(preset.Name, back!.Name);
        Assert.Equal(preset.Preamp, back.Preamp);
        Assert.Equal(preset.Bands, back.Bands);
    }

    [Fact]
    public void Values_outside_the_limits_are_brought_within_them()
    {
        var preset = EqualizerPreset.Parse("""
            { "name": "  Loud  ", "preamp": 99, "bands": [ { "type": "peak", "frequency": 5, "gain": 99, "q": 0 } ] }
            """, out _)!;

        Assert.Equal("Loud", preset.Name);
        Assert.Equal(ParametricEq.MaxPreamp, preset.Preamp);
        Assert.Single(preset.Bands);
        Assert.InRange(preset.Bands[0].Frequency, 20, 20000);
    }

    [Theory]
    [InlineData("{ \"bands\": [] }")]
    [InlineData("{ \"name\": \"  \", \"bands\": [] }")]
    [InlineData("{ \"name\": \"x\" }")]
    [InlineData("not json")]
    [InlineData("{ \"name\": \"x\", \"bands\": [ { \"type\": \"wobble\" } ] }")]
    public void A_file_without_a_name_or_bands_is_not_a_preset(string json)
    {
        Assert.Null(EqualizerPreset.Parse(json, out var error));
        Assert.False(string.IsNullOrEmpty(error));
    }

    [Fact]
    public void A_missing_folder_means_no_presets()
    {
        var store = Store();

        Assert.Empty(store.Presets);
        Assert.Empty(store.Problems);
        Assert.False(store.Exists("Warm"));
    }

    [Fact]
    public void A_saved_preset_is_listed_and_found_again_by_a_new_store()
    {
        Store().Save(Warm());

        var again = Store();

        Assert.Equal(["Warm"], again.Presets.Select(preset => preset.Name));
        Assert.True(again.Exists("warm"));
        Assert.Equal(Warm().Bands, again.Presets[0].Bands);
    }

    [Fact]
    public void Saving_under_a_name_in_use_replaces_that_preset_in_its_own_file()
    {
        var store = Store();
        store.Save(Warm());
        var files = Directory.GetFiles(Folder);

        store.Save(Warm("WARM") with { Preamp = 2 });

        Assert.Equal(files, Directory.GetFiles(Folder));
        var preset = Assert.Single(store.Presets);
        Assert.Equal((2, "WARM"), (preset.Preamp, preset.Name));
    }

    [Fact]
    public void A_name_that_is_no_file_name_still_gets_a_file()
    {
        var store = Store();

        store.Save(Warm("AC/DC: Live?"));
        store.Save(Warm("CON"));
        store.Save(Warm("a_b"));
        store.Save(Warm("a:b")); // same file name as the one before, once made safe

        Assert.Equal(4, store.Presets.Count);
        Assert.Equal(4, Directory.GetFiles(Folder, "*.json").Length);
        Assert.Empty(Directory.GetFiles(Folder, "*.tmp"));
    }

    [Fact]
    public void Deleting_removes_the_file_and_the_preset()
    {
        var store = Store();
        store.Save(Warm());
        store.Save(Warm("Bright"));

        store.Delete("warm");

        Assert.Equal(["Bright"], store.Presets.Select(preset => preset.Name));
        Assert.Single(Directory.GetFiles(Folder));
    }

    [Fact]
    public void A_file_that_cannot_be_used_is_reported_and_left_alone()
    {
        Directory.CreateDirectory(Folder);
        File.WriteAllText(Path.Combine(Folder, "broken.json"), "{ nope");
        File.WriteAllText(Path.Combine(Folder, "a.json"), Warm().ToJson());
        File.WriteAllText(Path.Combine(Folder, "b.json"), Warm("WARM").ToJson());

        var store = Store();

        Assert.Equal(["Warm"], store.Presets.Select(preset => preset.Name));
        Assert.Equal(2, store.Problems.Count);
        Assert.Contains(store.Problems, problem => problem.StartsWith("broken.json: "));
        Assert.Contains(store.Problems, problem => problem.StartsWith("b.json: ") && problem.Contains("WARM"));
        Assert.Equal("{ nope", File.ReadAllText(Path.Combine(Folder, "broken.json")));
    }

    [Fact]
    public void Picking_a_preset_sets_the_equalizer_and_switches_it_on()
    {
        var page = new AudioSettingsViewModel(_settings, presets: SavedStore(Warm()));
        Assert.False(_settings.EqualizerEnabled);

        page.SelectedPreset = page.Presets[0];

        Assert.Equal(Warm().Bands, _settings.ParametricBands);
        Assert.Equal(-3.5, _settings.EqualizerPreamp);
        Assert.True(_settings.EqualizerEnabled);
        Assert.Equal("Warm", page.PresetName);
    }

    [Fact]
    public void Changing_the_equalizer_by_hand_clears_the_pick_but_loading_does_not()
    {
        var page = new AudioSettingsViewModel(_settings, presets: SavedStore(Warm()));
        page.SelectedPreset = page.Presets[0];
        Assert.NotNull(page.SelectedPreset);

        _settings.EqualizerPreamp = 1;

        Assert.Null(page.SelectedPreset);
        Assert.False(page.DeletePresetCommand.CanExecute(null));
    }

    [Fact]
    public void The_button_says_Replace_only_while_the_name_is_taken()
    {
        var page = new AudioSettingsViewModel(_settings, presets: SavedStore(Warm()));
        Assert.False(page.SavePresetCommand.CanExecute(null)); // no name yet

        page.PresetName = "Bright";
        var save = page.PresetSaveText;
        page.PresetName = "warm";

        Assert.NotEqual(save, page.PresetSaveText);
        Assert.True(page.SavePresetCommand.CanExecute(null));
    }

    [Fact]
    public void Saving_stores_the_current_equalizer_and_selects_it()
    {
        var store = Store();
        var page = new AudioSettingsViewModel(_settings, presets: store);
        _settings.ParametricBands = Warm().Bands;
        _settings.EqualizerPreamp = -3.5;

        page.PresetName = "  Mine ";
        page.SavePresetCommand.Execute(null);

        Assert.Equal(Warm().Bands, Store().Presets.Single(preset => preset.Name == "Mine").Bands);
        Assert.Equal("Mine", page.SelectedPreset?.Name);
        Assert.True(page.DeletePresetCommand.CanExecute(null));
    }

    [Fact]
    public void Deleting_removes_the_picked_preset_from_the_list()
    {
        var page = new AudioSettingsViewModel(_settings, presets: SavedStore(Warm()));
        page.SelectedPreset = page.Presets[0];

        page.DeletePresetCommand.Execute(null);

        Assert.Empty(page.Presets);
        Assert.Null(page.SelectedPreset);
        Assert.Empty(Directory.GetFiles(Folder));
    }

    [Fact]
    public void Files_that_cannot_be_used_are_listed_on_the_page()
    {
        Directory.CreateDirectory(Folder);
        File.WriteAllText(Path.Combine(Folder, "broken.json"), "{ nope");

        var page = new AudioSettingsViewModel(_settings, presets: Store());

        Assert.StartsWith("broken.json: ", page.PresetMessage);
    }

    private EqualizerPresetStore SavedStore(EqualizerPreset preset)
    {
        var store = Store();
        store.Save(preset);
        return store;
    }
}