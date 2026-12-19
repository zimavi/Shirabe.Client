using Shirabe.Core.Playback;

namespace Shirabe.Client.Views;

/// <summary>Where times are on the seek bar, and what dragging an end of a section does. No controls in here, so it can be tested.</summary>
internal static class SectionGeometry
{
    /// <summary>The slider's thumb: its centre stays this far from each end of the bar, so a time maps into what is left.</summary>
    public const double ThumbWidth = 14;

    private static readonly double Minimum = PlaybackSection.MinimumLength.TotalSeconds;

    public static double XOf(double seconds, double width, double length) =>
        ThumbWidth / 2 + (length > 0 ? Math.Clamp(seconds / length, 0, 1) : 0) * Math.Max(0, width - ThumbWidth);

    /// <summary>The time under <paramref name="x"/>, to 10 ms, kept inside the song.</summary>
    public static double SecondsAt(double x, double width, double length)
    {
        var travel = width - ThumbWidth;
        if (travel <= 0 || length <= 0) return 0;

        return Math.Round(Math.Clamp((x - ThumbWidth / 2) / travel, 0, 1) * length, 2);
    }

    /// <summary>One end moved to <paramref name="at"/>; it stops short of the other end by the shortest section.</summary>
    public static (double Start, double End) MoveEnd(bool start, double sectionStart, double sectionEnd, double at, double length) =>
        start
            ? (Math.Min(sectionEnd - Minimum, Math.Max(at, 0)), sectionEnd)
            : (sectionStart, Math.Max(sectionStart + Minimum, Math.Min(at, length)));

    public static (double Start, double End) Between(double a, double b) => a <= b ? (a, b) : (b, a);

    public static bool IsUsable((double Start, double End) range) => range.End - range.Start >= Minimum;
}