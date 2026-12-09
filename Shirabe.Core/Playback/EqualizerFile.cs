using System.Globalization;
using System.Text.RegularExpressions;

namespace Shirabe.Core.Playback;

/// <summary>
/// The text format of Equalizer APO, which AutoEq publishes headphone corrections in (<c>ParametricEQ.txt</c>). Only its
/// peak and shelf filters. The <c>Preamp</c> line is not read: the players already turn down by as much as the bands
/// boost.
/// </summary>
public static partial class EqualizerFile
{
    /// <summary>Far more than such a file needs; anything longer is something else.</summary>
    public const int MaxLength = 64 * 1024;

    /// <returns>The bands, and how many switched-on filters of the file are not among them.</returns>
    public static (EqualizerBand[] Bands, int Skipped) Parse(string text)
    {
        var filters = FilterLine().Matches(text)
            .Where(line => !line.Groups["type"].Value.Equals("None", StringComparison.OrdinalIgnoreCase))
            .Select(line => Band(line.Groups["type"].Value, line.Groups["rest"].Value))
            .ToList();
        var bands = ParametricEq.Fit(filters);
        return (bands, filters.Count - bands.Length);
    }

    private static EqualizerBand? Band(string type, string rest)
    {
        // shortcut: Equalizer APO reads the frequency of LS and HS a little differently from LSC and HSC (which AutoEq
        // writes); both are taken as LSC and HSC here.
        EqualizerFilter? filter = type.ToUpperInvariant() switch
        {
            "PK" or "PEQ" => EqualizerFilter.Peak,
            "LS" or "LSC" => EqualizerFilter.LowShelf,
            "HS" or "HSC" => EqualizerFilter.HighShelf,
            _ => null,
        };
        if (filter is null || Number(rest, "Fc") is not { } frequency || Number(rest, "Gain") is not { } gain)
            return null;

        // A shelf may come without a Q; a peak without one is written another way (bandwidth), which is not read.
        var q = Number(rest, "Q") ?? (filter == EqualizerFilter.Peak ? null : Math.Sqrt(0.5));
        return q is { } value ? new EqualizerBand(filter.Value, frequency, gain, value) : null;
    }

    // The word after a name. A decimal comma is refused rather than misread.
    private static double? Number(string line, string name)
    {
        var match = Regex.Match(line, $@"(?<!\S){name}\s+(\S+)", RegexOptions.IgnoreCase);
        return match.Success && double.TryParse(match.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture,
            out var value)
            ? value
            : null;
    }

    [GeneratedRegex(@"^[ \t]*Filter[ \t]*\d*[ \t]*:[ \t]*ON[ \t]+(?<type>\S+)(?<rest>[^\r\n]*)",
        RegexOptions.IgnoreCase | RegexOptions.Multiline)]
    private static partial Regex FilterLine();
}
