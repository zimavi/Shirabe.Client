using System.Collections.Specialized;

using Shirabe.Client.ViewModels;
using Shirabe.Core.Playback;

namespace Shirabe.Client.Christmas;

/// <summary>The moments that have a sound; each is also the name of its file in Assets/Sounds, in lower case.</summary>
public enum UiSound
{
    Navigate,
    Toggle,
    Add,
    Notify,
}

/// <summary>
/// The sounds of the interface in Christmas mode: few, quiet, and none at all over music.
/// </summary>
/// <param name="load">Reads the WAV file of a sound; asked once for each.</param>
/// <param name="enabled">Whether the sounds are wanted now (see <see cref="ChristmasState.IsSounding"/>).</param>
public sealed class UiSounds(
    ISoundEffects effects,
    Func<UiSound, byte[]> load,
    Func<bool> enabled,
    Func<bool> musicPlaying,
    TimeProvider time)
{
    // One action can raise several moments at once, such as a song added and the notification saying so.
    private static readonly TimeSpan Gap = TimeSpan.FromMilliseconds(80);

    private readonly Dictionary<UiSound, byte[]> _files = [];
    private long? _last;

    public void Play(UiSound sound)
    {
        if (!enabled() || musicPlaying()) return;
        if (_last is { } last && time.GetElapsedTime(last) < Gap) return;

        _last = time.GetTimestamp();
        if (!_files.TryGetValue(sound, out var file)) _files[sound] = file = load(sound);
        effects.PlayEffect(file);
    }

    /// <summary>
    /// Sounds for what happens in the shell from now on; clicks on switches are reported by the view. Both live as long
    /// as the app.
    /// </summary>
    public void Attach(MainViewModel shell)
    {
        shell.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MainViewModel.CurrentPage)) Play(UiSound.Navigate);
        };
        shell.Notifications.Items.CollectionChanged += (_, e) =>
        {
            if (e.Action == NotifyCollectionChangedAction.Add) Play(UiSound.Notify);
        };
        if (shell.PlaylistActions is { } playlists) playlists.Added += (_, _) => Play(UiSound.Add);
        if (shell.Player is { } player) player.Queued += (_, _) => Play(UiSound.Add);
    }
}