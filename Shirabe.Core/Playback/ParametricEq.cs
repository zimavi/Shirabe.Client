using System.Numerics;

namespace Shirabe.Core.Playback;

public enum EqualizerFilter
{
    Peak,
    LowShelf,
    HighShelf,
}

/// <summary>One band of the parametric equalizer.</summary>
/// <param name="Frequency">Centre of a peak or corner of a shelf, in Hz.</param>
/// <param name="Gain">Boost or cut in dB.</param>
/// <param name="Q">Higher is narrower for a peak, and a sharper step for a shelf.</param>
public sealed record EqualizerBand(EqualizerFilter Type, double Frequency, double Gain, double Q);

/// <summary>The limits of the equalizer and what its bands do, by the biquads of the Audio EQ Cookbook.</summary>
public static class ParametricEq
{
    public const int MaxBands = 32;
    public const double MinFrequency = 20;
    public const double MaxFrequency = 20000;
    public const double MaxGain = 24;
    public const double MinQ = 0.1;
    public const double MaxQ = 30;
    public const double MaxPreamp = 12;

    private static readonly double[] OctaveFrequencies = [31.25, 62.5, 125, 250, 500, 1000, 2000, 4000, 8000, 16000];

    /// <summary>
    /// The bands made playable: values brought within the limits, what cannot be (not a number, an unknown type, a band
    /// too many) left out. For whatever comes from a file.
    /// </summary>
    public static EqualizerBand[] Fit(IEnumerable<EqualizerBand?>? bands) =>
    [
        .. (bands ?? []).OfType<EqualizerBand>()
            .Where(band => Enum.IsDefined(band.Type) && double.IsFinite(band.Frequency) && double.IsFinite(band.Gain)
                           && double.IsFinite(band.Q))
            .Select(band => band with
            {
                Frequency = Math.Clamp(band.Frequency, MinFrequency, MaxFrequency),
                Gain = Math.Clamp(band.Gain, -MaxGain, MaxGain),
                Q = Math.Clamp(band.Q, MinQ, MaxQ),
            })
            .Take(MaxBands)
    ];

    /// <summary>Ten peak bands an octave apart, each an octave wide, with these gains.</summary>
    public static EqualizerBand[] FromGains(IReadOnlyList<double> gains) =>
    [
        .. OctaveFrequencies.Select((frequency, band) => new EqualizerBand(
            EqualizerFilter.Peak, frequency, band < gains.Count ? gains[band] : 0, Math.Sqrt(2)))
    ];

    /// <summary>The effect of all the bands at one frequency, in dB.</summary>
    public static double ResponseDb(IReadOnlyList<EqualizerBand> bands, double frequency, int sampleRate)
    {
        var z = Complex.FromPolarCoordinates(1, -2 * Math.PI * frequency / sampleRate);
        var total = 0.0;
        foreach (var band in bands)
        {
            // A band the sample rate cannot hold does nothing, in both engines.
            if (band.Gain == 0 || band.Frequency >= sampleRate / 2.0) continue;

            var w = 2 * Math.PI * band.Frequency / sampleRate;
            var cos = Math.Cos(w);
            var alpha = Math.Sin(w) / (2 * band.Q);
            var a = Math.Pow(10, band.Gain / 40);
            var shelf = 2 * Math.Sqrt(a) * alpha;
            var (b0, b1, b2, a0, a1, a2) = band.Type switch
            {
                EqualizerFilter.LowShelf => (
                    a * (a + 1 - (a - 1) * cos + shelf),
                    2 * a * (a - 1 - (a + 1) * cos),
                    a * (a + 1 - (a - 1) * cos - shelf),
                    a + 1 + (a - 1) * cos + shelf,
                    -2 * (a - 1 + (a + 1) * cos),
                    a + 1 + (a - 1) * cos - shelf),
                EqualizerFilter.HighShelf => (
                    a * (a + 1 + (a - 1) * cos + shelf),
                    -2 * a * (a - 1 + (a + 1) * cos),
                    a * (a + 1 + (a - 1) * cos - shelf),
                    a + 1 - (a - 1) * cos + shelf,
                    2 * (a - 1 - (a + 1) * cos),
                    a + 1 - (a - 1) * cos - shelf),
                _ => (1 + alpha * a, -2 * cos, 1 - alpha * a, 1 + alpha / a, -2 * cos, 1 - alpha / a),
            };
            total += 20 * Math.Log10((b0 + b1 * z + b2 * z * z).Magnitude / (a0 + a1 * z + a2 * z * z).Magnitude);
        }

        return total;
    }

    /// <summary>The highest point of the response, never below 0: how far to turn down so a boost does not clip.</summary>
    public static double PeakDb(IReadOnlyList<EqualizerBand> bands, int sampleRate)
    {
        // shortcut: a fine grid and the bands' own frequencies, not a search; a narrow overlap may read 0.1 dB low.
        const int Points = 512;
        var nyquist = sampleRate / 2.0;
        var grid = Enumerable.Range(0, Points).Select(i => Math.Pow(nyquist, i / (Points - 1.0)))
            .Concat(bands.Select(band => band.Frequency).Where(frequency => frequency < nyquist))
            .Append(0);
        return Math.Max(0, grid.Max(frequency => ResponseDb(bands, frequency, sampleRate)));
    }
}
