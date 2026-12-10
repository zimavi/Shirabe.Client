using System.Globalization;

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

using Shirabe.Client.Localization;
using Shirabe.Client.Services;
using Shirabe.Core.Playback;

namespace Shirabe.Client.ViewModels;

/// <summary>
/// Output device, playback, equaliser and volume. Choosing the device is done here, the saved one at startup too; the rest
/// are settings the <see cref="PlayerViewModel"/> follows by itself.
/// </summary>
public sealed partial class AudioSettingsViewModel : SettingsPageViewModel
{
    private readonly IAudioOutput? _output;
    private readonly IFilePicker? _files;
    private readonly EqualizerPresetStore? _presets;
    private bool _listChanging;
    private bool _applyingPreset;
    private EqualizerPreset? _selectedPreset;

    /// <param name="output">Null: the player cannot say or change where the sound goes.</param>
    /// <param name="presets">Null: no folder to keep presets in, so the preset controls are hidden.</param>
    public AudioSettingsViewModel(AppSettings settings, IAudioOutput? output = null, PlayerViewModel? player = null,
        IFilePicker? files = null, EqualizerPresetStore? presets = null)
        : base("Audio_Title", "Audio_Description", "Icon.Settings.Audio")
    {
        Settings = settings;
        _output = output;
        _files = files;
        _presets = presets;
        SupportsCrossfade = player?.SupportsCrossfade ?? false;
        Bands = Rows();
        Refresh();
        ReloadPresets();

        // shortcut: never unsubscribed, fine while the settings pages live as long as the app
        if (player is not null) player.TrackLoaded += (_, _) => RefreshInfo();
        if (output is not null) output.OutputChanged += (_, _) => OnUiThread(RefreshInfo);
        settings.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(AppSettings.EqualizerPreamp)) OnPropertyChanged(nameof(PreampText));
            if (e.PropertyName == nameof(AppSettings.CrossfadeSeconds)) OnPropertyChanged(nameof(CrossfadeText));
            // Once the sound no longer is what the preset says, the list must not claim it is.
            if (e.PropertyName is nameof(AppSettings.ParametricBands) or nameof(AppSettings.EqualizerPreamp)
                && !_applyingPreset)
                ShowSelected(null);
            if (e.PropertyName != nameof(AppSettings.ParametricBands)) return;

