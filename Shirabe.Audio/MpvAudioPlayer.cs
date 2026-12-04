using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;

using Shirabe.Audio.Mpv;
using Shirabe.Core.Media;
using Shirabe.Core.Playback;

namespace Shirabe.Audio;

/// <summary>
/// <see cref="IAudioPlayer"/> on top of libmpv. Experimental, see docs/libmpv-spike.md.
/// </summary>
public sealed class MpvAudioPlayer : IAudioPlayer, IAudioOutput, ISoundEffects
{
    private const string DefaultDevice = "auto";

    private readonly object _gate = new();
    private readonly SemaphoreSlim _loading = new(1, 1);
    private readonly string? _audioOutput;
    private readonly MpvCore _mpv;
    private MpvCore? _effects; // an instance of its own, so that a sound leaves the loaded media alone
    private long _effectStream;
    private long _stream; // the loaded or loading source; 0 is none
    private long _kept; // the source a load is replacing, still open in case the new one fails
    private long _entry; // libmpv's playlist entry of that source
    private bool _entryStarted;
    private TaskCompletionSource<bool>? _pending;
    private bool _loaded;
    private double? _seekTarget; // answers for the position until libmpv has got there
    private PlaybackState _state;
    private bool _disposed;
    private float _volume = 1f;
    private float _gain = 1f;
    private double _speed = 1;
    private bool _keepPitch;
    private bool _reverb;
    private double[] _equalizer = [];

    /// <param name="audioOutput">libmpv's "ao" option; null picks the system's. Tests use "null", which plays in real
    /// time without a sound.</param>
    /// <param name="options">Further libmpv options, for tests.</param>
    public MpvAudioPlayer(string? audioOutput = null, IReadOnlyDictionary<string, string>? options = null)
    {
        _audioOutput = audioOutput;
        var all = Options(audioOutput);
        all["keep-open"] = "yes"; // the finished song stays loaded, so it can be sought in and played again
        all["pause"] = "yes";
        foreach (var (name, value) in options ?? new Dictionary<string, string>()) all[name] = value;

        _mpv = new MpvCore(all, OnEvent);
        _mpv.Observe("eof-reached");
        _mpv.Set("audio-pitch-correction", _keepPitch); // libmpv's own default is on
    }

    public event EventHandler? StateChanged;

    public event EventHandler? Ended;

    public PlaybackState State
    {
        get
        {
            lock (_gate) return _state;
        }
    }

    public TimeSpan Position
    {
        get
        {
            lock (_gate)
            {
                if (!_loaded) return TimeSpan.Zero;
                return TimeSpan.FromSeconds(Math.Max(0, _seekTarget ?? _mpv.GetDouble("time-pos") ?? 0));
            }
        }
    }

    public TimeSpan? Duration
    {
        get
        {
            lock (_gate)
                return _loaded && _mpv.GetDouble("duration") is { } seconds ? TimeSpan.FromSeconds(seconds) : null;
        }
    }

    public float Volume
    {
        get => _volume;
        set
        {
            lock (_gate)
            {
                _volume = Math.Clamp(value, 0f, 1f);
                ApplyVolume();
            }
        }
    }

    public float Gain
    {
        get => _gain;
        set
        {
            lock (_gate)
            {
                _gain = Math.Max(0f, value);
                ApplyVolume();
            }
        }
    }

    public double Speed
    {
        get => _speed;
        set
        {
            lock (_gate)
            {
                _speed = Math.Clamp(value, 0.5, 2);
                if (!_disposed) _mpv.Set("speed", _speed);
            }
        }
    }

    public bool SupportsEffects => true;

    public bool KeepPitch
    {
        get => _keepPitch;
        set
        {
            lock (_gate)
            {
                if (_keepPitch == value) return;
                _keepPitch = value;
                if (_disposed) return;
                var position = Position;
                _mpv.Set("audio-pitch-correction", value);
                // The filters are made again and what they held is lost: go back to the place.
                if (_loaded) SeekTo(position.TotalSeconds);
            }
        }
    }

    // shortcut: remembered but not heard, FFmpeg has no Freeverb; decide on a reverb if libmpv is adopted
    public bool Reverb
    {
        get => _reverb;
        set => _reverb = value;
    }

    public IReadOnlyList<double> Equalizer
    {
        get => _equalizer;
        set
        {
            lock (_gate)
            {
                _equalizer = [.. value.Take(EqualizerBands.Frequencies.Count)];
                ApplyEqualizer();
                ApplyVolume();
            }
        }
    }

