namespace Shirabe.Client.Views;

/// <summary>
/// The motion of a line change in the lyrics panel: the list jumps to its new place at once, and every row is held where
/// it was and then let go, each row below the current one a little after the one above it.
/// </summary>
public static class LyricsWave
{
    private static readonly TimeSpan Duration = TimeSpan.FromMilliseconds(400);
    private static readonly TimeSpan Step = TimeSpan.FromMilliseconds(40);
    private const int MaxSteps = 8; // rows further down than this are off screen and move together

    /// <param name="from">How far from its new place the row starts.</param>
    /// <param name="rowsBelow">How many rows under the current one it is; zero or less starts at once.</param>
    /// <returns>How far from its new place the row still is.</returns>
    public static double Offset(double from, TimeSpan elapsed, int rowsBelow)
    {
        var done = Math.Clamp((elapsed - Step * Math.Clamp(rowsBelow, 0, MaxSteps)) / Duration, 0, 1);
        return from * Math.Pow(1 - done, 3); // fast start, soft landing
    }

    public static bool IsOver(TimeSpan elapsed) => elapsed >= Duration + Step * MaxSteps;
}