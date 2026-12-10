using Shirabe.Client.Services;
using Shirabe.Client.ViewModels;
using Shirabe.Core.Library;
using Shirabe.Core.Playback;

using Xunit;

namespace Shirabe.Tests;

public class AudioSettingsTests
{
    private readonly AppSettings _settings = new();
    private readonly FakeAudioPlayer _engine = new();

    [Theory]
    [InlineData(NormalizationMode.Off, -6.0, 1.0, -12.0, 1.0, 1.0)]
    [InlineData(NormalizationMode.Track, -6.0206, 1.0, -12.0, 1.0, 0.5)]
    [InlineData(NormalizationMode.Album, -6.0, 1.0, -20.0, 1.0, 0.1)]
    [InlineData(NormalizationMode.Album, -20.0, 1.0, null, null, 0.1)] // no album value: the track's
    [InlineData(NormalizationMode.Track, null, null, -20.0, 1.0, 0.1)]
    [InlineData(NormalizationMode.Track, 6.0206, 0.25, null, null, 2.0)] // a boost the peak leaves room for
    [InlineData(NormalizationMode.Track, 12.0, 0.8, null, null, 1.25)] // ...stopped at the peak
    [InlineData(NormalizationMode.Track, 6.0, null, null, null, 1.0)] // no peak: never louder than recorded
    [InlineData(NormalizationMode.Track, null, null, null, null, 1.0)]
    public void The_gain_follows_the_mode_and_never_clips(NormalizationMode mode, double? track, double? trackPeak,
        double? album, double? albumPeak, double expected)
    {
        Assert.Equal(expected, new ReplayGain(track, trackPeak, album, albumPeak).Factor(mode), 3);
    }

    [Fact]
    public void The_speed_applies_only_while_the_speed_control_is_on()
    {
        _settings.PlaybackSpeed = 1.25;
        var player = Player();
        Assert.Equal(1, _engine.Speed);

        _settings.PlaybackSpeedControl = true;
        Assert.Equal(1.25, _engine.Speed);
        _settings.PlaybackSpeedControl = false;
        Assert.Equal(1, _engine.Speed);
        Assert.Equal(1.25, _settings.PlaybackSpeed); // remembered for next time
        Assert.Equal(1, player.EffectiveSpeed);
    }

    [Theory]
    [InlineData(0.8, "0.8×", true, false, false)]
    [InlineData(1.0, "1×", false, true, false)]
    [InlineData(1.25, "1.25×", false, false, true)]
    [InlineData(1.1, "1.1×", false, false, false)]
    public void The_speed_menu_marks_the_preset_in_use(double speed, string text, bool slowed, bool normal, bool spedUp)
    {
        var player = Player();
        var changed = new List<string?>();
        player.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        _settings.PlaybackSpeed = speed == 1 ? 1.5 : 1; // so that the next line is a change
        _settings.PlaybackSpeed = speed;

        Assert.Equal((text, slowed, normal, spedUp, !normal),
            (player.SpeedText, player.IsSlowed, player.IsNormalSpeed, player.IsSpedUp, player.IsSpeedChanged));
        Assert.Contains(nameof(player.SpeedText), changed);
        Assert.Contains(nameof(player.IsSpedUp), changed);
    }

    [Fact]
    public void The_preset_buttons_set_the_speed()
    {
        var player = Player();

        player.UseSlowedSpeedCommand.Execute(null);
        Assert.Equal(0.8, _settings.PlaybackSpeed);
        player.UseSpedUpSpeedCommand.Execute(null);
        Assert.Equal(1.25, _settings.PlaybackSpeed);
        player.UseNormalSpeedCommand.Execute(null);
        Assert.Equal(1, _settings.PlaybackSpeed);
    }

    [Fact]
    public void The_pitch_shift_applies_only_while_the_speed_control_is_on_like_the_speed()
    {
        _settings.PitchSemitones = 3;
        var player = Player();
        Assert.Equal(0, _engine.PitchShift);

        _settings.PlaybackSpeedControl = true;
        Assert.Equal(3, _engine.PitchShift);
        _settings.PitchSemitones = -5;
        Assert.Equal(-5, _engine.PitchShift);
        _settings.PlaybackSpeedControl = false;
        Assert.Equal(0, _engine.PitchShift);
        Assert.Equal(-5, _settings.PitchSemitones); // remembered for next time
        Assert.Equal(0, player.EffectivePitch);
    }

