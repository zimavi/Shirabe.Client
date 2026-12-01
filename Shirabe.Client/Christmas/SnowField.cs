using System.Runtime.CompilerServices;

using Avalonia;
using Avalonia.Controls;

namespace Shirabe.Client.Christmas;

/// <summary>
/// What the <see cref="SnowCap"/>s under one <see cref="SnowOverlay"/> share. A cap finds it through the inherited
/// <c>SnowField.Current</c> property, set on a parent of all of them; the overlay lets the snow on them grow.
/// </summary>
public sealed class SnowField
{
    public static readonly AttachedProperty<SnowField?> CurrentProperty =
        AvaloniaProperty.RegisterAttached<SnowField, Control, SnowField?>("Current", inherits: true);

    private const double GrowthStep = 0.1; // seconds; snow does not pile up faster for being redrawn more often

    private readonly List<SnowCap> _caps = [];

    // By the very object, not its value; an entry goes when its object does.
    private readonly ConditionalWeakTable<object, SnowPile> _piles = [];
    private const double SettleTime = 0.25; // seconds after a resize in which moved ledges are not shaken by it again

    private double _waited;
    private double _clock; // in steps of any size, unlike Now
    private double _settling;
    private double _jolt;
    private double _joltDirection;

    /// <summary>Gets each lump of snow that comes off a ledge: where, in <see cref="Surface"/>, and how it moves.</summary>
    public Action<Point, double, double>? Dropped { get; set; }

    /// <summary>What positions of ledges are measured against; null measures nothing, and nothing is shaken.</summary>
    public Visual? Surface { get; set; }

    /// <summary>Whether the ledges are to be taken as standing still, however they moved.</summary>
    public bool IsSettling => _settling > 0;

    /// <summary>
    /// Something opaque is over the ledges: snow keeps gathering on them, but none is shaken off, because it would be seen
    /// falling from nowhere.
    /// </summary>
    public bool IsCovered
    {
        get;
        set
        {
            if (field && !value) Settle(); // what moved meanwhile did not move in sight
            field = value;
        }
    }

    /// <summary>How many seconds it has been snowing.</summary>
    public double Now { get; private set; }

    public static SnowField? GetCurrent(Control control) => control.GetValue(CurrentProperty);

    public static void SetCurrent(Control control, SnowField? value) => control.SetValue(CurrentProperty, value);

    public void Add(SnowCap cap) => _caps.Add(cap);

    public void Remove(SnowCap cap) => _caps.Remove(cap);

    /// <summary>
    /// The pile of one thing that can come and go from sight, such as an album: the same one every time. It has been
    /// out in the snow from the start.
    /// </summary>
    public SnowPile PileFor(object key) => _piles.GetValue(key, _ => new SnowPile(Random.Shared));

    /// <summary>The pile of a ledge that is new now, and so bare.</summary>
    public SnowPile NewPile() => new(Random.Shared) { GrownUntil = Now };

    /// <summary>Shakes every ledge at the next step, as when the window is resized or moved.</summary>
    /// <param name="strength">0 to 1.</param>
    /// <param name="direction">Which way the snow slides: -1 left, 1 right, 0 neither.</param>
    public void Jolt(double strength, double direction = 0)
    {
        if (strength < _jolt) return;

        _jolt = strength;
        _joltDirection = direction;
    }

    /// <summary>
    /// Forgets where the ledges were for a moment: after a resize the layout moves them, and after a time out of sight
    /// they may be anywhere.
    /// </summary>
    public void Settle() => _settling = SettleTime;

    public void Step(double seconds)
    {
        _clock += seconds;
        if (!IsCovered)
            foreach (var cap in _caps) cap.Move(_clock, seconds, _jolt, _joltDirection);
        _jolt = _joltDirection = 0;
        _settling -= seconds;

        _waited += seconds;
        if (_waited < GrowthStep) return;

        Now += _waited;
        _waited = 0;
        foreach (var cap in _caps) cap.Update();
    }

    /// <summary>Takes the snow off every ledge.</summary>
    public void Clear()
    {
        _piles.Clear();
        _jolt = _joltDirection = _settling = 0;
        _waited = 0;
        Now = 0;
        foreach (var cap in _caps) cap.TakePile();
    }
}