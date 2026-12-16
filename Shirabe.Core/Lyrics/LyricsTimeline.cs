namespace Shirabe.Core.Lyrics;

public static class LyricsTimeline
{
    /// <summary>
    /// The line that is current at <paramref name="position"/>: the last one that has started. -1 before the first line, and
    /// for lines without times. It depends on the position alone, so seeking, looping and restoring a session need no state.
    /// </summary>
    /// <param name="lines">Sorted by start, as the parsers return them.</param>
    public static int CurrentIndex(IReadOnlyList<LyricLine> lines, TimeSpan position)
    {
        int low = 0, high = lines.Count - 1, found = -1;
        while (low <= high)
        {
            var middle = (low + high) / 2;
            if (lines[middle].Start is { } start && start <= position)
            {
                found = middle;
                low = middle + 1;
            }
            else
            {
                high = middle - 1;
            }
        }

        return found;
    }

    /// <summary>How soon before its start a caption puts a line up, and how long after its end it leaves it there.</summary>
    public static readonly TimeSpan CaptionLead = TimeSpan.FromSeconds(1);

    public static readonly TimeSpan CaptionHold = TimeSpan.FromSeconds(3);

    /// <summary>
    /// The lines a caption shows at <paramref name="position"/>: those being sung; failing that the one about to start, or
    /// the one that has just ended. None during an instrumental stretch.
    /// </summary>
    /// <param name="active">What <see cref="Active"/> gave for this position.</param>
    /// <param name="into">Cleared and filled, earliest line first.</param>
    public static void Captioned(IReadOnlyList<LyricLine> lines, IReadOnlyList<int> active, TimeSpan position,
        List<int> into)
    {
        into.Clear();
        for (var i = active.Count - 1; i >= 0; i--)
        {
            var line = lines[active[i]];
            if (line.Text.Length > 0 && (line.End is not { } end || position < end)) into.Add(active[i]);
        }

        if (into.Count > 0) return;

        var current = active.Count > 0 ? active[0] : -1;
        if (current + 1 < lines.Count && lines[current + 1] is { Text.Length: > 0, Start: { } start }
                                      && start - position <= CaptionLead)
            into.Add(current + 1);
        else if (current >= 0 && lines[current] is { Text.Length: > 0, End: { } ended } && position - ended < CaptionHold)
            into.Add(current);
    }

    /// <summary>How many lines back <see cref="Active"/> looks for a line that is still being sung (overlaps are short).</summary>
    private const int OverlapLookBack = 16;

    /// <summary>
    /// Every line that is being sung at <paramref name="position"/>: the current one (the last that has started), and earlier
    /// ones whose own end has not come yet, because a line can start while the one before it is still going (a lead and an echo,
    /// an overlapping repeat). The current line stays active after its own end until the next one starts, as before.
    /// Like <see cref="CurrentIndex"/> it depends on the position alone.
    /// </summary>
    /// <param name="into">Cleared and filled: the current line first, then the earlier ones, latest first.</param>
    public static void Active(IReadOnlyList<LyricLine> lines, TimeSpan position, List<int> into)
    {
        into.Clear();
        var current = CurrentIndex(lines, position);
        if (current < 0) return;

        into.Add(current);
        for (var i = current - 1; i >= Math.Max(0, current - OverlapLookBack); i--)
            if (lines[i].End is { } end && end > position)
                into.Add(i);
    }
}