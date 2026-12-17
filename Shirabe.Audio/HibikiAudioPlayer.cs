using System.Runtime.CompilerServices;

using Hibiki.Audio;
using Hibiki.Audio.Backends;
using Hibiki.Audio.FFmpeg;
using Hibiki.Audio.Miniaudio;
using Hibiki.Audio.Pipeline;
using Hibiki.Audio.Processors;
using Hibiki.Audio.Stretch;

using Shirabe.Core.Media;
using Shirabe.Core.Playback;

using EqualizerBand = Shirabe.Core.Playback.EqualizerBand;
using HibikiBand = Hibiki.Audio.Processors.EqualizerBand;

namespace Shirabe.Audio;

/// <summary>
/// The player on Hibiki.Audio (FFmpeg, miniaudio, Signalsmith Stretch).
/// </summary>
/// <remarks>
/// The engine's commands are asynchronous but never resume on the caller's context, so the synchronous members here
/// can block the UI thread on them. Any <c>await</c> of ours inside one of those must use <c>ConfigureAwait(false)</c>.
/// </remarks>
public sealed class HibikiAudioPlayer : IAudioPlayer, IAudioOutput, ISoundEffects, IPreloadingPlayer, IAudioDiagnostics,
    IAudioLevels, ICodecSupport
{
    private FFmpegDecoderBackend? _codecs;
    private readonly Func<IAudioOutputBackend>? _output;
    private readonly AudioEngine _engine;
    private readonly ConditionalWeakTable<AudioSource, IMediaSource> _following = [];
    private AudioSource? _current;
    private float _gain = 1;
    private readonly object _effectGate = new();
    private IAudioRegistration? _reverb;
    private IAudioRegistration? _equalizer;
    private IAudioRegistration? _meterTap;
    private readonly BandMeter _meter = new();
    private readonly PluginEffectChain _pluginEffects;
    private ParametricEqualizer? _equalizerProcessor;
    private EqualizerBand[] _bands = [];
    private double _preamp;
    private AudioEngine? _effects;
    private string _device = "";
    private PlaybackState _state = PlaybackState.Stopped;
    private volatile bool _disposed;
    private volatile bool _faulted;

    /// <param name="output">Makes the output backend; the system's devices (miniaudio) by default.</param>
    /// <exception cref="InvalidOperationException">No audio output could be opened.</exception>
    public HibikiAudioPlayer(Func<IAudioOutputBackend>? output = null)
    {
        _output = output;
        _engine = CreateEngine(stretch: true);
        _pluginEffects = new PluginEffectChain(_engine.Pipeline);
        _engine.Advanced += (_, e) =>
        {
            if (!_following.TryGetValue(e.Source, out var media)) return;
            _current = e.Source;
            _gain = e.Source.Gain;
            // Off the engine's thread, as for Ended below.
            ThreadPool.QueueUserWorkItem(_ => Advanced?.Invoke(this, media));
        };
        _engine.StateChanged += (_, e) =>
        {
            // The one change nobody asked for: the output or the decoder gave up. Ending is reported by Ended.
            if (e.Current != AudioEngineState.Faulted) return;
            _faulted = true;
            Transition(PlaybackState.Stopped);
        };
        // The engine queues Error right after the StateChanged to Faulted that it belongs to, so the flag tells the two
        // kinds apart: an error after a fault stopped playback, any other did not.
        _engine.Error += (_, e) =>
        {
            var failed = _faulted;
            _faulted = false;
            if (_disposed) return;
            if (_pluginEffects.Find(e.Exception) is { } effect) PluginEffectFailed?.Invoke(this, new PluginEffectFailure(effect, e.Exception));
            (failed ? Failed : Degraded)?.Invoke(this, e.Exception.Message);
        };
        _engine.DeviceChanged += (_, _) =>
        {
            if (!_disposed) OutputChanged?.Invoke(this, EventArgs.Empty);
        };
        _engine.Ended += (_, _) =>
        {
            // The engine's own thread: handlers load the next song, so they must not hold it up.
            ThreadPool.QueueUserWorkItem(_ =>
            {
                if (_disposed || _engine.State != AudioEngineState.Ended) return;
                Transition(PlaybackState.Stopped);
                Ended?.Invoke(this, EventArgs.Empty);
            });
        };
    }

    public event EventHandler? StateChanged;

    public event EventHandler? Ended;

    public event EventHandler? OutputChanged;

    public event EventHandler<string>? Failed;

    public event EventHandler<string>? Degraded;

    public event EventHandler<IMediaSource>? Advanced;

    public PlaybackState State => _state;

    public TimeSpan Position => _disposed ? TimeSpan.Zero : _engine.Position;

    public TimeSpan? Duration => _disposed ? null : _engine.Duration;

    public float Volume
    {
        get => _engine.Volume;
        set => _engine.Volume = Math.Clamp(value, 0f, 1f);
    }

    public double Speed
    {
        get => _engine.Speed;
        set => _engine.Speed = Math.Clamp(value, 0.5, 2.0);
    }

    public bool KeepPitch
    {
        get => _engine.KeepPitch;
        set => _engine.KeepPitch = value;
    }

    public double PitchShift
    {
        get => _engine.PitchShift;
        set => _engine.PitchShift = Math.Clamp(value, -12, 12);
    }

    public bool Reverb
    {
        get => _reverb is not null;
        set
        {
            if (value == Reverb || _disposed) return;
            if (value)
            {
                // Loud songs get quieter rather than clip. Hibiki scales Wet by 3, so a third here is a wet level of 1.
                _reverb = _engine.Pipeline.Register(AudioPipelineStage.Spatial,
                    new ReverbProcessor { RoomSize = 0.8f, Damping = 0.45f, Wet = 1f / 3, Dry = 0.4f, Width = 1f });
            }
            else
            {
                _reverb!.Dispose();
                _reverb = null;
            }
        }
    }

    /// <summary>A sound effect of a plugin threw, and the engine no longer calls it. Raised off the UI thread.</summary>
    public event EventHandler<PluginEffectFailure>? PluginEffectFailed;

    /// <summary>Makes the sound effects of plugins the ones given, in the order given within each stage.</summary>
    /// <returns>The effects that could not be added.</returns>
    public IReadOnlyList<(PluginEffect Effect, Exception Error)> SetPluginEffects(IReadOnlyList<PluginEffect> effects) =>
        _disposed ? [] : _pluginEffects.Set(effects);

    public IReadOnlyList<EqualizerBand> Equalizer
    {
        get => _bands;
        set
        {
            _bands = ParametricEq.Fit(value);
            ApplyEqualizer();
        }
    }

    public double EqualizerPreamp
    {
        get => _preamp;
        set
        {
            _preamp = Math.Clamp(value, -ParametricEq.MaxPreamp, ParametricEq.MaxPreamp);
            ApplyEqualizer();
        }
    }

    // Each source has its own, applied as it is decoded, so that a cross-fade keeps both songs at their own level.
    public float Gain
    {
        get => _gain;
        set
        {
            _gain = Math.Max(0f, value);
            if (_current is not { } source || source.Gain == _gain) return;
            source.Gain = _gain;
            // What is buffered has the old gain: before playback starts, decode it again.
            if (HasMedia && _state != PlaybackState.Playing) Try(() => _engine.SeekAsync(_engine.Position));
        }
    }

    public async Task LoadAsync(IMediaSource source, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        Release();

        var stream = await source.OpenReadAsync(cancellationToken).ConfigureAwait(false);
        var opening = AudioSource.FromStream(stream);
        opening.Gain = _gain;
        try
        {
            // The engine owns the stream from here: it disposes it when it closes the source or cannot open it.
            await _engine.OpenAsync(opening, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is AudioBackendException or IOException)
        {
            // What callers expect for a file that cannot be played.
            throw new InvalidOperationException(ex.Message, ex);
        }

        _current = opening;
        Transition(PlaybackState.Paused);
    }

    public async Task SetNextAsync(IMediaSource? source, TimeSpan crossfade = default, float gain = 1,
        CancellationToken cancellationToken = default)
    {
        if (!HasMedia) return;

        AudioSource? next = null;
        if (source is not null)
        {
            next = AudioSource.FromStream(await source.OpenReadAsync(cancellationToken).ConfigureAwait(false));
            next.Gain = Math.Max(0f, gain);
            _following.Add(next, source);
        }

        try
        {
            await _engine.SetNextAsync(next, crossfade, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is AudioBackendException or InvalidOperationException)
        {
            // Taking back never fails: an engine that has faulted or closed meanwhile has nothing lined up.
            if (source is not null) throw new InvalidOperationException(ex.Message, ex);
        }
    }

    public void Release()
    {
        if (_disposed) return;
        Run(() => _engine.CloseAsync());
        Transition(PlaybackState.Stopped);
    }

    public void Play()
    {
        if (!HasMedia) return;
        // After Stop the engine is at the start already, and after the end it rewinds itself.
        if (Try(() => _engine.PlayAsync())) Transition(PlaybackState.Playing);
    }

    public void Pause()
    {
        if (!HasMedia || _state != PlaybackState.Playing) return;
        if (Try(() => _engine.PauseAsync())) Transition(PlaybackState.Paused);
    }

    public void Stop()
    {
        if (!HasMedia) return;
        if (Try(() => _engine.StopAsync())) Transition(PlaybackState.Stopped);
    }

    public void Seek(TimeSpan position)
    {
        if (!HasMedia) return;
        Try(() => _engine.SeekAsync(position < TimeSpan.Zero ? TimeSpan.Zero : position));
    }

    // Real devices only; Shirabe offers the system default itself, under the id "".
    public IReadOnlyList<OutputDevice> GetDevices() =>
        _disposed ? [] : [.. _engine.GetDevices().Select(d => new OutputDevice(d.Id, d.Name))];

    public bool UseDevice(string id)
    {
        if (_disposed) return false;

        // An id saved by the other engine, or of a device that is not there, falls back to the default.
        var known = id.Length == 0 || _engine.GetDevices().Any(d => d.Id == id);
        var usable = known && Try(() => _engine.SetDeviceAsync(id));
        if (!usable) Try(() => _engine.SetDeviceAsync(null));

        lock (_effectGate)
        {
            _device = usable ? id : "";
            if (_effects is { } effects) Try(() => effects.SetDeviceAsync(_device));
        }

        return usable;
    }

    // The device's own format: the audio system converts the engine's to it.
    public OutputInfo? GetOutput() =>
        !_disposed && _engine.CurrentDevice is { } device && _engine.DeviceFormat is { } format
            ? new OutputInfo(device.Name, format.SampleRate, format.Channels)
            : null;

    public SourceInfo? GetSource() =>
        !_disposed && _engine.SourceInfo is { } info
            ? new SourceInfo(FormatName(info.Codec), info.SampleRate, info.Channels, info.BitsPerSample,
                info.BitRate is { } rate ? (int)Math.Round(rate / 1000.0) : null)
            : null;

    public PlaybackDiagnostics? GetDiagnostics()
    {
        if (_disposed) return null;
        var seen = _engine.GetDiagnostics();
        return new PlaybackDiagnostics(seen.Underruns, seen.LateCallbacks, seen.LongestCallbackGap,
            seen.LongestCallback, seen.Buffered);
    }

    public bool Metering
    {
        get => _meterTap is not null;
        set
        {
            if (value == Metering || _disposed) return;
            if (!value)
            {
                _meterTap!.Dispose();
                _meterTap = null;
                return;
            }

            // Run once here, so that the audio thread does not have to compile it.
            Measure(new float[2], new AudioProcessingContext(48000, 2, 1, 0, 0, AudioPipelineStage.PostProcessing, false));
            _meter.Take();
            // Last, to hear what the equalizer and the effects made of it; the volume comes after the pipeline.
            _meterTap = _engine.Pipeline.RegisterTap(AudioPipelineStage.PostProcessing, Measure,
                AudioProcessingPriority.Last);
        }
    }

    // shortcut: the tap runs ahead of the speakers by the output's delay (tens of ms); if what moves to it looks early,
    // line the levels up with Position by the context's FramePosition.
    public AudioLevels TakeLevels() => _meter.Take();

    private void Measure(ReadOnlySpan<float> samples, in AudioProcessingContext context) =>
        _meter.Add(samples, context.Channels, context.SampleRate);

    public void PlayEffect(byte[] wav)
    {
        lock (_effectGate)
        {
            if (_disposed) return;
            try
            {
                // A second engine, so that the loaded song and its effects are left alone. Made when first needed.
                if (_effects is null)
                {
                    _effects = CreateEngine(stretch: false);
                    if (_device.Length > 0) Try(() => _effects.SetDeviceAsync(_device));
                }

                var effects = _effects;
                effects.Volume = Volume;
                Run(async () =>
                {
                    await effects.OpenAsync(AudioSource.FromStream(new MemoryStream(wav, writable: false)))
                        .ConfigureAwait(false);
                    await effects.PlayAsync().ConfigureAwait(false);
                });
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or NotSupportedException
                                           or AudioBackendException)
            {
                // A missing click is not worth an error.
            }
        }
    }

    public void Dispose()
    {
        lock (_effectGate)
        {
            if (_disposed) return;
            _disposed = true;
        }

        Run(async () =>
        {
            await _engine.DisposeAsync().ConfigureAwait(false);
            if (_effects is not null) await _effects.DisposeAsync().ConfigureAwait(false);
        });
        _state = PlaybackState.Stopped;
    }

    private void ApplyEqualizer()
    {
        if (_disposed) return;

        if (_preamp == 0 && _bands.All(band => band.DoesNothing()))
        {
            _equalizer?.Dispose();
            _equalizer = null;
            _equalizerProcessor = null;
            return;
        }

        // AutoPreamp, on by default, lowers the whole signal by the highest point of the bands, so boosting never clips.
        HibikiBand[] bands =
        [
            .. _bands.Select(band => new HibikiBand(band.Type switch
            {
                EqualizerFilter.LowShelf => EqualizerFilterType.LowShelf,
                EqualizerFilter.HighShelf => EqualizerFilterType.HighShelf,
                EqualizerFilter.LowPass => EqualizerFilterType.LowPass,
                EqualizerFilter.HighPass => EqualizerFilterType.HighPass,
                EqualizerFilter.Notch => EqualizerFilterType.Notch,
                _ => EqualizerFilterType.Peak,
            }, band.Frequency, band.Gain, band.Q, band.Slope, band.Enabled))
        ];
        if (_equalizerProcessor is { } existing)
        {
            existing.Bands = bands;
            existing.PreampDb = _preamp;
            return;
        }

        _equalizerProcessor = new ParametricEqualizer { Bands = bands, PreampDb = _preamp };
        _equalizer = _engine.Pipeline.Register(AudioPipelineStage.Character, _equalizerProcessor);
    }

    public CodecSupport Supports(string codec) =>
        (_codecs ??= FFmpegDecoderBackend.Create()).CanDecode(codec) ? CodecSupport.Bundled : CodecSupport.None;

    private bool HasMedia => !_disposed && _engine.SourceInfo is not null;

    private AudioEngine CreateEngine(bool stretch)
    {
        try
        {
            var builder = new AudioEngineBuilder();
            if (_output is null) builder.UseMiniaudio();
            else builder.UseOutput(_output(), deviceId: null);
            builder.UseFFmpeg();
            if (stretch) builder.UseStretch();
            return builder.Build();
        }
        catch (AudioBackendException ex)
        {
            throw new InvalidOperationException(ex.Message, ex);
        }
    }

    private static void Run(Func<Task> command) => command().GetAwaiter().GetResult();

    // A device that cannot be started, or an engine that has faulted meanwhile: the command does nothing.
    private static bool Try(Func<Task> command)
    {
        try
        {
            Run(command);
            return true;
        }
        catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException or AudioBackendException)
        {
            return false;
        }
    }

    private void Transition(PlaybackState state)
    {
        if (_state == state) return;
        _state = state;
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    // FFmpeg's codec names, as shown to the user.
    private static string FormatName(string codec) => codec switch
    {
        "vorbis" => "Ogg Vorbis",
        _ when codec.StartsWith("pcm_s", StringComparison.Ordinal) && codec.EndsWith("be", StringComparison.Ordinal) => "AIFF",
        _ when codec.StartsWith("pcm_", StringComparison.Ordinal) => "WAV",
        "opus" => "Opus",
        _ => codec.ToUpperInvariant(),
    };
}