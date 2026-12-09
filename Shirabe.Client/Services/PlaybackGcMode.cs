using System.Runtime;

using Shirabe.Core.Playback;

namespace Shirabe.Client.Services;

/// <summary>
/// Asks the garbage collector to avoid blocking full collections while a song is playing, and goes back to the normal
/// mode otherwise. The mode is process-wide, so it covers the UI as well: a blocking gen2 collection there would stall
/// the audio just as well as one on the audio thread.
/// </summary>
public sealed class PlaybackGcMode : IDisposable
{
    private readonly IAudioPlayer _player;

    public PlaybackGcMode(IAudioPlayer player)
    {
        _player = player;
        _player.StateChanged += OnStateChanged;
        Apply();
    }

    public void Dispose()
    {
        _player.StateChanged -= OnStateChanged;
        GCSettings.LatencyMode = GCLatencyMode.Interactive;
    }

    private void OnStateChanged(object? sender, EventArgs e) => Apply();

    // Can be called from any thread; setting the mode is thread-safe. It is a request: the runtime may refuse it, e.g. with
    // concurrent GC turned off, and then the mode simply stays as it was.
    private void Apply() =>
        GCSettings.LatencyMode = _player.State == PlaybackState.Playing
            ? GCLatencyMode.SustainedLowLatency
            : GCLatencyMode.Interactive;
}
