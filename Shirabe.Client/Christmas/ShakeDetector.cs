using Avalonia;

namespace Shirabe.Client.Christmas;

/// <summary>
/// Tells from where something was how hard it is being shaken: not at all while it moves calmly, as when scrolled a
/// notch of the mouse wheel, fully when it moves fast. Speeds are in device-independent pixels a second.
/// </summary>
public sealed class ShakeDetector
{
    private const double Window = 0.12; // seconds over which a speed is measured, so one small step is not a fast one
    private const double Gap = 0.5; // seconds without a sample after which the old ones say nothing
    private const double Leap = 400; // further than this at once is not a movement, as when a list is jumped to its end

    private const double StartSpeed = 600;
    private const double FullSpeed = 2000;

    private const double ResizeStartSpeed = 200;
    private const double ResizeFullSpeed = 1500;
    private const double ResizeLeap = 200; // a resize in one go, as on maximising
    private const double ResizeLeapStrength = 0.5;

    private readonly Queue<(Point Position, double Time)> _samples = new();
    private (Point Position, double Time) _last;

    /// <summary>Starts afresh: whatever comes next did not move there.</summary>
    public void Reset() => _samples.Clear();

    /// <returns>
    /// The strength of the shake, 0 to 1, and which way loose things on it slide: against a sideways movement, -1 (left)
    /// to 1 (right).
    /// </returns>
    public (double Strength, double Direction) Sample(Point position, double time)
    {
        if (_samples.Count > 0 && (time - _last.Time > Gap || Distance(position - _last.Position) > Leap)) Reset();

        // The oldest sample kept is the newest one at least a window old, to measure from.
        while (_samples.Count > 1 && time - _samples.ElementAt(1).Time >= Window) _samples.Dequeue();
        var from = _samples.Count > 0 ? _samples.Peek() : (Position: position, Time: time);
        _last = (position, time);
        _samples.Enqueue(_last);

        var moved = position - from.Position;
        var distance = Distance(moved);
        if (distance == 0) return (0, 0);

        var speed = distance / Math.Max(Window, time - from.Time);
        return (Between(speed, StartSpeed, FullSpeed), -moved.X / distance);
    }

    /// <summary>The shake of a change of size, 0 to 1.</summary>
    /// <param name="change">By how much width and height changed together.</param>
    public static double Resize(double change, double seconds) =>
        change >= ResizeLeap
            ? ResizeLeapStrength
            : Between(change / seconds, ResizeStartSpeed, ResizeFullSpeed);

    private static double Between(double speed, double start, double full) =>
        Math.Clamp((speed - start) / (full - start), 0, 1);

    private static double Distance(Point by) => Math.Sqrt(by.X * by.X + by.Y * by.Y);
}