using System.ComponentModel;
using System.Globalization;

using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;

using Shirabe.Client.ViewModels;

namespace Shirabe.Client.Views;

public partial class LyricsView : UserControl
{
    // The menu of a line is only for a timed line of a song that can have a section. Stopped here, on the way down: the
    // menu itself cannot say, as it does not know its line yet when it opens.
    private void OnContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        if ((e.Source as Visual)?.FindAncestorOfType<Button>(includeSelf: true) is not { DataContext: LyricLineViewModel line } button
            || !button.Classes.Contains("lyric-line"))
            return;

        if (line is not { IsGap: false, Line.Start: not null } || DataContext is not LyricsViewModel { CanMarkSection: true })
            e.Handled = true;
    }

    // Not command bindings: a menu is not under this view, so it cannot reach the view model through it.
    private void OnStartSectionHere(object? sender, RoutedEventArgs e) =>
        (DataContext as LyricsViewModel)?.StartSectionAtLineCommand.Execute((sender as MenuItem)?.DataContext);

    private void OnEndSectionHere(object? sender, RoutedEventArgs e) =>
        (DataContext as LyricsViewModel)?.EndSectionAtLineCommand.Execute((sender as MenuItem)?.DataContext);

    private LyricsViewModel? _model;
    private bool _frameRequested;
    private bool _attached;

    // The wave to the current line (see LyricsWave): the rows still on their way, and the frame time it started at (taken
    // from the first frame after it was asked for).
    private readonly List<(TranslateTransform Shift, double From, int RowsBelow)> _wave = [];
    private TimeSpan? _waveStarted;
    private bool _jumpNext = true; // new lyrics are shown at once; only the move from one line to the next is animated

    public LyricsView()
    {
        InitializeComponent();
        AddHandler(ContextRequestedEvent, OnContextRequested, RoutingStrategies.Tunnel);
        DataContextChanged += (_, _) =>
        {
            if (_model is not null) _model.PropertyChanged -= OnModelChanged;
            _model = DataContext as LyricsViewModel;
            if (_model is not null) _model.PropertyChanged += OnModelChanged;
            SetBlur();
            RequestFrame();
        };

        // Scrolling by hand (wheel, touch, scroll bar, keys) stops the following.
        Scroller.AddHandler(PointerWheelChangedEvent, (_, _) => Browse(), RoutingStrategies.Tunnel);
        Scroller.AddHandler(ScrollGestureEvent, (_, _) => Browse(), RoutingStrategies.Bubble, handledEventsToo: true);
        Scroller.AddHandler(PointerPressedEvent, (_, e) =>
        {
            if ((e.Source as Visual)?.FindAncestorOfType<ScrollBar>(includeSelf: true) is not null) Browse();
        }, RoutingStrategies.Tunnel);
        Scroller.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key is Key.Up or Key.Down or Key.PageUp or Key.PageDown or Key.Home or Key.End) Browse();
        }, RoutingStrategies.Tunnel);

        Scroller.SizeChanged += (_, _) =>
        {
            _jumpNext = true;
            FitBottom();
            Dispatcher.UIThread.Post(() => KeepCurrentLineInView(), DispatcherPriority.Loaded);
        };
    }

    protected override void OnLoaded(RoutedEventArgs e)
    {
        base.OnLoaded(e);
        _attached = true;
        RequestFrame();
    }

    protected override void OnUnloaded(RoutedEventArgs e)
    {
        base.OnUnloaded(e);
        _attached = false;
    }

    // The strength is a setting, and a style cannot bind to it: it takes the effect from this resource.
    private void SetBlur()
    {
        if (_model is { } model)
            Resources["LyricBlur"] =
                Avalonia.Media.Effect.Parse(string.Create(CultureInfo.InvariantCulture, $"blur({model.BlurRadius})"));
    }

    private void OnModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(LyricsViewModel.BlurRadius)) SetBlur();

        if (e.PropertyName == nameof(LyricsViewModel.Lines))
        {
            _jumpNext = true;
            _wave.Clear(); // the rows it was moving are gone
            FitBottom();
        }

        if (e.PropertyName is nameof(LyricsViewModel.LinePosition) or nameof(LyricsViewModel.FontSize))
        {
            _jumpNext = true; // the slider moves the line with it, without a wave for every step
            FitBottom();
            Dispatcher.UIThread.Post(() => KeepCurrentLineInView(), DispatcherPriority.Loaded);
        }

        // After layout, so rows that were only just created have a position.
        if (e.PropertyName is nameof(LyricsViewModel.CurrentIndex) or nameof(LyricsViewModel.LatestIndex)
            or nameof(LyricsViewModel.Lines))
            Dispatcher.UIThread.Post(() => KeepCurrentLineInView(), DispatcherPriority.Loaded);
        if (e.PropertyName == nameof(LyricsViewModel.IsBrowsing) && _model is { IsBrowsing: false })
            Dispatcher.UIThread.Post(() => KeepCurrentLineInView(resuming: true), DispatcherPriority.Loaded);
        if (e.PropertyName == nameof(LyricsViewModel.NeedsFrames)) RequestFrame();
    }

    private void Browse()
    {
        if (_model is not { IsSynced: true } model || Scroller.Extent.Height <= Scroller.Viewport.Height) return;

        StopWave();
        model.IsBrowsing = true;
    }

    // Room under the last line, so that it too can come up to where the current line sits, and at the sides, so that the
    // current line can grow (it is 5% larger) without being cut off in a wide panel.
    private void FitBottom()
    {
        var side = Math.Max(20, Scroller.Bounds.Width * 0.04);
        LinesList.Margin = new Thickness(side, 8, side,
            _model is { IsSynced: true } model
                ? Math.Max(120, Scroller.Bounds.Height * (1 - model.LinePosition))
                : 120);
    }

    // Frames come from the display (TopLevel.RequestAnimationFrame), not from a timer: a timer at Background priority is late
    // and uneven when the UI is busy, which shows as lines and words stepping unevenly. The loop runs only while something
    // needs it: the lyrics follow a song that is playing, or a wave is under way.
    private void RequestFrame()
    {
        if (_frameRequested || !_attached || TopLevel.GetTopLevel(this) is not { } top) return;
        if (_model is not { } model || !(model.NeedsFrames || _wave.Count > 0)) return;

        _frameRequested = true;
        top.RequestAnimationFrame(OnFrame);
    }

    private void OnFrame(TimeSpan time)
    {
        _frameRequested = false;
        if (!_attached || _model is not { } model) return;

        if (model.NeedsFrames) model.Tick();
        if (_wave.Count > 0) AdvanceWave(time);
        RequestFrame();
    }

    // The current line sits as far down as the setting says; before the first line (or in plain lyrics) the text starts at the top.
    private void KeepCurrentLineInView(bool resuming = false)
    {
        if (_model is not { CurrentIndex: var index, IsBrowsing: false } model) return;

        if (index < 0 || LinesList.ContainerFromIndex(index) is not Control row)
        {
            ScrollTo(0, 0, resuming);
            return;
        }

        // From the layout, not the screen: a row on its way in a wave is not yet where it belongs.
        var middle = LinesList.Margin.Top + row.Bounds.Center.Y;
        var target = middle - Scroller.Viewport.Height * model.LinePosition;

        // While a long line holds the scrolling, the latest one is still brought into sight, though never by pushing the
        // top of the held line out.
        if (LinesList.ContainerFromIndex(model.LatestIndex) is { } latest)
            target = Math.Max(target, Math.Min(LinesList.Margin.Top + latest.Bounds.Bottom - Scroller.Viewport.Height,
                LinesList.Margin.Top + row.Bounds.Top));

        ScrollTo(Math.Max(0, target), index, resuming);
    }

    // Moves in a wave unless motion is reduced, the lyrics are new, or the line is far away (a seek; coming back from
    // scrolling by hand is always animated): then it just is there.
    private void ScrollTo(double target, int current, bool resuming)
    {
        var from = Scroller.Offset.Y;
        Scroller.Offset = new Vector(0, target);
        var moved = Scroller.Offset.Y - from; // what the scroller allowed

        var motion = TopLevel.GetTopLevel(this)?.Classes.Contains("motion") == true;
        var near = resuming || Math.Abs(moved) < Scroller.Viewport.Height * 2;
        var jump = !motion || !near || _jumpNext;
        _jumpNext = false;

        if (jump)
        {
            StopWave();
            return;
        }

        if (moved == 0) return;

        _wave.Clear();
        _waveStarted = null;
        for (var i = 0; i < LinesList.ItemCount; i++)
        {
            if (LinesList.ContainerFromIndex(i) is not { } row) continue;

            if (row.RenderTransform is not TranslateTransform shift) row.RenderTransform = shift = new TranslateTransform();
            shift.Y += moved; // held where it was (a row still on its way keeps its distance too)
            _wave.Add((shift, shift.Y, i - current));
        }

        RequestFrame();
    }

    private void StopWave()
    {
        foreach (var row in _wave) row.Shift.Y = 0;
        _wave.Clear();
    }

    private void AdvanceWave(TimeSpan time)
    {
        _waveStarted ??= time;
        var elapsed = time - _waveStarted.Value;
        foreach (var (shift, from, rowsBelow) in _wave) shift.Y = LyricsWave.Offset(from, elapsed, rowsBelow);
        if (LyricsWave.IsOver(elapsed)) StopWave();
    }
}