using Shirabe.Core.Media;

namespace Shirabe.Core.Playback;

public enum PlaybackState
{
    Stopped,
    Playing,
    Paused,
}

/// <summary>
/// Plays one source at a time. Independent of any UI framework and of the engine behind it.
/// </summary>
public interface IAudioPlayer : IDisposable
{
    PlaybackState State { get; }

    /// <summary>
    /// Current position read from the engine's playback clock, not from a UI timer. Dynamic
    /// presentation relies on this staying accurate across seeks.
    /// </summary>
    TimeSpan Position { get; }

    /// <summary>Length of the loaded source, or null if nothing is loaded or it is unknown.</summary>
    TimeSpan? Duration { get; }

    /// <summary>0.0 (silent) to 1.0 (full).</summary>
    float Volume { get; set; }

    /// <summary>
    /// How fast the source plays, 1 being as recorded; the pitch moves with it unless <see cref="KeepPitch"/> is on.
    /// <see cref="Position"/> and <see cref="Duration"/> stay in the source's own time.
    /// </summary>
    double Speed { get; set; }

    /// <summary>A change of <see cref="Speed"/> leaves the pitch alone.</summary>
    bool KeepPitch { get; set; }

    /// <summary>
    /// Raises or lowers the pitch in semitones, -12 to 12, without changing the speed. With <see cref="KeepPitch"/> off
    /// it comes on top of what the speed does to the pitch. Values outside the range are limited to it.
    /// </summary>
    double PitchShift { get; set; }

    /// <summary>Adds a room reverb.</summary>
    bool Reverb { get; set; }

    /// <summary>
    /// The parametric equalizer; empty or all zero gain does nothing. Boosts lower the overall level by as much as the
    /// bands together reach, so that they do not clip.
    /// </summary>
    IReadOnlyList<EqualizerBand> Equalizer { get; set; }

    /// <summary>A level in dB on top of that, for the equalizer only. Above 0 it may clip.</summary>
    double EqualizerPreamp { get; set; }

    /// <summary>A second factor on the samples, for loudness normalisation. Unlike <see cref="Volume"/> it may exceed 1.</summary>
    float Gain { get; set; }

    /// <summary>Raised when <see cref="State"/> changes. May be raised on a non-UI thread.</summary>
    event EventHandler? StateChanged;

    /// <summary>Raised when the loaded source plays to its end. May be raised on a non-UI thread.</summary>
    event EventHandler? Ended;

    /// <summary>
    /// Raised, with the reason, when playback stopped because the engine or the output failed (a damaged file, a lost
    /// device). <see cref="State"/> is then <see cref="PlaybackState.Stopped"/>; loading a source again is the way on.
    /// Players that cannot fail this way never raise it. May be raised on a non-UI thread.
    /// </summary>
    event EventHandler<string>? Failed;

    /// <summary>
    /// Raised, with the reason, when something failed that did not stop playback, such as an effect that was turned
    /// off. May be raised on a non-UI thread.
    /// </summary>
    event EventHandler<string>? Degraded;

    /// <summary>Replaces the current source and leaves the player paused at the start.</summary>
    Task LoadAsync(IMediaSource source, CancellationToken cancellationToken = default);

    /// <summary>
    /// Lets go of the loaded source and closes its file, so that something else can write to it. The player is then
    /// <see cref="PlaybackState.Stopped"/> with nothing loaded; <see cref="LoadAsync"/> brings a source back.
    /// </summary>
    void Release();

    void Play();

    void Pause();

    void Stop();

    void Seek(TimeSpan position);
}

/// <summary>
/// An <see cref="IAudioPlayer"/> that can be told what follows the loaded source, to join it on without a gap or fade it
/// in. Not every player can.
/// </summary>
public interface IPreloadingPlayer
{
    /// <summary>
    /// Playback has moved on to a source given to <see cref="SetNextAsync"/>, as its fade begins. <see cref="IAudioPlayer.Ended"/>
    /// is not raised for the one before. May be raised on a non-UI thread.
    /// </summary>
    event EventHandler<IMediaSource>? Advanced;

    /// <summary>
    /// Replaces what follows; null for nothing. Loading or releasing drops it. <paramref name="gain"/> is its
    /// <see cref="IAudioPlayer.Gain"/>.
    /// </summary>
    Task SetNextAsync(IMediaSource? source, TimeSpan crossfade = default, float gain = 1,
        CancellationToken cancellationToken = default);
}