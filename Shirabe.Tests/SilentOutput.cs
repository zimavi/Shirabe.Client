using System.Diagnostics;

using Hibiki.Audio;
using Hibiki.Audio.Backends;

namespace Shirabe.Tests;

// One device, which asks for audio at the rate a real one would and keeps what it is given.
internal sealed class SilentOutput : IAudioOutputBackend
{
    private readonly List<float> _heard = [];
    private AudioFormat _format;

    /// <summary>What the device runs at when that is not what the engine renders; the audio system would convert.</summary>
    public AudioFormat? DeviceFormat;

    /// <summary>The device stops asking for audio, as one that has been unplugged does.</summary>
    public volatile bool Stalled;

    /// <summary>Opening a device fails, so that a stalled one cannot be replaced.</summary>
    public volatile bool FailOpen;

    /// <summary>How often the first channel crosses zero between <paramref name="from"/> and <paramref name="to"/> seconds.</summary>
    public int ZeroCrossings(double from, double to)
    {
        lock (_heard)
        {
            var channels = _format.Channels;
            var start = (int)(from * _format.SampleRate) * channels;
            var end = Math.Min((int)(to * _format.SampleRate) * channels, _heard.Count);
            var crossings = 0;
            for (var i = start + channels; i < end; i += channels)
                if (_heard[i - channels] < 0 != _heard[i] < 0) crossings++;
            return crossings;
        }
    }

    /// <summary>The loudest sample from <paramref name="from"/> seconds of what was played on.</summary>
    public float Peak(double from)
    {
        lock (_heard)
            return _heard.Skip((int)(from * _format.SampleRate) * _format.Channels).Select(Math.Abs).DefaultIfEmpty().Max();
    }

    public IReadOnlyList<AudioDeviceInfo> GetDevices() => [new("silent", "Silent", true)];

    public IAudioOutputDevice Open(string? deviceId, AudioFormat format, int periodFrames, IAudioRenderer renderer)
    {
        if (FailOpen) throw new AudioBackendException("No device can be opened.");
        _format = format;
        return new Device(this, format, periodFrames, renderer);
    }

    public void Dispose()
    {
    }

    private sealed class Device(SilentOutput owner, AudioFormat format, int periodFrames, IAudioRenderer renderer)
        : IAudioOutputDevice
    {
        private Thread? _thread;
        private volatile bool _stop;

        public string AudioSystem => "None";
        public string Name => "Silent";
        public AudioFormat DeviceFormat => owner.DeviceFormat ?? format;
        public int PeriodFrames => periodFrames;
        public int Periods => 1;
        public int LatencyFrames => periodFrames;

        public event EventHandler<AudioDeviceNotificationEventArgs>? Notified
        {
            add { }
            remove { }
        }

        public AudioOutputStats GetStats() => default;

        public void Start()
        {
            if (_thread is not null) return;
            _stop = false;
            _thread = new Thread(Run) { IsBackground = true };
            _thread.Start();
        }

        public void Stop()
        {
            _stop = true;
            _thread?.Join();
            _thread = null;
        }

        public void Dispose() => Stop();

        private void Run()
        {
            var block = new float[periodFrames * format.Channels];
            var clock = Stopwatch.StartNew();
            long rendered = 0;
            while (!_stop)
            {
                while (!_stop && !owner.Stalled && rendered < clock.Elapsed.TotalSeconds * format.SampleRate)
                {
                    renderer.Render(block);
                    lock (owner._heard) owner._heard.AddRange(block);
                    rendered += periodFrames;
                }

                Thread.Sleep(5);
            }
        }
    }
}