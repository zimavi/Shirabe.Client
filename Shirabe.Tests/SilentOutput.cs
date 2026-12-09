using System.Diagnostics;

using Hibiki.Audio;
using Hibiki.Audio.Backends;

namespace Shirabe.Tests;

// One device, which asks for audio at the rate a real one would and keeps what it is given.
internal sealed class SilentOutput : IAudioOutputBackend
{
    private readonly List<float> _heard = [];
    private AudioFormat _format;

    /// <summary>The loudest sample from <paramref name="from"/> seconds of what was played on.</summary>
    public float Peak(double from)
    {
        lock (_heard)
            return _heard.Skip((int)(from * _format.SampleRate) * _format.Channels).Select(Math.Abs).DefaultIfEmpty().Max();
    }

    public IReadOnlyList<AudioDeviceInfo> GetDevices() => [new("silent", "Silent", true)];

    public IAudioOutputDevice Open(string? deviceId, AudioFormat format, int periodFrames, IAudioRenderer renderer)
    {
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
        public AudioFormat DeviceFormat => format;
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
                while (!_stop && rendered < clock.Elapsed.TotalSeconds * format.SampleRate)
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
