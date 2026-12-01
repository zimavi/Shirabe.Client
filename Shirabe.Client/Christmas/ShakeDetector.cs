using Avalonia;

namespace Shirabe.Client.Christmas;

/// <summary>
/// Tells from where something was how hard it is being shaken: not at all while it moves calmly, as when scrolled a
/// notch of the mouse wheel, fully when it moves fast. Speeds are in device-independent pixels a second.
/// </summary>
/// <param name="startSpeed">Up to this speed nothing is shaken.</param>
/// <param name="fullSpeed">From this speed on the shake is as hard as can be.</param>
/// <param name="leap">Further than this at once is not a movement, but a jump.</param>
/// <param name="leapStrength">How hard a jump shakes.</param>
public sealed class ShakeDetector(double startSpeed, double fullSpeed, double leap, double leapStrength)
{
    private const double Window = 0.12; // seconds over which a speed is measured, so one small step is not a fast one
    private const double Gap = 0.5; // seconds without a sample after which the old ones say nothing

    private const double ResizeStartSpeed = 200;
    private const double ResizeFullSpeed = 1500;
    private const double ResizeLeap = 200; // a resize in one go, as on maximising
    private const double ResizeLeapStrength = 0.5;

    private readonly Queue<(Point Position, double Time)> _samples = new();
    private (Point Position, double Time) _last;

    /// <summary>
    /// For a ledge moving inside the window. A jump, as when a list is jumped to its end, shakes nothing.
    /// </summary>
    public static ShakeDetector ForLedge() => new(600, 2000, 400, 0);

    /// <summary>
    /// For the window moving on the screen. A jump, as when the compositor puts it elsewhere, is one moderate shake.
    /// </summary>
    public static ShakeDetector ForWindow() => new(500, 2500, 400, 0.5);

    /// <summary>Starts afresh: whatever comes next did not move there.</summary>
    public void Reset() => _samples.Clear();

    /// <returns>
    /// The strength of the shake, 0 to 1, and which way loose things on it slide: against a sideways movement, -1 (left)
    /// to 1 (right).
    /// </returns>
    public (double Strength, double Direction) Sample(Point position, double time)
    {
        if (_samples.Count > 0 && time - _last.Time > Gap) Reset();
        if (_samples.Count > 0 && Distance(position - _last.Position) is var step && step > leap)
        {
            var direction = -(position - _last.Position).X / step;
            Reset();
            _last = (position, time);
            _samples.Enqueue(_last);
            return leapStrength > 0 ? (leapStrength, direction) : (0, 0);
        }

        // The oldest sample kept is the newest one at least a window old, to measure from.
        while (_samples.Count > 1 && time - _samples.ElementAt(1).Time >= Window) _samples.Dequeue();
        var from = _samples.Count > 0 ? _samples.Peek() : (Position: position, Time: time);
        _last = (position, time);
        _samples.Enqueue(_last);

        var moved = position - from.Position;
        var distance = Distance(moved);
        if (distance == 0) return (0, 0);

        var speed = distance / Math.Max(Window, time - from.Time);
        return (Between(speed, startSpeed, fullSpeed), -moved.X / distance);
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