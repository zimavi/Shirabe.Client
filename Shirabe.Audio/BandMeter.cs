using Shirabe.Core.Playback;

namespace Shirabe.Audio;

/// <summary>
/// Splits sound into bass, middle and treble with two one-pole filters and keeps the loudest block of each until it is
/// taken. <see cref="Add"/> runs on the audio thread, so it neither allocates nor waits.
/// </summary>
public sealed class BandMeter
{
    private const double BassHz = 150, TrebleHz = 2000;

    private float _belowBass, _belowTreble; // what the filters remember
    private float _bass, _mid, _treble;

    public void Add(ReadOnlySpan<float> samples, int channels, int sampleRate)
    {
        var frames = samples.Length / channels;
        if (frames == 0) return;

        var bassStep = (float)(1 - Math.Exp(-Math.Tau * BassHz / sampleRate));
        var trebleStep = (float)(1 - Math.Exp(-Math.Tau * TrebleHz / sampleRate));
        float bass = 0, mid = 0, treble = 0;
        for (var i = 0; i < frames * channels; i += channels)
        {
            float mono = 0;
            for (var channel = 0; channel < channels; channel++) mono += samples[i + channel];
            mono /= channels;

            _belowBass += bassStep * (mono - _belowBass);
            _belowTreble += trebleStep * (mono - _belowTreble);
            var middle = _belowTreble - _belowBass;
            var high = mono - _belowTreble;
            bass += _belowBass * _belowBass;
            mid += middle * middle;
            treble += high * high;
        }

        // A take between the read and the write here brings one old peak back once: not worth a lock.
        _bass = MathF.Max(_bass, MathF.Min(1, MathF.Sqrt(bass / frames)));
        _mid = MathF.Max(_mid, MathF.Min(1, MathF.Sqrt(mid / frames)));
        _treble = MathF.Max(_treble, MathF.Min(1, MathF.Sqrt(treble / frames)));
    }

    public AudioLevels Take() => new(Interlocked.Exchange(ref _bass, 0), Interlocked.Exchange(ref _mid, 0),
        Interlocked.Exchange(ref _treble, 0));
}