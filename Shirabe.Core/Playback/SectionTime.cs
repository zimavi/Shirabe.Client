using System.Globalization;

namespace Shirabe.Core.Playback;

/// <summary>Times of a section as people write them: <c>1:05</c>, <c>1:05.5</c>, <c>1:02:03</c>, or plain seconds.</summary>
public static class SectionTime
{
    /// <summary>To 10 ms, with no more digits than needed: <c>1:05</c>, <c>1:05.5</c>, <c>1:05.25</c>.</summary>
    public static string Format(TimeSpan time)
    {
        var rounded = TimeSpan.FromMilliseconds(Math.Round(time.TotalMilliseconds / 10) * 10);
        var whole = rounded.ToString(rounded.TotalHours >= 1 ? @"h\:mm\:ss" : @"m\:ss", CultureInfo.InvariantCulture);
        var hundredths = rounded.Milliseconds / 10;
        return hundredths == 0 ? whole : $"{whole}.{hundredths:00}".TrimEnd('0');
    }

    /// <summary>Null when the text is empty or not a time. A decimal comma is read as a point.</summary>
    public static TimeSpan? Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;

        var parts = text.Trim().Replace(',', '.').Split(':');
        if (parts.Length > 3) return null;

        // Hours and minutes are whole numbers; the last part is seconds, which may have a fraction.
        var seconds = 0d;
        for (var i = 0; i < parts.Length; i++)
        {
            var last = i == parts.Length - 1;
            var style = last ? NumberStyles.AllowDecimalPoint : NumberStyles.None;
            if (!double.TryParse(parts[i], style, CultureInfo.InvariantCulture, out var value) || !double.IsFinite(value))
                return null;
            if (i > 0 && value >= 60) return null; // 1:75 is not a time (the first part is not limited: 90:00 is 90 minutes)

            seconds = seconds * 60 + value;
        }

        return TimeSpan.FromSeconds(seconds);
    }
}