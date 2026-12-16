using System.ComponentModel;

using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;

namespace Shirabe.Client.Immersive;

/// <summary>The window side of immersive mode: the keyboard focus, full screen, and fading when idle.</summary>
public partial class ImmersiveView : UserControl
{
    private ImmersiveViewModel? _model;
    private Window? _window;
    private IInputElement? _focusBefore;
    private WindowState _stateBefore;
    private bool _wentFullScreen; // this view asked for it, so it takes it back on leaving

    public ImmersiveView()
    {
        InitializeComponent();
        WatchInput();
        SizeChanged += (_, _) => FitNowPlaying();
        Panels.SizeChanged += (_, _) => FitLyrics();
        DataContextChanged += (_, _) =>
        {
            if (_model is not null)
            {
                _model.PropertyChanging -= OnModelChanging;
                _model.PropertyChanged -= OnModelChanged;
            }

            _model = DataContext as ImmersiveViewModel;
            if (_model is null) return;

            _model.PropertyChanging += OnModelChanging;
            _model.PropertyChanged += OnModelChanged;
            FitLyrics();
            FitNowPlaying();
        };
    }

    // Over a video the column has the whole width, for the caption; the title and controls keep theirs.
    private void FitNowPlaying()
    {
        var width = ImmersiveLayout.NowPlayingWidth(Bounds.Height);
        Info.MaxWidth = width;
        NowPlaying.MaxWidth = _model is { IsVideoShown: true } ? double.PositiveInfinity : width;

        var scale = ImmersiveLayout.CaptionScale(Bounds.Height);
        CaptionScale.LayoutTransform = new ScaleTransform(scale, scale);
    }

    private void FitLyrics()
    {
        if (_model is not null && Panels.Bounds.Height > 0)
            _model.Lyrics.FittedFontSize =
                ImmersiveLayout.LyricsTextSize(Panels.Bounds.Width, Panels.Bounds.Height);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _window = TopLevel.GetTopLevel(this) as Window;
        if (_window is not null) _window.PropertyChanged += OnWindowChanged;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        if (_window is not null) _window.PropertyChanged -= OnWindowChanged;
        _window = null;
    }

    // Read before the change: once it is made, the shell is disabled and may have lost the focus.
    private void OnModelChanging(object? sender, PropertyChangingEventArgs e)
    {
        if (e.PropertyName == nameof(ImmersiveViewModel.IsOpen) && _model is { IsOpen: false })
            _focusBefore = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement();
    }

    private void OnModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_model is not { } model) return;

        if (e.PropertyName == nameof(ImmersiveViewModel.IsFullScreen)) ApplyFullScreen(model.IsFullScreen);
        if (e.PropertyName == nameof(ImmersiveViewModel.IsVideoShown))
        {
            FitNowPlaying();
            Centre(model.IsIdle);
        }
        if (e.PropertyName != nameof(ImmersiveViewModel.IsOpen)) return;

        StartOrStopIdle(model.IsOpen);

        if (model.IsOpen)
        {
            model.IsFullScreen = _window?.WindowState == WindowState.FullScreen;
        }
        else if (_wentFullScreen)
        {
            model.IsFullScreen = false;
        }

        // Posted: the bindings that enable this view, or the shell again, have to run first.
        Dispatcher.UIThread.Post(() =>
        {
            if (model.IsOpen) Focus();
            else _focusBefore?.Focus();
        }, DispatcherPriority.Loaded);
    }

    private void ApplyFullScreen(bool fullScreen)
    {
        if (_window is not { } window || fullScreen == (window.WindowState == WindowState.FullScreen)) return;

        if (fullScreen)
        {
            _stateBefore = window.WindowState;
            _wentFullScreen = true;
            window.WindowState = WindowState.FullScreen;
        }
        else
        {
            window.WindowState = _wentFullScreen ? _stateBefore : WindowState.Normal;
            _wentFullScreen = false;
        }
    }

    // The window manager can leave (or enter) full screen on its own.
    private void OnWindowChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property != Window.WindowStateProperty || _model is not { } model) return;

        var state = (WindowState)e.NewValue!;
        if (state == WindowState.Minimized) return; // it comes back as it was

        model.IsFullScreen = state == WindowState.FullScreen;
        if (!model.IsFullScreen) _wentFullScreen = false;
    }
}