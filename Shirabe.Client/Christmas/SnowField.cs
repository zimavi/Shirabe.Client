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
    private double _waited;

    public static SnowField? GetCurrent(Control control) => control.GetValue(CurrentProperty);

    public static void SetCurrent(Control control, SnowField? value) => control.SetValue(CurrentProperty, value);

    public void Add(SnowCap cap) => _caps.Add(cap);

    public void Remove(SnowCap cap) => _caps.Remove(cap);

    public void Step(double seconds)
    {
        _waited += seconds;
        if (_waited < GrowthStep) return;

        foreach (var cap in _caps) cap.Grow(_waited);
        _waited = 0;
    }

    /// <summary>Takes the snow off every ledge.</summary>
    public void Clear()
    {
        foreach (var cap in _caps) cap.Clear();
        _waited = 0;
    }
}