            // New rows only when their number changes, so that a field being edited keeps the focus.
            if (Bands.Count != settings.ParametricBands.Length)
            {
                SelectedBand = -1; // the numbers of the bands have shifted; the graph picks the one it added
                Bands = Rows();
            }
            else
                foreach (var band in Bands)
                    band.Refresh();
        };
        Loc.Instance.LanguageChanged += (_, _) => OnUiThread(() =>
        {
            Refresh(); // the "System default" entry and the info lines are translated
            foreach (var option in NormalizationOptions) option.Refresh();
            foreach (var band in Bands) band.Refresh();
            OnPropertyChanged(nameof(PreampText));
            OnPropertyChanged(nameof(CrossfadeText));
            ImportMessage = null; // made in the previous language
            _presets?.Reload(); // so are the reasons given for the files that cannot be used
            ShowPresets();
            OnPropertyChanged(nameof(PresetSaveText));
        });
    }

    public AppSettings Settings { get; }

    public bool HasOutput => _output is not null;

    /// <summary>False with a player that cannot be told the next song: the setting is hidden.</summary>
    public bool SupportsCrossfade { get; }

    public string CrossfadeText => Settings.CrossfadeSeconds == 0
        ? Loc.Get("Audio_CrossfadeOff")
        : Loc.Get("Audio_Seconds", Settings.CrossfadeSeconds);

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(AddBandCommand))]
    public partial IReadOnlyList<EqualizerBandViewModel> Bands { get; set; }

    /// <summary>The band whose circle is picked on the graph, or -1; its row is marked.</summary>
    [ObservableProperty] public partial int SelectedBand { get; set; } = -1;

    partial void OnSelectedBandChanged(int value)
    {
        foreach (var (band, index) in Bands.Select((band, index) => (band, index))) band.IsSelected = index == value;
    }

    public string PreampText => Decibels(Settings.EqualizerPreamp);

    [RelayCommand(CanExecute = nameof(CanAddBand))]
    private void AddBand() =>
        Settings.ParametricBands = [.. Settings.ParametricBands, new(EqualizerFilter.Peak, 1000, 0, Math.Sqrt(2))];

    private bool CanAddBand() => Bands.Count < ParametricEq.MaxBands;

    [RelayCommand]
    private void ResetEqualizer()
    {
        Settings.ParametricBands = ParametricEq.FromGains([]);
        Settings.EqualizerPreamp = 0;
        ImportMessage = null;
    }

    public bool CanImport => _files is not null;

    /// <summary>What came of the last import.</summary>
    [ObservableProperty] public partial string? ImportMessage { get; set; }

    /// <summary>Replaces the bands with those of an AutoEq (Equalizer APO) file.</summary>
    [RelayCommand]
    private async Task ImportAsync()
    {
        if (await _files!.PickOpenAsync(Loc.Get("Audio_ImportTitle"), Loc.Get("Audio_ImportFiles"), "*.txt")
            is not { } path)
            return;

        string? text = null;
        try
        {
            if (new FileInfo(path).Length <= EqualizerFile.MaxLength) text = await File.ReadAllTextAsync(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ImportMessage = Loc.Get("Audio_ImportFailed");
            return;
        }

        var (bands, skipped) = EqualizerFile.Parse(text ?? "");
        if (bands.Length == 0)
        {
            ImportMessage = Loc.Get("Audio_ImportNothing");
            return;
        }

        Settings.ParametricBands = bands;
        Settings.EqualizerPreamp = 0;
        ImportMessage = skipped == 0
            ? Loc.Get("Audio_Imported", bands.Length)
            : Loc.Get("Audio_ImportedSome", bands.Length, skipped);
    }

    public bool CanUsePresets => _presets is not null;

    [ObservableProperty] public partial IReadOnlyList<EqualizerPreset> Presets { get; set; } = [];

    /// <summary>The preset the equaliser currently is; null once it has been changed by hand.</summary>
    public EqualizerPreset? SelectedPreset
    {
        get => _selectedPreset;
        set
        {
            // A combo box writes null back while its list is being replaced; that is not the user choosing.
            if (value is null || value == _selectedPreset) return;
            ShowSelected(value);
            Apply(value);
        }
    }

    /// <summary>What the Save button saves under; the one picked from the list, until it is changed.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PresetSaveText))]
    [NotifyCanExecuteChangedFor(nameof(SavePresetCommand))]
    public partial string PresetName { get; set; } = "";

    /// <summary>"Replace" when saving would overwrite a preset, so that it is not done by accident.</summary>
    public string PresetSaveText => Loc.Get(_presets?.Exists(PresetName) == true ? "Audio_PresetReplace" : "Audio_PresetSave");

    /// <summary>Why a preset could not be saved or deleted, or which files in the folder cannot be used.</summary>
    [ObservableProperty] public partial string? PresetMessage { get; set; }

    [RelayCommand(CanExecute = nameof(CanSavePreset))]
    private void SavePreset()
    {
        var preset = new EqualizerPreset(PresetName.Trim(), Settings.EqualizerPreamp, Settings.ParametricBands);
        try
        {
            _presets!.Save(preset);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            PresetMessage = Loc.Get("Audio_PresetSaveFailed", ex.Message);
            return;
        }

        ShowPresets(preset.Name);
    }

    private bool CanSavePreset() => _presets is not null && !string.IsNullOrWhiteSpace(PresetName);

    [RelayCommand(CanExecute = nameof(CanDeletePreset))]
    private void DeletePreset()
    {
        try
        {
            _presets!.Delete(_selectedPreset!.Name);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            PresetMessage = ex.Message;
            return;
        }

        ShowPresets();
    }

    private bool CanDeletePreset() => _selectedPreset is not null;

    private void ReloadPresets()
    {
        _presets?.Reload();
        ShowPresets();
    }

    /// <summary>Lists what the store holds, keeping the pick (by name) if it is still there.</summary>
    private void ShowPresets(string? select = null)
    {
        if (_presets is null) return;

        select ??= _selectedPreset?.Name;
        Presets = _presets.Presets;
        ShowSelected(Presets.FirstOrDefault(preset => string.Equals(preset.Name, select, StringComparison.OrdinalIgnoreCase)));
        PresetMessage = _presets.Problems.Count == 0 ? null : string.Join(Environment.NewLine, _presets.Problems);
        OnPropertyChanged(nameof(PresetSaveText));
    }

    private void ShowSelected(EqualizerPreset? preset)
    {
        if (preset == _selectedPreset) return;

        _selectedPreset = preset;
        OnPropertyChanged(nameof(SelectedPreset));
        DeletePresetCommand.NotifyCanExecuteChanged();
        if (preset is not null) PresetName = preset.Name;
    }

    private void Apply(EqualizerPreset preset)
    {
        _applyingPreset = true;
        try
        {
            Settings.ParametricBands = preset.Bands;
            Settings.EqualizerPreamp = preset.Preamp;
            Settings.EqualizerEnabled = true; // picking a preset to hear it is the point
        }
        finally
        {
            _applyingPreset = false;
        }

        ImportMessage = null;
    }

    private IReadOnlyList<EqualizerBandViewModel> Rows() =>
        [.. Enumerable.Range(0, Settings.ParametricBands.Length)
            .Select(band => new EqualizerBandViewModel(Settings, band) { IsSelected = band == SelectedBand })];

    internal static string Decibels(double value) =>
        Loc.Get("Audio_Decibels", value.ToString("+0.#;-0.#;0", CultureInfo.InvariantCulture));

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectedDevice))]
    public partial IReadOnlyList<OutputDevice> Devices { get; set; } = [];

    /// <summary>The saved device is not connected, so the system's default plays.</summary>
    [ObservableProperty]
    public partial bool IsDeviceMissing { get; set; }

    public OutputDevice? SelectedDevice
    {
        get => Devices.FirstOrDefault(device => device.Id == Settings.OutputDevice) ?? Devices.FirstOrDefault();
        set
        {
            // A combo box writes back while its list is being replaced; that is not the user choosing.
            if (_listChanging || value is null || value.Id == Settings.OutputDevice) return;
            Settings.OutputDevice = value.Id;
            // Not Refresh(): the list must stay as it is while the combo box is still applying the choice.
            UseChosenDevice();
        }
    }

    [ObservableProperty] public partial string? OutputText { get; set; }

    [ObservableProperty] public partial string? SourceText { get; set; }

    public IReadOnlyList<NormalizationOption> NormalizationOptions { get; } =
        [.. Enum.GetValues<NormalizationMode>().Select(mode => new NormalizationOption(mode))];

    public NormalizationOption? SelectedNormalization
    {
        get => NormalizationOptions.FirstOrDefault(option => option.Mode == Settings.Normalization);
        set
        {
            if (value is not null) Settings.Normalization = value.Mode;
        }
    }

    public IReadOnlyList<int> ScrollSteps { get; } = [1, 2, 5, 10];

    /// <summary>Reads the devices again and moves to the chosen one, which may have been plugged in since.</summary>
    [RelayCommand]
    private void Refresh()
    {
        if (_output is not null)
        {
            OutputDevice[] devices = [new("", Loc.Get("Audio_SystemDefault")), .. _output.GetDevices()];
            if (!devices.SequenceEqual(Devices))
            {
                _listChanging = true;
                try
                {
                    Devices = devices;
                }
                finally
                {
                    _listChanging = false;
                }

                OnPropertyChanged(nameof(SelectedDevice));
            }
        }

        UseChosenDevice();
    }

    private void UseChosenDevice()
    {
        if (_output is not null)
            IsDeviceMissing = !_output.UseDevice(Settings.OutputDevice) && Settings.OutputDevice.Length > 0;
        RefreshInfo();
    }

    private void RefreshInfo()
    {
        OutputText = _output?.GetOutput() is { } output
            ? Join(output.DeviceName, KHz(output.SampleRate), Loc.Get("Audio_Channels", output.Channels))
            : Loc.Get("Audio_Unknown");

        SourceText = _output?.GetSource() is { } source
            ? Join(source.Format, KHz(source.SampleRate), Loc.Get("Audio_Channels", source.Channels),
                source.BitDepth is { } depth ? Loc.Get("Audio_BitDepth", depth) : null,
                source.BitrateKbps is { } bitrate ? Loc.Get("Audio_Bitrate", bitrate) : null)
            : Loc.Get("Player_NothingPlaying");
    }

    private static string Join(params string?[] parts) => string.Join(" · ", parts.Where(part => part is not null));

    private static string KHz(int hertz) =>
        Loc.Get("Audio_KHz", (hertz / 1000.0).ToString("0.###", CultureInfo.InvariantCulture));
}