    [Theory]
    [InlineData(3, "+3", true)]
    [InlineData(-2, "-2", true)]
    [InlineData(0, "0", false)]
    public void The_speed_menu_shows_the_shift_with_its_sign_and_marks_the_button(int semitones, string text, bool changed)
    {
        var player = Player();
        var raised = new List<string?>();
        player.PropertyChanged += (_, e) => raised.Add(e.PropertyName);

        _settings.PitchSemitones = semitones == 0 ? 1 : 0; // so that the next line is a change
        _settings.PitchSemitones = semitones;

        Assert.Equal((text, changed, changed), (player.PitchText, player.IsPitchChanged, player.IsSpeedOrPitchChanged));
        Assert.Contains(nameof(player.PitchText), raised);
        Assert.Contains(nameof(player.IsSpeedOrPitchChanged), raised);
    }

    [Fact]
    public void The_speed_button_is_marked_when_only_the_speed_is_changed_too()
    {
        var player = Player();

        _settings.PlaybackSpeed = 1.25;

        Assert.True(player.IsSpeedOrPitchChanged);
        Assert.False(player.IsPitchChanged);
    }

    [Fact]
    public void Reset_sets_the_pitch_back_and_the_slider_cannot_leave_the_octave()
    {
        var player = Player();
        _settings.PitchSemitones = 7;

        player.ResetPitchCommand.Execute(null);
        Assert.Equal(0, _settings.PitchSemitones);

        _settings.PitchSemitones = 40;
        Assert.Equal(12, _settings.PitchSemitones);
        _settings.PitchSemitones = -40;
        Assert.Equal(-12, _settings.PitchSemitones);
    }

    [Fact]
    public void The_gear_in_the_speed_menu_opens_the_audio_settings()
    {
        var player = Player();
        var shell = new MainViewModel(player, null, null);

        player.OpenAudioSettingsCommand.Execute(null);

        Assert.True(shell.IsSettingsSelected);
        Assert.IsType<AudioSettingsViewModel>(shell.Settings.SelectedPage);
    }

    [Fact]
    public void The_player_follows_keep_pitch_reverb_and_the_equaliser()
    {
        _settings.Reverb = true;
        _settings.ParametricBands = ParametricEq.FromGains([3, -3]);
        _settings.EqualizerPreamp = -4;
        Player();
        Assert.True(_engine.Reverb);
        Assert.False(_engine.KeepPitch);
        Assert.Empty(_engine.Equalizer); // switched off: the saved bands wait
        Assert.Equal(0, _engine.EqualizerPreamp);

        _settings.KeepPitch = true;
        _settings.Reverb = false;
        _settings.EqualizerEnabled = true;

        Assert.True(_engine.KeepPitch);
        Assert.False(_engine.Reverb);
        Assert.Equal([3, -3, 0, 0, 0, 0, 0, 0, 0, 0], _engine.Equalizer.Select(band => band.Gain));
        Assert.Equal(-4, _engine.EqualizerPreamp);
    }

    [Fact]
    public void An_equaliser_row_changes_its_band_and_reset_brings_back_ten_flat_ones()
    {
        var page = new AudioSettingsViewModel(_settings, player: Player());
        _settings.EqualizerEnabled = true;
        var rows = page.Bands;

        page.Bands[5].Gain = 4;
        page.Bands[5].TypeIndex = (int)EqualizerFilter.HighShelf;
        page.Bands[5].TypeIndex = -1; // what a combo box says while it has no selection
        page.Bands[5].Frequency = 1500;
        page.Bands[5].Frequency = null; // an emptied box
        page.Bands[5].Q = 99;

        Assert.Same(rows, page.Bands); // the same rows, so that the one being typed in keeps the focus
        Assert.Equal(new EqualizerBand(EqualizerFilter.HighShelf, 1500, 4, 30), _engine.Equalizer[5]);
        Assert.Equal(("+4 dB", "Band 6: Gain"), (page.Bands[5].GainText, page.Bands[5].GainName));

        _settings.EqualizerPreamp = -3;
        page.ResetEqualizerCommand.Execute(null);

        Assert.Equal(ParametricEq.FromGains([]), _engine.Equalizer);
        Assert.Equal((0, "0 dB"), (_engine.EqualizerPreamp, page.PreampText));
    }

