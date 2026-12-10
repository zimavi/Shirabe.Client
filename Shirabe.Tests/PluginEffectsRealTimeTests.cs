using System.Runtime;
using System.Runtime.CompilerServices;

using Shirabe.Audio;
using Shirabe.Core.Media;
using Shirabe.Plugins;

using Xunit;

namespace Shirabe.Tests;

/// <summary>
/// What a plugin's effect does to the audio thread when it joins the chain while a song plays: two probes, one before
/// and one after the effect, compare what the audio thread compiled and allocated in between.
/// </summary>
public sealed class PluginEffectsRealTimeTests : IDisposable
{
    private const int Swaps = 12;

    private readonly string _wav = Path.Combine(Path.GetTempPath(), $"shirabe-{Guid.NewGuid():N}.wav");

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => File.Delete(_wav);

    private sealed class Meter
    {
        public long Jit, Allocated, WorstJit, WorstAllocated, Blocks;
        public volatile bool Armed;
    }

    private sealed class Probe(Meter meter, bool start) : IDspProcessor
    {
        public void Prepare(DspFormat format, int maxFrames) { }

        [RealTimeSafe]
        public void Process(Span<float> interleaved)
        {
            if (start)
            {
                meter.Jit = JitInfo.GetCompiledMethodCount(currentThread: true);
                meter.Allocated = GC.GetAllocatedBytesForCurrentThread();
                return;
            }

            // The same code before and after arming, so that the probe itself is compiled by then.
            var jit = JitInfo.GetCompiledMethodCount(currentThread: true) - meter.Jit;
            var allocated = GC.GetAllocatedBytesForCurrentThread() - meter.Allocated;
            var armed = meter.Armed;
            if (armed && jit > meter.WorstJit) meter.WorstJit = jit;
            if (armed && allocated > meter.WorstAllocated) meter.WorstAllocated = allocated;
            if (armed) Interlocked.Increment(ref meter.Blocks);
        }

        [RealTimeSafe]
        public void Reset() { }

        public void Dispose() { }
    }

    // A one-pole filter that calls a helper, so that the callee has to be compiled too.
    private sealed class Plain : IDspProcessor
    {
        private float _state;

        public void Prepare(DspFormat format, int maxFrames) { }

        [RealTimeSafe]
        public void Process(Span<float> interleaved)
        {
            for (var i = 0; i < interleaved.Length; i++) interleaved[i] = Step(interleaved[i], ref _state);
        }

        [RealTimeSafe]
        private static float Step(float input, ref float state)
        {
            state += 0.2f * (input - state);
            // Only reached by a signal: the silent block of the engine's own warm-up never calls it.
            return input != 0 ? Limit(state) : state;
        }

        [RealTimeSafe]
        private static float Limit(float value) => MathF.Abs(value) > 4 ? 0 : value;

        [RealTimeSafe]
        public void Reset() => _state = 0;

        public void Dispose() { }
    }

    private sealed class Noop : IDspProcessor
    {
        public void Prepare(DspFormat format, int maxFrames) { }
        [RealTimeSafe] public void Process(Span<float> interleaved) { }
        [RealTimeSafe] public void Reset() { }
        public void Dispose() { }
    }

    private sealed class Aggressive : IDspProcessor
    {
        private float _state;

        public void Prepare(DspFormat format, int maxFrames) { }

        [RealTimeSafe, MethodImpl(MethodImplOptions.AggressiveOptimization)]
        public void Process(Span<float> interleaved)
        {
            for (var i = 0; i < interleaved.Length; i++)
            {
                _state += 0.2f * (interleaved[i] - _state);
                interleaved[i] = _state;
            }
        }

        [RealTimeSafe]
        public void Reset() => _state = 0;

        public void Dispose() { }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_effect_that_joins_the_chain_does_not_make_the_audio_thread_compile_or_allocate(bool aggressive)
    {
        using var player = new HibikiAudioPlayer(() => new SilentOutput());
        TestAudio.WriteWav(_wav, 60);
        await player.LoadAsync(new LocalFileSource(_wav), Token);
        var meter = new Meter();
        PluginEffect start = new("start", "start", DspStage.Input, () => new Probe(meter, true));
        PluginEffect end = new("end", "end", DspStage.PostProcessing, () => new Probe(meter, false));
        Assert.Empty(player.SetPluginEffects([start, end]));
        player.Play();
        await Until(() => player.Position > TimeSpan.FromMilliseconds(300));
        // Hibiki's own code for bringing an entry in and out is compiled by the first few swaps; it is not the plugin's.
        for (var i = 0; i < 8; i++)
        {
            Assert.Empty(player.SetPluginEffects([start, end, new("warm" + i, "warm", DspStage.Character, () => new Noop())]));
            await Task.Delay(100, Token);
        }

        meter.Armed = true;

        var perSwap = new List<long>();
        for (var i = 0; i < Swaps; i++)
        {
            meter.WorstJit = 0;
            PluginEffect effect = new("effect" + i, "effect", DspStage.Character,
                () => aggressive ? new Aggressive() : new Plain());
            Assert.Empty(player.SetPluginEffects([start, end, effect]));
            var seen = Volatile.Read(ref meter.Blocks);
            await Until(() => Volatile.Read(ref meter.Blocks) >= seen + 20);
            perSwap.Add(meter.WorstJit);
        }
        Assert.Equal(new long[Swaps], perSwap);

        Assert.True(meter.Blocks > Swaps * 20, "the audio thread kept running");
        Assert.Equal((0L, 0L), (meter.WorstJit, meter.WorstAllocated));
    }

    private static async Task Until(Func<bool> condition)
    {
        for (var i = 0; i < 300 && !condition(); i++) await Task.Delay(10, Token);
    }
}