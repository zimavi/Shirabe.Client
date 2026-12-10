using Shirabe.Audio;
using Shirabe.Core.Media;
using Shirabe.Plugins;

using Xunit;

namespace Shirabe.Tests;

/// <summary>The sound effects of plugins in the real engine, on an output with no hardware.</summary>
public sealed class PluginEffectsTests : IDisposable
{
    private readonly string _wav = Path.Combine(Path.GetTempPath(), $"shirabe-{Guid.NewGuid():N}.wav");

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => File.Delete(_wav);

    private sealed class Counting(bool failToPrepare = false) : IDspProcessor
    {
        public int Prepared, Blocks, Resets, Disposed;
        public int BlocksAtLastReset;

        public int LatencyFrames { get; init; }

        public void Prepare(DspFormat format, int maxFrames)
        {
            if (failToPrepare) throw new InvalidOperationException("no");
            Prepared++;
        }

        [RealTimeSafe]
        public void Process(Span<float> interleaved) => Interlocked.Increment(ref Blocks);

        [RealTimeSafe]
        public void Reset()
        {
            Interlocked.Increment(ref Resets);
            BlocksAtLastReset = Volatile.Read(ref Blocks);
        }

        public void Dispose() => Interlocked.Increment(ref Disposed);
    }

    private sealed class Breaking : IDspProcessor
    {
        public volatile bool Break;

        public void Prepare(DspFormat format, int maxFrames) { }

        [RealTimeSafe]
        public void Process(Span<float> interleaved)
        {
            if (Break) throw new InvalidOperationException("went wrong");
        }

        [RealTimeSafe]
        public void Reset() { }

        public void Dispose() { }
    }

    private static PluginEffect Effect(string key, Counting processor, DspStage stage = DspStage.Character) =>
        new(key, key, stage, () => processor);

    private static async Task Until(Func<bool> condition)
    {
        for (var i = 0; i < 200 && !condition(); i++) await Task.Delay(10, Token);
    }

    [Fact]
    public async Task An_effect_is_warmed_up_before_it_is_heard_and_then_hears_the_song()
    {
        using var player = new HibikiAudioPlayer(() => new SilentOutput());
        TestAudio.WriteWav(_wav, 2);
        await player.LoadAsync(new LocalFileSource(_wav), Token);
        var effect = new Counting();

        Assert.Empty(player.SetPluginEffects([Effect("a", effect)]));

        Assert.Equal(1, effect.Prepared);
        Assert.True(effect.BlocksAtLastReset >= 1, "noise went through it before it was reset");
        var warm = effect.Blocks;
        player.Play();
        await Until(() => effect.Blocks > warm + 3);
        Assert.True(effect.Blocks > warm + 3, "the audio thread called it");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_effect_that_is_left_out_is_disposed_and_a_kept_one_is_not_made_again(bool withSong)
    {
        using var player = new HibikiAudioPlayer(() => new SilentOutput());
        if (withSong)
        {
            TestAudio.WriteWav(_wav, 2);
            await player.LoadAsync(new LocalFileSource(_wav), Token);
        }

        var first = new Counting();
        var second = new Counting();
        player.SetPluginEffects([Effect("a", first), Effect("b", second)]);

        player.SetPluginEffects([Effect("a", first)]);

        Assert.Equal(1, first.Prepared);
        Assert.Equal(0, first.Disposed);
        await Until(() => second.Disposed == 1);
        Assert.Equal(1, second.Disposed);

        player.SetPluginEffects([]);
        await Until(() => first.Disposed == 1);
        Assert.Equal(1, first.Disposed);
    }

    [Fact]
    public void An_effect_that_cannot_be_prepared_is_reported_once_and_does_not_stop_the_others()
    {
        using var player = new HibikiAudioPlayer(() => new SilentOutput());
        var broken = new Counting(failToPrepare: true);
        var fine = new Counting();

        var failures = player.SetPluginEffects([Effect("broken", broken), Effect("fine", fine)]);

        Assert.Equal("broken", Assert.Single(failures).Effect.Name);
        Assert.Equal(1, broken.Disposed);
        Assert.Equal(1, fine.Prepared);
        Assert.Empty(player.SetPluginEffects([Effect("broken", broken), Effect("fine", fine)]));
    }

    [Fact]
    public async Task An_effect_that_delays_the_sound_is_taken_off_the_position()
    {
        using var player = new HibikiAudioPlayer(() => new SilentOutput());
        TestAudio.WriteWav(_wav, 3);
        await player.LoadAsync(new LocalFileSource(_wav), Token);
        player.Play();
        await Until(() => player.Position > TimeSpan.FromMilliseconds(500));
        player.Pause();
        var settled = TimeSpan.MinValue;
        await Until(() =>
        {
            var seen = settled;
            settled = player.Position;
            Thread.Sleep(30);
            return seen == settled;
        });
        var before = player.Position;

        // About a tenth of a second at 44.1 or 48 kHz.
        player.SetPluginEffects([Effect("late", new Counting { LatencyFrames = 4800 })]);

        Assert.InRange((before - player.Position).TotalMilliseconds, 85, 115);
    }

    [Fact]
    public async Task An_effect_that_throws_while_playing_is_reported_with_what_it_threw()
    {
        using var player = new HibikiAudioPlayer(() => new SilentOutput());
        TestAudio.WriteWav(_wav, 3);
        await player.LoadAsync(new LocalFileSource(_wav), Token);
        var breaking = new Breaking();
        var failures = new List<PluginEffectFailure>();
        player.PluginEffectFailed += (_, failure) => failures.Add(failure);
        player.SetPluginEffects([new("b", "Breaker", DspStage.Character, () => breaking)]);

        breaking.Break = true;
        player.Play();
        await Until(() => failures.Count > 0);

        var failure = Assert.Single(failures);
        Assert.Equal("Breaker", failure.Effect.Name);
        Assert.Equal("went wrong", failure.Error.Message);
    }
}