    [Fact]
    public void A_pass_filter_row_starts_flat_takes_a_slope_and_shows_no_gain_and_a_band_can_be_switched_off()
    {
        var page = new AudioSettingsViewModel(_settings, player: Player());
        _settings.EqualizerEnabled = true;
        var row = page.Bands[2];
        Assert.True(row.HasGain);
        Assert.Equal(new[] { "12 dB/oct", "24 dB/oct", "36 dB/oct", "48 dB/oct" }, row.SlopeOptions);

        row.TypeIndex = (int)EqualizerFilter.HighPass;
        row.SlopeIndex = 2; // 36 dB per octave
        row.Enabled = false;

        Assert.Equal(new EqualizerBand(EqualizerFilter.HighPass, 125, 0, ParametricEq.FlatQ, 36, Enabled: false),
            _engine.Equalizer[2]);
        Assert.Equal((false, true, 2, false), (row.HasGain, row.IsPassBand, row.SlopeIndex, row.Enabled));

        // Between two pass filters the Q is the user's; from a pass filter to a peak it stays too.
        row.Q = 3;
        row.TypeIndex = (int)EqualizerFilter.LowPass;
        row.TypeIndex = (int)EqualizerFilter.Peak;
        Assert.Equal(3, _engine.Equalizer[2].Q);
        Assert.True(row.HasGain);
    }

