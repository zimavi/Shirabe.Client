using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

using Shirabe.Client.Services;
using Shirabe.Client.ViewModels;

namespace Shirabe.Client.Views;

public partial class MiniPlayerWindow : Window
{
    private readonly MainViewModel _shell;
    private readonly AppSettings _settings;
    private readonly Action _expand;

    // For the XAML loader and the previewer only.
    public MiniPlayerWindow() : this(new MainViewModel(null, null, null), () => { })
    {
    }

    /// <param name="expand">Back to the main window.</param>
    public MiniPlayerWindow(MainViewModel shell, Action expand)
    {
        _shell = shell;
        _settings = shell.Settings.Settings;
        _expand = expand;
        InitializeComponent();
        ApplyPin();
        RestorePosition();

        ShortcutKeys.Listen(this, shell, RunShortcut);
    }

    private bool RunShortcut(ShortcutAction action)
    {
        if (action != ShortcutAction.MiniPlayer)
            return CompactWindows.IsPlaybackShortcut(action) && _shell.Run(action);

        Close(); // as with the X: the main window comes back if it is away
        return true;
    }

    private void RestorePosition()
    {
        if (_settings.MiniPlayerPosition is not [var x, var y]) return;

        var position = new PixelPoint(x, y);
        if (!CompactWindows.IsOnScreen(position, Screens.All.Select(screen => screen.WorkingArea))) return;

        WindowStartupLocation = WindowStartupLocation.Manual;
        Position = position;
    }

    // On closing (also when the app quits) and not on every move: each change of a setting writes the file.
    protected override void OnClosing(WindowClosingEventArgs e)
    {
        base.OnClosing(e);
        if (WindowState == WindowState.Normal) _settings.MiniPlayerPosition = [Position.X, Position.Y];
    }

    // There is no title bar: an empty part of the window moves it. Buttons and sliders take their own presses.
    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);

        // Not from a popup of this window (the volume), whose events come through here too.
        if (!e.Handled && e.GetCurrentPoint(this).Properties.IsLeftButtonPressed
                       && e.Source is Visual source && GetTopLevel(source) == this)
            BeginMoveDrag(e);
    }

    private void OnPin(object? sender, RoutedEventArgs e)
    {
        _settings.MiniPlayerPinned = !_settings.MiniPlayerPinned;
        ApplyPin();
    }

    private void ApplyPin()
    {
        Topmost = _settings.MiniPlayerPinned;
        PinButton.Classes.Set("active", _settings.MiniPlayerPinned);
    }

    private void OnExpand(object? sender, RoutedEventArgs e) => _expand();

    private void OnClose(object? sender, RoutedEventArgs e) => Close();
}