/// <summary>One band of the equaliser.</summary>
public sealed partial class EqualizerBandViewModel(AppSettings settings, int index) : ObservableObject
{
    private EqualizerBand Band => settings.ParametricBands[index];

    /// <summary>Its circle is the one picked on the graph.</summary>
    [ObservableProperty] public partial bool IsSelected { get; set; }

    /// <summary>The position in the list of <see cref="EqualizerFilter"/>; -1 while a combo box is being set up.</summary>
    public int TypeIndex
    {
        get => (int)Band.Type;
        set
        {
            if (value < 0) return;

            // A pass filter starts flat: the Q of a peak would make it ring at the cut-off.
            var type = (EqualizerFilter)value;
            var pass = type is EqualizerFilter.LowPass or EqualizerFilter.HighPass;
            Change(Band with { Type = type, Q = pass && !IsPassBand ? ParametricEq.FlatQ : Band.Q });
        }
    }

    /// <summary>Peaks and shelves have a gain; the other filters do not.</summary>
    public bool HasGain => ParametricEq.HasGain(Band.Type);

    public bool IsPassBand => Band.Type is EqualizerFilter.LowPass or EqualizerFilter.HighPass;

    public bool Enabled
    {
        get => Band.Enabled;
        set => Change(Band with { Enabled = value });
    }