    [Fact]
    public async Task Import_replaces_the_bands_and_a_file_without_any_changes_nothing()
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".txt");
        try
        {
            var picker = new FakeFilePicker { OpenResult = path };
            var page = new AudioSettingsViewModel(_settings, player: Player(), files: picker);
            _settings.EqualizerPreamp = 5;
            File.WriteAllText(path, "Preamp: -4 dB\nFilter 1: ON PK Fc 300 Hz Gain 4 dB Q 2\nFilter 2: ON LP Fc 9 Hz");

            await page.ImportCommand.ExecuteAsync(null);

            Assert.Equal([new(EqualizerFilter.Peak, 300, 4, 2)], _settings.ParametricBands);
            Assert.Equal(0, _settings.EqualizerPreamp);
            Assert.Equal("Bands imported: 1. Filters left out: 1.", page.ImportMessage);

            File.WriteAllText(path, "not an equalizer");
            await page.ImportCommand.ExecuteAsync(null);
            Assert.Equal("No usable filters in that file. Nothing was changed.", page.ImportMessage);

            File.WriteAllText(path, new string(' ', EqualizerFile.MaxLength) + "\nFilter: ON PK Fc 9 Hz Gain 1 dB Q 1");
            await page.ImportCommand.ExecuteAsync(null);
            Assert.Single(_settings.ParametricBands);
            Assert.Equal(300, _settings.ParametricBands[0].Frequency); // too long to be read

            File.Delete(path);
            await page.ImportCommand.ExecuteAsync(null);
            Assert.Equal("That file could not be read.", page.ImportMessage);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Bands_can_be_added_up_to_the_limit_and_removed_to_none()
    {
        var page = new AudioSettingsViewModel(_settings, player: Player());
        _settings.EqualizerEnabled = true;

        while (page.AddBandCommand.CanExecute(null)) page.AddBandCommand.Execute(null);

        Assert.Equal(ParametricEq.MaxBands, page.Bands.Count);

        page.Bands[0].RemoveCommand.Execute(null);

        Assert.Equal(62.5, _engine.Equalizer[0].Frequency);
        while (page.Bands.Count > 0) page.Bands[^1].RemoveCommand.Execute(null);
        Assert.Empty(_engine.Equalizer);
    }

    [Fact]
    public void The_old_sliders_become_bands_and_stay_in_the_file_while_an_emptied_list_stays_empty()
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json");
        try
        {
            File.WriteAllText(path, """{ "EqualizerGains": [3, -3] }""");
            var settings = AppSettings.Load(path);

            Assert.Equal(ParametricEq.FromGains([3, -3]), settings.ParametricBands);

            settings.ParametricBands = [];
            var saved = AppSettings.Load(path);

            Assert.Empty(saved.ParametricBands);
            Assert.Equal([3, -3], saved.EqualizerGains!);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData("""{ "ParametricBands": null, "EqualizerGains": null }""", 10, 31.25, 0)]
    [InlineData("""{ "EqualizerGains": [99] }""", 10, 31.25, 24)]
    [InlineData("""{ "ParametricBands": [null, { "Type": 7 }, { "Frequency": 1, "Gain": -99 }] }""", 1, 20, -24)]
    public void Equaliser_values_from_the_file_are_made_to_fit(string json, int count, double frequency, double gain)
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json");
        try
        {
            File.WriteAllText(path, json);

            var bands = AppSettings.Load(path).ParametricBands;

            Assert.Equal(count, bands.Length);
            Assert.Equal((frequency, gain), (bands[0].Frequency, bands[0].Gain));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task The_player_follows_speed_and_volume_curve()
    {
        _settings.PlaybackSpeedControl = true;
        _settings.PlaybackSpeed = 1.25;
        var player = Player();
        Assert.Equal(1.25, _engine.Speed);

        player.Volume = 0.5;
        Assert.Equal(0.5f, _engine.Volume);
        _settings.ExponentialVolume = true;
        Assert.Equal(0.125f, _engine.Volume);
        Assert.Equal(0.5, player.Volume); // the slider stays where it is
        player.Volume = 1;
        Assert.Equal(1f, _engine.Volume);

        _settings.PlaybackSpeed = 0.75;
        Assert.Equal(0.75, _engine.Speed);
        await player.PlayAsync(Song("A"));
        Assert.Equal(0.75, _engine.Speed);
    }

    [Fact]
    public async Task Normalisation_sets_the_gain_for_each_song_and_follows_the_setting_while_playing()
    {
        var source = new FakeReplayGain();
        var player = Player(source);

        await player.PlayAsync(Song("loud"));
        Assert.Equal(1f, _engine.Gain);
        Assert.Equal(0, source.Reads); // off: the file is not read

        _settings.Normalization = NormalizationMode.Track;
        Assert.Equal(0.5f, _engine.Gain, 3);
        _settings.Normalization = NormalizationMode.Album;
        Assert.Equal(0.25f, _engine.Gain, 3);

        await player.PlayAsync(Song("untagged"));
        Assert.Equal(1f, _engine.Gain);
        await player.PlayAsync(Song("loud"));
        Assert.Equal(0.25f, _engine.Gain, 3);
        Assert.Equal(0.25f, _engine.GainsAtLoad[^1], 3); // already in force when the song was loaded

        _settings.Normalization = NormalizationMode.Off;
        Assert.Equal(1f, _engine.Gain);
    }

    [Fact]
    public void The_wheel_moves_the_volume_by_the_chosen_step()
    {
        var player = Player();
        player.Volume = 0.504;

        player.ScrollVolume(-1);
        Assert.Equal(0.49, player.Volume);
        _settings.VolumeScrollStep = 10;
        player.ScrollVolume(1);
        Assert.Equal(0.59, player.Volume);
        for (var i = 0; i < 10; i++) player.ScrollVolume(1);
        Assert.Equal(1, player.Volume);
    }

    [Fact]
    public void The_chosen_device_is_applied_at_once_and_a_missing_one_is_reported_not_forgotten()
    {
        var output = new FakeOutput();
        _settings.OutputDevice = "headphones";

        var page = new AudioSettingsViewModel(_settings, output);

        Assert.Equal("headphones", output.Used); // at startup, before the page is ever shown
        Assert.True(page.IsDeviceMissing);
        Assert.Equal("", page.SelectedDevice!.Id);
        page.SelectedDevice = null; // a combo box reset must not clear the choice
        Assert.Equal("headphones", _settings.OutputDevice);

        // A combo box writes its own idea of the selection back while the list is being replaced.
        page.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(page.Devices)) page.SelectedDevice = page.Devices[0];
        };
        output.Devices.Add(new("headphones", "Headphones")); // plugged in again
        page.RefreshCommand.Execute(null);

        Assert.Equal("headphones", _settings.OutputDevice);
        Assert.False(page.IsDeviceMissing);
        Assert.Equal("Headphones", page.SelectedDevice!.Name);

        var list = page.Devices;
        page.SelectedDevice = list[0];

        Assert.Equal("", _settings.OutputDevice);
        Assert.Equal("", output.Used);
        Assert.Same(list, page.Devices); // the list must not change while a choice is being applied
    }

    [Fact]
    public void The_page_describes_the_output_and_the_loaded_file()
    {
        var output = new FakeOutput();
        var page = new AudioSettingsViewModel(_settings, output);

        Assert.Equal("Speakers · 48 kHz · channels: 2", page.OutputText);
        Assert.Equal("Nothing playing", page.SourceText);

        output.Source = new SourceInfo("FLAC", 44100, 2, 16, null);
        page.RefreshCommand.Execute(null);

        Assert.Equal("FLAC · 44.1 kHz · channels: 2 · 16-bit", page.SourceText);
    }

    [Fact]
    public void The_page_follows_the_output_when_the_system_moves_it()
    {
        var output = new FakeOutput();
        var page = new AudioSettingsViewModel(_settings, output);

        output.Output = new("Headphones", 44100, 2);
        output.RaiseOutputChanged();

        Assert.Equal("Headphones · 44.1 kHz · channels: 2", page.OutputText);
    }

    [Fact]
    public void Audio_settings_are_saved_and_odd_values_in_the_file_are_made_usable()
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json");
        try
        {
            File.WriteAllText(path, """{ "OutputDevice": null, "PlaybackSpeed": 0, "VolumeScrollStep": 900 }""");
            var settings = AppSettings.Load(path);

            Assert.Equal("", settings.OutputDevice);
            Assert.Equal(0.5, settings.PlaybackSpeed);
            Assert.Equal(25, settings.VolumeScrollStep);

            settings.Normalization = NormalizationMode.Album;

            Assert.Contains("\"Album\"", File.ReadAllText(path));
            Assert.Equal(NormalizationMode.Album, AppSettings.Load(path).Normalization);
        }
        finally
        {
            File.Delete(path);
        }
    }

    private PlayerViewModel Player(IReplayGainSource? source = null)
    {
        SynchronizationContext.SetSynchronizationContext(null);
        return new PlayerViewModel(_engine, _settings, source);
    }

    private static TrackSummary Song(string title) =>
        new(Guid.NewGuid(), title, null, null, null,
            new Uri(Path.Combine(Path.GetTempPath(), title + ".mp3")).AbsoluteUri);

    private sealed class FakeReplayGain : IReplayGainSource
    {
        public int Reads { get; private set; }

        public Task<ReplayGain?> ReadAsync(string mediaUri, CancellationToken cancellationToken = default)
        {
            Reads++;
            return Task.FromResult(mediaUri.Contains("loud") ? new ReplayGain(-6.0206, 1, -12.0412, 1) : null);
        }
    }

    private sealed class FakeOutput : IAudioOutput
    {
        public List<OutputDevice> Devices { get; } = [new("speakers", "Speakers")];

        public string? Used { get; private set; }

        public SourceInfo? Source { get; set; }

        public IReadOnlyList<OutputDevice> GetDevices() => [.. Devices];

        public bool UseDevice(string id)
        {
            Used = id;
            return id.Length == 0 || Devices.Any(device => device.Id == id);
        }

        public OutputInfo? Output { get; set; } = new("Speakers", 48000, 2);

        public OutputInfo? GetOutput() => Output;

        public event EventHandler? OutputChanged;

        public void RaiseOutputChanged() => OutputChanged?.Invoke(this, EventArgs.Empty);

        public SourceInfo? GetSource() => Source;
    }
}