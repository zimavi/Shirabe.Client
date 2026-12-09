namespace Shirabe.Core.Playback;

/// <summary>
/// How playback has gone since the player was made: figures for finding out why it is not well. Longest times are the
/// worst seen, not the latest.
/// </summary>
/// <param name="Underruns">Times the decoded audio ran out while playing: the decoder did not keep up.</param>
/// <param name="LateCallbacks">Times the output asked for audio after its whole buffer had run out: heard as a dropout.</param>
/// <param name="LongestCallbackGap">The longest wait between two requests for audio from the output.</param>
/// <param name="LongestCallback">The longest time the player took to supply audio once asked.</param>
/// <param name="Buffered">How much decoded audio is waiting to be played.</param>
public sealed record PlaybackDiagnostics(
    long Underruns,
    long LateCallbacks,
    TimeSpan LongestCallbackGap,
    TimeSpan LongestCallback,
    TimeSpan Buffered);

/// <summary>A player that can say how playback is going. Not every player can.</summary>
public interface IAudioDiagnostics
{
    /// <summary>Cheap enough to poll from any thread. Null once the player is gone.</summary>
    PlaybackDiagnostics? GetDiagnostics();
}
