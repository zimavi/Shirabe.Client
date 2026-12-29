using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

using Shirabe.Client.Services;
using Shirabe.Client.ViewModels;

namespace Shirabe.Client.Views;

/// <summary>What a key press means as a shortcut, the same for every window.</summary>
internal static class ShortcutKeys
{
    /// <summary>A plain key that controls move around with: a shortcut only when no control wanted it.</summary>
    public static bool IsNavigationKey(KeyEventArgs e) =>
        e.KeyModifiers is KeyModifiers.None or KeyModifiers.Shift
        && e.Key is Key.Left or Key.Right or Key.Up or Key.Down or Key.Home or Key.End or Key.PageUp or Key.PageDown
            or Key.Enter;

    /// <summary>
    /// Shortcuts for a small window: before the focused control, except for the keys controls move around with.
    /// </summary>
    /// <param name="run">Whether the action was used up.</param>
    public static void Listen(Window window, MainViewModel shell, Func<ShortcutAction, bool> run)
    {
        void Handle(KeyEventArgs e)
        {
            if (Find(e, shell) is { } action) e.Handled = run(action);
        }

        window.AddHandler(InputElement.KeyDownEvent, (_, e) =>
        {
            if (!IsNavigationKey(e) || e.Source is TopLevel) Handle(e);
        }, RoutingStrategies.Tunnel);
        window.AddHandler(InputElement.KeyDownEvent, (_, e) =>
        {
            if (IsNavigationKey(e)) Handle(e);
        });
    }

    /// <summary>The action of the press; null when it has none or the key belongs to the focused control.</summary>
    public static ShortcutAction? Find(KeyEventArgs e, MainViewModel shell)
    {
        if (e.Handled) return null;

        // Typing keeps its keys, and so does a shortcut button that is waiting for one.
        if (e.Source is TextBox or Button { DataContext: ShortcutRowViewModel { IsCapturing: true } }) return null;

        // Space presses the focused button, switch or menu item.
        if (e is { Key: Key.Space, KeyModifiers: KeyModifiers.None }
            && e.Source is Button or ComboBox or ComboBoxItem or MenuItem) return null;

        // The window can be given these keys as well; acting on both would undo itself.
        if (shell.SystemHandlesMediaKeys
            && e.Key is Key.MediaPlayPause or Key.MediaNextTrack or Key.MediaPreviousTrack) return null;

        return e.Key switch
        {
            Key.MediaPlayPause => ShortcutAction.PlayPause,
            Key.MediaNextTrack => ShortcutAction.Next,
            Key.MediaPreviousTrack => ShortcutAction.Previous,
            _ => Shortcuts.Find(shell.Settings.Settings, Shortcuts.Gesture(
                e.KeyModifiers.HasFlag(KeyModifiers.Control), e.KeyModifiers.HasFlag(KeyModifiers.Alt),
                e.KeyModifiers.HasFlag(KeyModifiers.Shift), e.KeyModifiers.HasFlag(KeyModifiers.Meta),
                e.Key.ToString())),
        };
    }
}