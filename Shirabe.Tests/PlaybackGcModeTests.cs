using System.Runtime;

using Shirabe.Client.Services;

using Xunit;

namespace Shirabe.Tests;

// The latency mode is process-wide: these must not run beside other tests that read or set it.
[Collection("GC latency mode")]
public sealed class PlaybackGcModeTests : IDisposable
{
    private readonly GCLatencyMode _before = GCSettings.LatencyMode;

    public void Dispose() => GCSettings.LatencyMode = _before;

    [Fact]
    public void The_collector_is_sustained_while_playing_and_normal_otherwise()
    {
        var player = new FakeAudioPlayer();
        using var mode = new PlaybackGcMode(player);
        Assert.Equal(GCLatencyMode.Interactive, GCSettings.LatencyMode);

        player.Play();
        Assert.Equal(GCLatencyMode.SustainedLowLatency, GCSettings.LatencyMode);

        player.Pause();
        Assert.Equal(GCLatencyMode.Interactive, GCSettings.LatencyMode);

        player.Play();
        player.Stop(); // a song that ends or is stopped leaves the sustained mode too
        Assert.Equal(GCLatencyMode.Interactive, GCSettings.LatencyMode);
    }

    [Fact]
    public void Disposing_restores_the_normal_mode_and_stops_listening()
    {
        var player = new FakeAudioPlayer();
        var mode = new PlaybackGcMode(player);
        player.Play();

        mode.Dispose();
        Assert.Equal(GCLatencyMode.Interactive, GCSettings.LatencyMode);

        player.Play();
        Assert.Equal(GCLatencyMode.Interactive, GCSettings.LatencyMode);
    }
}
