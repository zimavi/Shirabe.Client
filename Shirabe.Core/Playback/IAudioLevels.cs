namespace Shirabe.Core.Playback;

/// <summary>How loud the low, middle and high parts of the sound are, each 0 (silent) to 1.</summary>
public readonly record struct AudioLevels(float Bass, float Mid, float Treble);

/// <summary>A player that can say how loud what it plays is, for things that move to it. Not every player can.</summary>
public interface IAudioLevels
{
    /// <summary>Levels are measured only while this is on; off, it costs nothing.</summary>
    bool Metering { get; set; }

    /// <summary>
    /// The loudest heard since the last call, before the volume is applied. All zero while nothing plays or
    /// <see cref="Metering"/> is off.
    /// </summary>
    AudioLevels TakeLevels();
}