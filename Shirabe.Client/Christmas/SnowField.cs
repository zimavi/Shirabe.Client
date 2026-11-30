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
    private double _waited;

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

    public void Step(double seconds)
    {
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
        _waited = 0;
        Now = 0;
        foreach (var cap in _caps) cap.TakePile();
    }
}