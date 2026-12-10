using System.Globalization;

using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Media;

using Shirabe.Client.Localization;
using Shirabe.Client.ViewModels;
using Shirabe.Core.Playback;

namespace Shirabe.Client.Views;

/// <summary>
/// What the equaliser's bands do across the audible range, 20 Hz to 20 kHz on a logarithmic scale, with a circle on each
/// band to move it: drag for frequency and gain, the wheel for Q, double-click for a new band, right-click or Delete to
/// remove one. The rows beside it do the same by numbers, and are what a keyboard or screen reader uses.
/// </summary>
public sealed class EqualizerCurve : Control
{
    // shortcut: drawn as for 48 kHz output; near the top it differs a little for files at other rates.
    private const int SampleRate = 48000;

    public static readonly StyledProperty<EqualizerBand[]?> BandsProperty =
        AvaloniaProperty.Register<EqualizerCurve, EqualizerBand[]?>(nameof(Bands), defaultBindingMode: BindingMode.TwoWay);

    /// <summary>The band whose circle is picked, or -1.</summary>
    public static readonly StyledProperty<int> SelectedIndexProperty =
        AvaloniaProperty.Register<EqualizerCurve, int>(nameof(SelectedIndex), -1, defaultBindingMode: BindingMode.TwoWay);

    public static readonly StyledProperty<IBrush?> StrokeProperty =
        AvaloniaProperty.Register<EqualizerCurve, IBrush?>(nameof(Stroke));

    public static readonly StyledProperty<IBrush?> GridBrushProperty =
        AvaloniaProperty.Register<EqualizerCurve, IBrush?>(nameof(GridBrush));

    private int _dragging = -1;

    static EqualizerCurve()
    {
        AffectsRender<EqualizerCurve>(BandsProperty, SelectedIndexProperty, StrokeProperty, GridBrushProperty);
        FocusableProperty.OverrideDefaultValue<EqualizerCurve>(true);
    }

    public EqualizerBand[]? Bands
    {
        get => GetValue(BandsProperty);
        set => SetValue(BandsProperty, value);
    }

    public int SelectedIndex
    {
        get => GetValue(SelectedIndexProperty);
        set => SetValue(SelectedIndexProperty, value);
    }

    public IBrush? Stroke
    {
        get => GetValue(StrokeProperty);
        set => SetValue(StrokeProperty, value);
    }

    public IBrush? GridBrush
    {
        get => GetValue(GridBrushProperty);
        set => SetValue(GridBrushProperty, value);
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        Focus();
        var point = e.GetCurrentPoint(this);
        var bands = Bands ?? [];
        var hit = EqualizerGraph.HitTest(bands, point.Position, Bounds.Size);

        if (point.Properties.IsRightButtonPressed)
        {
            if (hit >= 0) Remove(hit);
        }
        else if (point.Properties.IsLeftButtonPressed)
        {
            if (hit >= 0)
            {
                SelectedIndex = hit;
                _dragging = hit;
                e.Pointer.Capture(this);
            }
            else if (e.ClickCount == 2)
            {
                // Bands first: the rows are made again when their number changes, and clear the pick.
                if (EqualizerGraph.Add(bands, point.Position, Bounds.Size) is not { } added) return;

                Bands = added;
                SelectedIndex = added.Length - 1;
            }
            else SelectedIndex = -1;
        }

        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var bands = Bands ?? [];
        var position = e.GetPosition(this);

        if (_dragging < 0)
        {
            Cursor = EqualizerGraph.HitTest(bands, position, Bounds.Size) >= 0 ? new Cursor(StandardCursorType.SizeAll) : null;
            return;
        }

        // The bands may have been changed from the rows while the button is down.
        if (_dragging >= bands.Length) return;

        var moved = EqualizerGraph.Drag(bands, _dragging, position, Bounds.Size);
        if (!moved.SequenceEqual(bands)) Bands = moved;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        _dragging = -1;
        e.Pointer.Capture(null);
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        _dragging = -1;
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        var bands = Bands ?? [];
        var hit = EqualizerGraph.HitTest(bands, e.GetPosition(this), Bounds.Size);
        if (hit < 0) return; // off the circles the wheel scrolls the page

        Bands = EqualizerGraph.Turn(bands, hit, e.Delta.Y);
        SelectedIndex = hit;
        e.Handled = true;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Key is not (Key.Delete or Key.Back) || SelectedIndex < 0 || SelectedIndex >= (Bands?.Length ?? 0)) return;

