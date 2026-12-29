using System.ComponentModel;

using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;

using Shirabe.Client.Services;
using Shirabe.Client.ViewModels;

namespace Shirabe.Client.Views;

public partial class DesktopLyricsWindow : Window
{
    private readonly MainViewModel _shell;
    private readonly AppSettings _settings;
    private readonly LyricsViewModel? _lyrics;
    private bool _frameRequested;

    // For the XAML loader and the previewer only.
    public DesktopLyricsWindow() : this(new MainViewModel(null, null, null))
    {
    }

    public DesktopLyricsWindow(MainViewModel shell)
    {
        _shell = shell;
        _settings = shell.Settings.Settings;
        _lyrics = shell.DesktopLyrics;
        InitializeComponent();
        DataContext = _lyrics;
        Song.DataContext = shell.Player;
        ApplyTextSize();
        RestorePlace();

        ShortcutKeys.Listen(this, shell, action =>
            CompactWindows.IsPlaybackShortcut(action) && shell.Run(action));

        // Both outlive the window: let go of them when it closes.
        _settings.PropertyChanged += OnSettingChanged;
        if (_lyrics is not null) _lyrics.PropertyChanged += OnLyricsChanged;
        Closed += (_, _) =>
        {
            _settings.PropertyChanged -= OnSettingChanged;
            if (_lyrics is not null) _lyrics.PropertyChanged -= OnLyricsChanged;
        };
        Opened += (_, _) => RequestFrame();
    }

    private void OnSettingChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(AppSettings.DesktopLyricsTextSize)) ApplyTextSize();
    }

    private void ApplyTextSize()
    {
        var size = Math.Clamp(_settings.DesktopLyricsTextSize, 14, 48); // whatever the file says
        Card.SetValue(FontSizeProperty, size);
        Resources["DesktopLyricsSide"] = size * 0.7;
    }

    private void OnLyricsChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(LyricsViewModel.NeedsFrames)) RequestFrame();
    }

    // Frames from the display while the song plays, as in LyricsView.
    private void RequestFrame()
    {
        if (_frameRequested || _lyrics is not { NeedsFrames: true }) return;

        _frameRequested = true;
        RequestAnimationFrame(_ =>
        {
            _frameRequested = false;
            if (!IsVisible || _lyrics is not { NeedsFrames: true }) return;

            _lyrics.Tick();
            RequestFrame();
        });
    }

    // Dragging an edge would fix the height too; it goes back to following the text.
    protected override void OnResized(WindowResizedEventArgs e)
    {
        base.OnResized(e);
        if (e.Reason == WindowResizeReason.User)
            Dispatcher.UIThread.Post(() => SizeToContent = SizeToContent.Height);
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!e.Handled && e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) BeginMoveDrag(e);
    }

    private void RestorePlace()
    {
        if (_settings.DesktopLyricsPlace is not [var x, var y, var width]) return;

        if (width >= MinWidth) Width = width;
        var position = new PixelPoint((int)x, (int)y);
        if (!CompactWindows.IsOnScreen(position, Screens.All.Select(screen => screen.WorkingArea))) return;

        WindowStartupLocation = WindowStartupLocation.Manual;
        Position = position;
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        base.OnClosing(e);
        if (WindowState == WindowState.Normal)
            _settings.DesktopLyricsPlace = [Position.X, Position.Y, Bounds.Width];
    }

    private void OnClose(object? sender, RoutedEventArgs e) => Close();
}