    public async Task LoadAsync(IMediaSource source, CancellationToken cancellationToken = default)
    {
        var stream = await source.OpenReadAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await _loading.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            await stream.DisposeAsync().ConfigureAwait(false);
            throw;
        }

        try
        {
            Task<bool> opening;
            TimeSpan position;
            PlaybackState before;
            lock (_gate)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                (position, before) = (Position, _state);
                var replaced = _loaded ? _stream : 0;
                Unload();
                if (replaced == 0) _mpv.Remove(_stream);
                _kept = replaced;
                opening = Open(_mpv.Add(stream));
            }

            var loaded = false;
            try
            {
                loaded = await opening.WaitAsync(cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                if (!loaded) await GoBackAsync(position, before).ConfigureAwait(false);
            }

            if (!loaded) throw new InvalidOperationException("libmpv cannot play this media.");

            lock (_gate)
            {
                _mpv.Remove(_kept);
                _kept = 0;
            }

            Transition(PlaybackState.Paused);
        }
        finally
        {
            _loading.Release();
        }
    }

    public void Release()
    {
        lock (_gate) FreeCurrent();
        Transition(PlaybackState.Stopped);
    }

    public void Play()
    {
        lock (_gate)
        {
            if (!_loaded) return;
            // After the end or a stop, playing starts from the beginning.
            if (_state == PlaybackState.Stopped) SeekTo(0);
            _mpv.Set("pause", false);
        }

        Transition(PlaybackState.Playing);
        lock (_gate) RaiseEnded(_stream); // sought to the very end while paused
    }

    public void Pause()
    {
        lock (_gate)
        {
            if (!_loaded || _state != PlaybackState.Playing) return;
            _mpv.Set("pause", true);
        }

        Transition(PlaybackState.Paused);
    }

    public void Stop()
    {
        lock (_gate)
        {
            if (!_loaded) return;
            _mpv.Set("pause", true);
            SeekTo(0);
        }

        Transition(PlaybackState.Stopped);
    }

    public void Seek(TimeSpan position)
    {
        lock (_gate)
        {
            if (!_loaded) return;
            var seconds = Math.Max(0, position.TotalSeconds);
            if (_mpv.GetDouble("duration") is { } duration) seconds = Math.Min(seconds, duration);
            SeekTo(seconds);
        }
    }

    public IReadOnlyList<OutputDevice> GetDevices()
    {
        lock (_gate)
            return _disposed ? [] : [.. Devices().Where(device => device.Id != DefaultDevice)];
    }

    public bool UseDevice(string id)
    {
        lock (_gate)
        {
            if (_disposed) return false;
            var found = id.Length == 0 || Devices().Any(device => device.Id == id);
            _mpv.Set("audio-device", found && id.Length > 0 ? id : DefaultDevice);
            return found;
        }
    }

    // Unlike BASS, libmpv only has an output while something is loaded.
    public OutputInfo? GetOutput()
    {
        lock (_gate)
        {
            if (_disposed || _mpv.GetDouble("audio-out-params/samplerate") is not { } rate) return null;
            var id = _mpv.GetString("audio-device") ?? DefaultDevice;
            var name = Devices().FirstOrDefault(device => device.Id == id)?.Name ?? id;
            return new OutputInfo(name, (int)rate, (int)(_mpv.GetDouble("audio-out-params/channel-count") ?? 0));
        }
    }

    public SourceInfo? GetSource()
    {
        lock (_gate)
        {
            if (!_loaded) return null;
            var codec = _mpv.GetString("current-tracks/audio/codec") ?? "";
            var container = _mpv.GetString("file-format") ?? "";
            var format = codec switch
            {
                "mp1" => "MP1",
                "mp2" => "MP2",
                "mp3" => "MP3",
                "vorbis" => "Ogg Vorbis",
                "flac" => "FLAC",
                "alac" => "ALAC",
                "aac" => "AAC",
                "opus" => "Opus",
                _ when codec.StartsWith("pcm_") => container == "aiff" ? "AIFF" : "WAV",
                _ => null,
            };
            var bitrate = _mpv.GetDouble("audio-bitrate") is > 0 and var bits ? (int?)Math.Round(bits / 1000) : null;
            return new SourceInfo(format, (int)(_mpv.GetDouble("audio-params/samplerate") ?? 0),
                (int)(_mpv.GetDouble("audio-params/channel-count") ?? 0),
                BitDepth(codec, _mpv.GetString("audio-params/format")), bitrate);
        }
    }

    // shortcut: a new sound cuts off the one before it, a pool of instances if that is ever heard
    public void PlayEffect(byte[] wav)
    {
        lock (_gate)
        {
            if (_disposed) return;
            try
            {
                _effects ??= new MpvCore(Options(_audioOutput));
            }
            catch (InvalidOperationException)
            {
                return;
            }

            _effects.Set("audio-device", _mpv.GetString("audio-device") ?? DefaultDevice);
            _effects.Set("volume", MpvVolume(_volume));
            _effects.Command("stop");
            _effects.Remove(_effectStream);
            _effectStream = _effects.Add(new MemoryStream(wav, false));
            _effects.Command($"loadfile {MpvCore.Url(_effectStream)}");
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            FreeCurrent();
            _disposed = true;
        }

        // Outside the lock: ending the event thread waits for it, and it may be waiting for the lock.
        _effects?.Dispose();
        _mpv.Dispose();
    }

    private static Dictionary<string, string> Options(string? audioOutput)
    {
        var options = new Dictionary<string, string>
        {
            ["config"] = "no",
            ["terminal"] = "no",
            ["load-scripts"] = "no",
            ["ytdl"] = "no",
            ["idle"] = "yes",
            ["vid"] = "no",
            // The default ("weak") reports the end a quarter second before it is heard, and stalls every call into
            // libmpv meanwhile. shortcut: gapless playback will have to revisit this.
            ["gapless-audio"] = "no",
            ["audio-display"] = "no",
            // A speed change is heard only once the buffer has played out: about 0.2 s here, 0.3 s with the default.
            // Smaller is quicker still (0.05: 0.1 s) but leaves less room before a dropout on a busy machine.
            ["audio-buffer"] = "0.1",
            // A "song" that is really a playlist must not make the player open other files or addresses.
            ["access-references"] = "no",
            ["audio-client-name"] = "Shirabe",
            ["audio-format"] = "float", // so that gain above 1 is not clipped before the volume is applied
            ["volume-max"] = "1000",
        };
        if (audioOutput is not null) options["ao"] = audioOutput;
        return options;
    }

    // libmpv's volume is a percentage on a cubic curve; ours is a factor on the samples.
    private static double MpvVolume(double factor) => 100 * Math.Cbrt(factor);

    // Boosting a band turns everything down by the largest boost, so that the equaliser does not clip.
    // shortcut: neighbouring boosted bands add up to a little more than the largest one, a limiter if that is ever heard
    private void ApplyVolume()
    {
        if (_disposed) return;
        var headroom = Math.Pow(10, -Math.Max(0, _equalizer.DefaultIfEmpty().Max()) / 20);
        _mpv.Set("volume", MpvVolume(_volume * _gain * headroom));
    }

    // Caller holds _gate. Stays for the files loaded afterwards, so it is in place from their first sample.
    private void ApplyEqualizer()
    {
        if (_disposed) return;
        var bands = _equalizer
            .Select((gain, band) => (Frequency: EqualizerBands.Frequencies[band],
                Gain: Math.Clamp(gain, -EqualizerBands.MaxGain, EqualizerBands.MaxGain)))
            .Where(band => band.Gain != 0)
            .Select(band => string.Create(CultureInfo.InvariantCulture,
                $"equalizer=f={band.Frequency}:t=o:w=1:g={band.Gain}"))
            .ToList();
        // FFmpeg refuses a band above half the sample rate: a file below 44.1 kHz is resampled up to it first.
        _mpv.Set("af", bands.Count == 0
            ? ""
            : $"lavfi=[aformat=sample_rates=44100|48000|88200|96000|176400|192000,{string.Join(',', bands)}]");
    }

    private static int? BitDepth(string codec, string? sampleFormat)
    {
        // "pcm_s24le" says it itself; the decoder would hand 24 bits over as 32.
        if (codec.StartsWith("pcm_"))
        {
            var digits = new string([.. codec.Skip(5).TakeWhile(char.IsAsciiDigit)]);
            return int.TryParse(digits, out var depth) ? depth : null;
        }

        // Lossy formats have no depth of their own, and 32-bit samples may hold 24.
        return codec is "flac" or "alac" && sampleFormat is "s16" or "s16p" ? 16 : null;
    }

    // Caller holds _gate.
    private IEnumerable<OutputDevice> Devices()
    {
        if (_mpv.GetString("audio-device-list") is not { } json) return [];
        using var list = JsonDocument.Parse(json);
        return
        [
            .. list.RootElement.EnumerateArray().Select(device => new OutputDevice(
                device.GetProperty("name").GetString()!, device.GetProperty("description").GetString()!)),
        ];
    }

    // Caller holds _gate.
    private void SeekTo(double seconds)
    {
        _seekTarget = seconds;
        if (!_mpv.Command(string.Create(CultureInfo.InvariantCulture, $"seek {seconds} absolute+exact")))
            _seekTarget = null;
    }

    // Caller holds _gate. Starts loading; the task says whether it worked.
    private Task<bool> Open(long stream)
    {
        var pending = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _stream = stream;
        _pending = pending;
        _mpv.Set("pause", true);
        if (!_mpv.Command($"loadfile {MpvCore.Url(stream)}")) pending.TrySetResult(false);
        _entry = (long)(_mpv.GetDouble("playlist/0/id") ?? 0);
        return pending.Task;
    }

    // libmpv gives up the old file to try a new one, so after a failure the old one is opened again where it was.
    private async Task GoBackAsync(TimeSpan position, PlaybackState before)
    {
        Task<bool>? opening = null;
        lock (_gate)
            if (_kept != 0) // not released meanwhile
            {
                Unload();
                _mpv.Remove(_stream);
                var kept = _kept;
                _kept = 0;
                opening = Open(kept);
            }

        if (opening is not null && await opening.ConfigureAwait(false))
        {
            lock (_gate)
            {
                SeekTo(position.TotalSeconds);
                _mpv.Set("pause", before != PlaybackState.Playing);
            }

            return;
        }

        lock (_gate) FreeCurrent();
        Transition(PlaybackState.Stopped);
    }

    // Caller holds _gate. libmpv lets go of what it plays; the streams stay open.
    private void Unload()
    {
        _pending?.TrySetResult(false);
        _pending = null;
        _loaded = false;
        _entry = 0;
        _entryStarted = false;
        _seekTarget = null;
        if (_stream != 0) _mpv.Command("stop");
    }

    // Caller holds _gate. The files are closed when this returns.
    private void FreeCurrent()
    {
        Unload();
        _mpv.Remove(_stream);
        _mpv.Remove(_kept);
        _stream = _kept = 0;
    }

    // Runs on libmpv's event thread.
    private void OnEvent(LibMpv.Event next)
    {
        lock (_gate)
        {
            if (_disposed) return;
            switch (next.Id)
            {
                case LibMpv.EventStartFile:
                    if (Marshal.ReadInt64(next.Data) == _entry) _entryStarted = true;
                    break;

                case LibMpv.EventEndFile:
                    // With keep-open a file that plays does not end, so this is one that could not be played.
                    if (Marshal.PtrToStructure<LibMpv.EndFile>(next.Data).EntryId == _entry)
                        _pending?.TrySetResult(false);
                    break;

                case LibMpv.EventPlaybackRestart:
                    _seekTarget = null;
                    if (_entryStarted && _pending is { } pending)
                    {
                        _loaded = true;
                        _pending = null;
                        pending.TrySetResult(true);
                    }

                    RaiseEnded(_stream); // a seek to the very end
                    break;

                case LibMpv.EventPropertyChange:
                    var property = Marshal.PtrToStructure<LibMpv.Property>(next.Data);
                    if (property.Format == LibMpv.FormatFlag && Marshal.ReadInt32(property.Data) != 0)
                        RaiseEnded(_stream);
                    break;
            }
        }
    }

    // Raises Ended if the stream is playing and has reached its end; safe to call when in doubt. Handlers load the
    // next song, which waits for events, so they never run on the event thread.
    private void RaiseEnded(long stream) =>
        ThreadPool.UnsafeQueueUserWorkItem(_ =>
        {
            lock (_gate)
            {
                // While a seek is on its way, "eof-reached" still tells of the place it left.
                if (_disposed || !_loaded || stream != _stream || _state != PlaybackState.Playing ||
                    _seekTarget is not null || _mpv.GetString("eof-reached") != "yes")
                    return;
                _state = PlaybackState.Stopped;
            }

            StateChanged?.Invoke(this, EventArgs.Empty);
            Ended?.Invoke(this, EventArgs.Empty);
        }, null);

    private void Transition(PlaybackState next)
    {
        lock (_gate)
        {
            if (_state == next) return;
            _state = next;
        }

        StateChanged?.Invoke(this, EventArgs.Empty);
    }
}