        Remove(SelectedIndex);
        e.Handled = true;
    }

    private void Remove(int index)
    {
        Bands = EqualizerGraph.Remove(Bands ?? [], index);
        SelectedIndex = -1;
    }

    public override void Render(DrawingContext context)
    {
        var (width, height) = (Bounds.Width, Bounds.Height);
        if (width <= 0 || height <= 0) return;

        context.DrawRectangle(Brushes.Transparent, null, new Rect(Bounds.Size)); // so that the empty parts get clicks

        var grid = new Pen(GridBrush, 0.3);
        void Label(string text, double x, double y) => context.DrawText(
            new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Typeface.Default, 10,
                GridBrush), new Point(x, y));

        foreach (var (frequency, text) in new[] { (100.0, "100"), (1000.0, "1k"), (10000.0, "10k") })
        {
            var x = EqualizerGraph.X(frequency, width);
            context.DrawLine(grid, new Point(x, 0), new Point(x, height));
            Label(text, x + 3, height - 13);
        }

        foreach (var (gain, text) in new[] { (12.0, "+12"), (0.0, "0"), (-12.0, "-12") })
        {
            var y = EqualizerGraph.Y(gain, height);
            context.DrawLine(grid, new Point(0, y), new Point(width, y));
            Label(text, 0, y - 13);
        }

        var bands = Bands ?? [];
        var selected = SelectedIndex >= 0 && SelectedIndex < bands.Length ? SelectedIndex : -1;

        if (selected >= 0)
        {
            // What the picked band adds by itself, down to or up to the 0 dB line.
            var shape = Curve(bands[selected..(selected + 1)], width, height, closed: true);
            using (context.PushOpacity(0.2)) context.DrawGeometry(Stroke, null, shape);
        }

        context.DrawGeometry(null, new Pen(Stroke, 2), Curve(bands, width, height, closed: false));

        for (var index = 0; index < bands.Length; index++)
        {
            if (index != selected) Node(context, bands[index], selected: false);
        }

        if (selected < 0) return;

        Node(context, bands[selected], selected: true);
        var label = new FormattedText(Describe(bands[selected]), CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            Typeface.Default, 12, Stroke);
        context.DrawText(label, new Point(width - label.Width - 4, 2));
    }

    private void Node(DrawingContext context, EqualizerBand band, bool selected)
    {
        var centre = EqualizerGraph.NodeAt(band, Bounds.Size);
        using (context.PushOpacity(band.Enabled ? 1 : 0.4))
        {
            context.DrawEllipse(Stroke, null, centre, EqualizerGraph.NodeRadius + (selected ? 2 : 0),
                EqualizerGraph.NodeRadius + (selected ? 2 : 0));
            if (selected)
                context.DrawEllipse(null, new Pen(Stroke, 1.5), centre, EqualizerGraph.NodeRadius + 6,
                    EqualizerGraph.NodeRadius + 6);
        }
    }

    private static StreamGeometry Curve(EqualizerBand[] bands, double width, double height, bool closed)
    {
        var curve = new StreamGeometry();
        using var path = curve.Open();
        var zero = EqualizerGraph.Y(0, height);
        if (closed) path.BeginFigure(new Point(0, zero), isFilled: true);

        for (var x = 0.0; x <= width; x += 2)
        {
            var point = new Point(x, EqualizerGraph.Y(
                ParametricEq.ResponseDb(bands, EqualizerGraph.FrequencyAt(x, width), SampleRate), height));
            if (x == 0 && !closed) path.BeginFigure(point, isFilled: false);
            else path.LineTo(point);
        }

        if (closed) path.LineTo(new Point(width, zero));
        path.EndFigure(isClosed: closed);
        return curve;
    }

    /// <summary>Frequency, gain and Q or slope of a band, as the rows show them.</summary>
    private static string Describe(EqualizerBand band)
    {
        var frequency = band.Frequency >= 1000
            ? Loc.Get("Audio_KHz", (band.Frequency / 1000).ToString("0.##", CultureInfo.InvariantCulture))
            : $"{band.Frequency.ToString("0.#", CultureInfo.InvariantCulture)} Hz";
        var shape = band.Type is EqualizerFilter.LowPass or EqualizerFilter.HighPass
            ? Loc.Get("Audio_BandSlopeValue", band.Slope)
            : $"Q {band.Q.ToString("0.##", CultureInfo.InvariantCulture)}";
        return ParametricEq.HasGain(band.Type)
            ? $"{frequency} · {AudioSettingsViewModel.Decibels(band.Gain)} · {shape}"
            : $"{frequency} · {shape}";
    }
}