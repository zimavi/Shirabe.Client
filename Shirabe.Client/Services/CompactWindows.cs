using Avalonia;
using Avalonia.Controls;

using Shirabe.Client.ViewModels;

namespace Shirabe.Client.Services;

/// <summary>
/// The small windows of the app: when they open by themselves, when they close, and when the main window makes way or has
/// to come back so that the person is not left without one. The compact player takes the main window's place.
/// <see cref="Attach"/> makes the real windows follow.
/// </summary>
public sealed class CompactWindows
{
    private readonly PlayerViewModel _player;
    private readonly AppSettings _settings;
    private readonly Func<bool> _isMainShown;
    private readonly Action _showMain;
    private bool _openedByMinimize;

    /// <param name="isMainShown">The main window is on screen: visible and not minimized.</param>
    public CompactWindows(PlayerViewModel player, AppSettings settings, Func<bool> isMainShown, Action showMain,
        Action hideMain)
    {
        _player = player;
        _settings = settings;
        _isMainShown = isMainShown;
        _showMain = showMain;
        // An artist pressed in the compact player is shown in the main window, so that one has to be in sight.
        _player.ArtistRequested += (_, _) => _showMain();
        _player.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(PlayerViewModel.IsMiniPlayerOpen)) return;

            if (_player.IsMiniPlayerOpen)
            {
                hideMain();
                return;
            }

            // However it was closed: the next one opened by hand is not to be closed by a restore, and the main window
            // comes back if it is away.
            _openedByMinimize = false;
            if (!_isMainShown()) _showMain();
        };
    }

    /// <summary>The shortcuts that work in a small window: the ones that control playback.</summary>
    public static bool IsPlaybackShortcut(ShortcutAction action) => action is ShortcutAction.PlayPause
        or ShortcutAction.SeekBack or ShortcutAction.SeekForward or ShortcutAction.Previous or ShortcutAction.Next
        or ShortcutAction.VolumeUp or ShortcutAction.VolumeDown or ShortcutAction.Mute or ShortcutAction.Shuffle
        or ShortcutAction.Repeat;

    /// <summary>
    /// A remembered window position that can still be used: a bit of the window's top, where it can be dragged, is on a
    /// screen. False after its monitor was unplugged.
    /// </summary>
    public static bool IsOnScreen(PixelPoint position, IEnumerable<PixelRect> screens) =>
        screens.Any(screen => screen.Contains(position + new PixelPoint(100, 20)));

    public bool HasOpenWindow => _player.IsMiniPlayerOpen || _player.IsDesktopLyricsOpen;

    public void MainMinimized()
    {
        if (!_settings.MiniPlayerOnMinimize || _player.IsMiniPlayerOpen) return;

        _player.IsMiniPlayerOpen = true;
        _openedByMinimize = true;
    }

    public void MainRestored()
    {
        if (_openedByMinimize) _player.IsMiniPlayerOpen = false;
    }

    /// <summary>The compact player's button back to the main window.</summary>
    public void Expand()
    {
        _showMain();
        _player.IsMiniPlayerOpen = false;
    }

    /// <summary>
    /// The desktop lyrics were closed from their own window, not by a toggle elsewhere (the tray must not bring the main
    /// window up).
    /// </summary>
    public void LyricsClosedByUser()
    {
        _player.IsDesktopLyricsOpen = false;
        if (!_isMainShown() && !_player.IsMiniPlayerOpen) _showMain();
    }

    /// <summary>Opens and closes the small windows with their switches, and watches the main window.</summary>
    public void Attach(Window main, Func<Window> createMini, Func<Window> createLyrics)
    {
        Follow(nameof(PlayerViewModel.IsDesktopLyricsOpen), () => _player.IsDesktopLyricsOpen, createLyrics,
            LyricsClosedByUser);
        Follow(nameof(PlayerViewModel.IsMiniPlayerOpen), () => _player.IsMiniPlayerOpen, createMini,
            () => _player.IsMiniPlayerOpen = false);

        main.PropertyChanged += (_, e) =>
        {
            if (e.Property != Window.WindowStateProperty) return;

            var (before, now) = e.GetOldAndNewValue<WindowState>();
            if (now == WindowState.Minimized) MainMinimized();
            else if (before == WindowState.Minimized) MainRestored();
        };
    }

    private void Follow(string property, Func<bool> isOpen, Func<Window> create, Action closedByUser)
    {
        Window? window = null;
        _player.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != property) return;

            if (isOpen() && window is null)
            {
                var opened = window = create();
                opened.Closing += (_, closing) =>
                {
                    // Still the current one: the person closed it. Quit and OS shutdown say so in the reason.
                    if (window != opened) return;
                    window = null;
                    if (closing.CloseReason == WindowCloseReason.WindowClosing) closedByUser();
                };
                opened.Show();
            }
            else if (!isOpen() && window is { } shown)
            {
                window = null;
                shown.Close();
            }
        };
    }
}