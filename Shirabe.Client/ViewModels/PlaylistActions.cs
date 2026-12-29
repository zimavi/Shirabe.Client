using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

using Shirabe.Client.Localization;
using Shirabe.Client.Services;
using Shirabe.Core.Library;

namespace Shirabe.Client.ViewModels;

/// <summary>Songs to be put at the end of a playlist.</summary>
public sealed record PlaylistAddition(PlaylistSummary Playlist, IReadOnlyList<TrackSummary> Tracks);

/// <summary>
/// "Add to playlist", the same on every page that lists songs: the playlists to offer, and what choosing one does. The
/// songs must be songs of the library.
/// </summary>
public partial class PlaylistActions : ViewModelBase
{
    private readonly IPlaylistStore _store;
    private readonly NotificationCenter _notifications;
    private readonly IFilePicker? _filePicker;
    private int _loads;

    public PlaylistActions(IPlaylistStore store, NotificationCenter notifications, IFilePicker? filePicker = null)
    {
        _filePicker = filePicker;
        _store = store;
        _notifications = notifications;

        // Both live as long as the app, so there is nothing to unsubscribe.
        store.PlaylistsChanged += (_, _) => OnUiThread(() => _ = LoadAsync());
        _ = LoadAsync();
    }

    /// <summary>All playlists by name, kept up to date, so that a menu can be filled at once.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<PlaylistSummary> Playlists { get; private set; } = [];

    /// <summary>The person wants a new playlist for some songs. The shell shows the dialog.</summary>
    public event EventHandler<PlaylistEditorViewModel>? EditorRequested;

    /// <summary>Songs were put into a new or an existing playlist; a page showing playlists is out of date.</summary>
    public event EventHandler? Added;

    private async Task LoadAsync()
    {
        var load = ++_loads;
        try
        {
            var playlists = await _store.GetPlaylistsAsync();
            if (load == _loads) Playlists = playlists; // a slower, older load must not win
        }
        catch (Exception)
        {
            // The menu keeps what it had. The Playlists page says what is wrong when it is opened.
        }
    }

    /// <summary>Adds songs; those the playlist already has are only added if the person then says so.</summary>
    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task AddAsync(PlaylistAddition? addition)
    {
        if (addition is null) return;

        var (playlist, tracks) = addition;
        IReadOnlyList<Guid> skipped;
        try
        {
            skipped = await _store.AddAsync(playlist.Id, [.. tracks.Select(t => t.RecordingId)],
                allowDuplicates: false);
        }
        catch (Exception ex)
        {
            _notifications.Show(playlist.Name, Loc.Get("Playlists_ChangeFailed", ex.Message));
            return;
        }

        if (skipped.Count < tracks.Count) Added?.Invoke(this, EventArgs.Empty);
        if (skipped.Count > 0) AskAboutDuplicates(playlist, skipped);
    }

    private void AskAboutDuplicates(PlaylistSummary playlist, IReadOnlyList<Guid> songs)
    {
        var notification = _notifications.Show(playlist.Name, Loc.Get("Playlists_AlreadyThere", songs.Count));
        notification.ActionLabel = Loc.Get("Playlists_AddAnyway");
        notification.Action = new AsyncRelayCommand(async () =>
        {
            try
            {
                await _store.AddAsync(playlist.Id, songs, allowDuplicates: true);
            }
            catch (Exception ex)
            {
                notification.Message = Loc.Get("Playlists_ChangeFailed", ex.Message);
                return;
            }

            _notifications.Dismiss(notification);
            Added?.Invoke(this, EventArgs.Empty);
        });
    }

    /// <summary>Pins songs to a smart playlist, in the order given.</summary>
    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task PinAsync(PlaylistAddition? addition)
    {
        if (addition is null) return;

        var (playlist, tracks) = addition;
        try
        {
            foreach (var track in tracks)
                await _store.SetChoiceAsync(playlist.Id, track.RecordingId, SongChoice.Pinned);
        }
        catch (Exception ex)
        {
            _notifications.Show(playlist.Name, Loc.Get("Playlists_ChangeFailed", ex.Message));
        }

        Added?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Asks for a name and creates a playlist holding these songs.</summary>
    [RelayCommand]
    private void New(IReadOnlyList<TrackSummary>? tracks)
    {
        if (tracks is null) return;

        var editor = new PlaylistEditorViewModel(_store, songs: [.. tracks.Select(t => t.RecordingId)],
            filePicker: _filePicker);
        editor.Saved += (_, _) => Added?.Invoke(this, EventArgs.Empty);
        EditorRequested?.Invoke(this, editor);
    }
}