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
    private bool _listChanging;

    /// <param name="output">Null: the player cannot say or change where the sound goes.</param>
    public AudioSettingsViewModel(AppSettings settings, IAudioOutput? output = null, PlayerViewModel? player = null)
        : base("Audio_Title", "Audio_Description", "Icon.Settings.Audio")
    {
        Settings = settings;
        _output = output;
        SupportsEffects = player?.SupportsEffects ?? false;
        Bands = Rows();
        Refresh();

        // shortcut: never unsubscribed, fine while the settings pages live as long as the app
        if (player is not null) player.TrackLoaded += (_, _) => RefreshInfo();
        settings.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(AppSettings.EqualizerPreamp)) OnPropertyChanged(nameof(PreampText));
            if (e.PropertyName != nameof(AppSettings.ParametricBands)) return;

            // New rows only when their number changes, so that a field being edited keeps the focus.
            if (Bands.Count != settings.ParametricBands.Length) Bands = Rows();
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
        });
    }

    public AppSettings Settings { get; }

    public bool HasOutput => _output is not null;

    /// <summary>False when the effects add-on is missing: keep pitch, reverb and the equaliser are greyed out.</summary>
    public bool SupportsEffects { get; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(AddBandCommand))]
    public partial IReadOnlyList<EqualizerBandViewModel> Bands { get; set; }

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
    }

    private IReadOnlyList<EqualizerBandViewModel> Rows() =>
        [.. Enumerable.Range(0, Settings.ParametricBands.Length).Select(band => new EqualizerBandViewModel(Settings, band))];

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

    /// <summary>The position in the list of <see cref="EqualizerFilter"/>; -1 while a combo box is being set up.</summary>
    public int TypeIndex
    {
        get => (int)Band.Type;
        set
        {
            if (value >= 0) Change(Band with { Type = (EqualizerFilter)value });
        }
    }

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