using Avalonia;

using Shirabe.Core.Playback;

namespace Shirabe.Client.Views;

/// <summary>
/// Where the equaliser's bands are on the graph and what moving them does, apart from drawing and the mouse. The
/// frequency is logarithmic from 20 Hz to 20 kHz across, the gain from +24 dB to -24 dB down.
/// </summary>
internal static class EqualizerGraph
{
    public const double NodeRadius = 5;

    /// <summary>How near a click must be to count as on a band.</summary>
    public const double HitRadius = 12;

    public static double X(double frequency, double width) =>
        width * Math.Log(frequency / ParametricEq.MinFrequency)
        / Math.Log(ParametricEq.MaxFrequency / ParametricEq.MinFrequency);

    public static double Y(double gain, double height) =>
        height / 2 * (1 - Math.Clamp(gain / ParametricEq.MaxGain, -1, 1));

    public static double FrequencyAt(double x, double width) => Math.Clamp(
        ParametricEq.MinFrequency * Math.Pow(ParametricEq.MaxFrequency / ParametricEq.MinFrequency, x / width),
        ParametricEq.MinFrequency, ParametricEq.MaxFrequency);

    public static double GainAt(double y, double height) =>
        Math.Clamp(Math.Round((1 - 2 * y / height) * ParametricEq.MaxGain, 1), -ParametricEq.MaxGain,
            ParametricEq.MaxGain);

    /// <summary>The circle of a band. One that has no gain stays on the 0 dB line.</summary>
    public static Point NodeAt(EqualizerBand band, Size size) =>
        new(X(band.Frequency, size.Width), Y(ParametricEq.HasGain(band.Type) ? band.Gain : 0, size.Height));

    /// <summary>The band nearest the point and within <see cref="HitRadius"/> of it (the later one if equal), or -1.</summary>
    public static int HitTest(IReadOnlyList<EqualizerBand> bands, Point point, Size size)
    {
        var (best, nearest) = (-1, HitRadius * HitRadius);
        for (var index = 0; index < bands.Count; index++)
        {
            var node = NodeAt(bands[index], size);
            var distance = (node.X - point.X) * (node.X - point.X) + (node.Y - point.Y) * (node.Y - point.Y);
            if (distance > nearest) continue;

            (best, nearest) = (index, distance);
        }

        return best;
    }

    /// <summary>The bands with this one moved to the point: its frequency, and its gain if it has one.</summary>
    public static EqualizerBand[] Drag(IReadOnlyList<EqualizerBand> bands, int index, Point point, Size size)
    {
        var band = bands[index];
        var moved = band with { Frequency = Math.Round(FrequencyAt(point.X, size.Width), 1) };
        if (ParametricEq.HasGain(band.Type)) moved = moved with { Gain = GainAt(point.Y, size.Height) };
        return Replace(bands, index, moved);
    }

    /// <summary>
    /// The wheel on a band: up is narrower (a higher Q), or for a pass filter steeper by one step. A pass filter takes
    /// one step per turn, whatever its size.
    /// </summary>
    public static EqualizerBand[] Turn(IReadOnlyList<EqualizerBand> bands, int index, double wheel)
    {
        var band = bands[index];
        if (wheel == 0) return Replace(bands, index, band);

        // shortcut: a touchpad sends many small turns, and each is a step of a pass filter; fine for a mouse wheel
        var turned = band.Type is EqualizerFilter.LowPass or EqualizerFilter.HighPass
            ? band with { Slope = Math.Clamp(band.Slope + Math.Sign(wheel) * 12, 12, 48) }
            : band with { Q = Math.Round(Math.Clamp(band.Q * Math.Pow(1.15, wheel), ParametricEq.MinQ, ParametricEq.MaxQ), 2) };
        return Replace(bands, index, turned);
    }

    /// <summary>A peak band at the point, last; null when there is no room for one.</summary>
    public static EqualizerBand[]? Add(IReadOnlyList<EqualizerBand> bands, Point point, Size size) =>
        bands.Count >= ParametricEq.MaxBands
            ? null
            :
            [
                .. bands,
                new(EqualizerFilter.Peak, Math.Round(FrequencyAt(point.X, size.Width), 1), GainAt(point.Y, size.Height),
                    Math.Sqrt(2)),
            ];

    public static EqualizerBand[] Remove(IReadOnlyList<EqualizerBand> bands, int index) =>
        [.. bands.Where((_, band) => band != index)];

    private static EqualizerBand[] Replace(IReadOnlyList<EqualizerBand> bands, int index, EqualizerBand band)
    {
        EqualizerBand[] result = [.. bands];
        result[index] = band;
        return result;
    }
}