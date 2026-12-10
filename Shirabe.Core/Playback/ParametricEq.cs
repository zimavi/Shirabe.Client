using System.Numerics;

namespace Shirabe.Core.Playback;

public enum EqualizerFilter
{
    Peak,
    LowShelf,
    HighShelf,
    LowPass,
    HighPass,
    Notch,
}

/// <summary>One band of the parametric equalizer.</summary>
/// <param name="Frequency">Centre of a peak or notch, corner of a shelf, cut-off of a pass filter, in Hz.</param>
/// <param name="Gain">Boost or cut in dB. Peaks and shelves only: the other filters ignore it.</param>
/// <param name="Q">
/// Higher is narrower for a peak or notch, and a sharper step for a shelf. For a pass filter it is the resonance at the
/// cut-off: <see cref="ParametricEq.FlatQ"/> is flat.
/// </param>
/// <param name="Slope">How steeply a pass filter cuts, in dB per octave: 12, 24, 36 or 48. Pass filters only.</param>
/// <param name="Enabled">A band that is off does nothing, and keeps its settings.</param>
public sealed record EqualizerBand(
    EqualizerFilter Type, double Frequency, double Gain, double Q, int Slope = 12, bool Enabled = true)
{
    /// <summary>Whether the band changes nothing, so that an equalizer made of such bands can stay out of the way.</summary>
    public bool DoesNothing() =>
        !Enabled || (ParametricEq.HasGain(Type) && Gain == 0);
}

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

    /// <summary>Peaks and shelves have a gain; the other filters do not.</summary>
    public static bool HasGain(EqualizerFilter type) =>
        type is EqualizerFilter.Peak or EqualizerFilter.LowShelf or EqualizerFilter.HighShelf;

    /// <summary>The Q at which a pass filter has no resonance (Butterworth).</summary>
    public const double FlatQ = 0.70710678118654757;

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
                Slope = Math.Clamp((int)Math.Round(band.Slope / 12.0), 1, 4) * 12, // the nearest of 12, 24, 36, 48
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
        Span<Section> sections = stackalloc Section[MaxSections];
        foreach (var band in bands)
        {
            // A band the sample rate cannot hold does nothing, in both engines.
            if (band.DoesNothing() || band.Frequency >= sampleRate / 2.0) continue;

            foreach (var (b0, b1, b2, a0, a1, a2) in sections[..Biquads(band, sampleRate, sections)])
                total += 20 * Math.Log10((b0 + b1 * z + b2 * z * z).Magnitude / (a0 + a1 * z + a2 * z * z).Magnitude);
        }

        return Math.Max(total, -240); // a notch hit exactly would be minus infinity; Hibiki stops at the same point
    }

    private const int MaxSections = 4;

    private readonly record struct Section(double B0, double B1, double B2, double A0, double A1, double A2);

    /// <summary>
    /// The biquads of the Audio EQ Cookbook that make up one band, written to <paramref name="into"/>. A pass filter is a
    /// Butterworth filter with one biquad per 12 dB per octave; the first, with the highest Q, takes the band's resonance.
    /// </summary>
    private static int Biquads(EqualizerBand band, int sampleRate, Span<Section> into)
    {
        var w = 2 * Math.PI * band.Frequency / sampleRate;
        var cos = Math.Cos(w);
        var pass = band.Type is EqualizerFilter.LowPass or EqualizerFilter.HighPass;
        var count = pass ? band.Slope / 12 : 1;
        for (var k = 0; k < count; k++)
        {
            var q = band.Q;
            if (pass)
            {
                q = 1 / (2 * Math.Sin((2 * k + 1) * Math.PI / (4 * count)));
                if (k == 0) q *= band.Q / FlatQ;
            }

            var alpha = Math.Sin(w) / (2 * q);
            var a = Math.Pow(10, band.Gain / 40);
            var shelf = 2 * Math.Sqrt(a) * alpha;
            into[k] = band.Type switch
            {
                EqualizerFilter.LowShelf => new(
                    a * (a + 1 - (a - 1) * cos + shelf),
                    2 * a * (a - 1 - (a + 1) * cos),
                    a * (a + 1 - (a - 1) * cos - shelf),
                    a + 1 + (a - 1) * cos + shelf,
                    -2 * (a - 1 + (a + 1) * cos),
                    a + 1 + (a - 1) * cos - shelf),
                EqualizerFilter.HighShelf => new(
                    a * (a + 1 + (a - 1) * cos + shelf),
                    -2 * a * (a - 1 + (a + 1) * cos),
                    a * (a + 1 + (a - 1) * cos - shelf),
                    a + 1 - (a - 1) * cos + shelf,
                    2 * (a - 1 - (a + 1) * cos),
                    a + 1 - (a - 1) * cos - shelf),
                EqualizerFilter.LowPass => new(
                    (1 - cos) / 2, 1 - cos, (1 - cos) / 2, 1 + alpha, -2 * cos, 1 - alpha),
                EqualizerFilter.HighPass => new(
                    (1 + cos) / 2, -(1 + cos), (1 + cos) / 2, 1 + alpha, -2 * cos, 1 - alpha),
                EqualizerFilter.Notch => new(1, -2 * cos, 1, 1 + alpha, -2 * cos, 1 - alpha),
                _ => new(1 + alpha * a, -2 * cos, 1 - alpha * a, 1 + alpha / a, -2 * cos, 1 - alpha / a),
            };
        }

        return count;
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