    /// <summary>The position in <see cref="SlopeOptions"/>: 12, 24, 36 and 48 dB per octave.</summary>
    public int SlopeIndex
    {
        get => Band.Slope / 12 - 1;
        set
        {
            if (value >= 0) Change(Band with { Slope = (value + 1) * 12 });
        }
    }

    public IReadOnlyList<string> SlopeOptions { get; } =
        [.. new[] { 12, 24, 36, 48 }.Select(slope => Loc.Get("Audio_BandSlopeValue", slope))];

    // decimal? is what the number box speaks; empty while the user is typing is not a value.
    public decimal? Frequency
    {
        get => (decimal)Band.Frequency;
        set
        {
            if (value is { } frequency) Change(Band with { Frequency = (double)frequency });
        }
    }

    public double Gain
    {
        get => Band.Gain;
        set => Change(Band with { Gain = Math.Round(value, 1) });
    }

    public decimal? Q
    {
        get => (decimal)Band.Q;
        set
        {
            if (value is { } q) Change(Band with { Q = (double)q });
        }
    }

    public string GainText => AudioSettingsViewModel.Decibels(Gain);

    public string TypeName => Name("Audio_BandType");

    public string FrequencyName => Name("Audio_BandFrequency");

    public string GainName => Name("Audio_BandGain");

    public string QName => Name("Audio_BandQ");

    public string EnabledName => Name("Audio_BandEnabled");

    public string SlopeName => Name("Audio_BandSlope");

    public string RemoveName => Loc.Get("Audio_BandRemove", index + 1);

    [RelayCommand]
    private void Remove() => settings.ParametricBands = [.. settings.ParametricBands.Where((_, band) => band != index)];

    public void Refresh() => OnPropertyChanged(string.Empty);

    private void Change(EqualizerBand band)
    {
        if (band == Band) return;

        // A new array, because assigning the property is what saves the file and tells the player.
        EqualizerBand[] bands = [.. settings.ParametricBands];
        bands[index] = band;
        settings.ParametricBands = bands;
    }

    private string Name(string field) => Loc.Get("Audio_BandName", index + 1, Loc.Get(field));
}

/// <summary>One entry of the normalisation list.</summary>
public sealed class NormalizationOption(NormalizationMode mode) : ObservableObject
{
    public NormalizationMode Mode { get; } = mode;

    public string Name => Mode switch
    {
        NormalizationMode.Track => Loc.Get("Audio_NormalizeTrack"),
        NormalizationMode.Album => Loc.Get("Audio_NormalizeAlbum"),
        _ => Loc.Get("Audio_NormalizeOff"),
    };

    public void Refresh() => OnPropertyChanged(nameof(Name));
}