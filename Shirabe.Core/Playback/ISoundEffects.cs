namespace Shirabe.Core.Playback;

/// <summary>Short sounds of the interface, for players that can play them beside what is loaded.</summary>
public interface ISoundEffects
{
    /// <summary>
    /// Plays a short sound once, on the current output and at the player's volume, without touching the loaded media or
    /// its effects. Never throws: a sound that cannot be played is left out.
    /// </summary>
    /// <param name="wav">A whole WAV file. Keep one array per sound: the player remembers it by the array.</param>
    void PlayEffect(byte[] wav);
}