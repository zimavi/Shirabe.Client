using System.Windows.Input;

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

using Shirabe.Client.Christmas;
using Shirabe.Client.Immersive;
using Shirabe.Client.Localization;
using Shirabe.Client.Services;
using Shirabe.Client.Studio;
using Shirabe.Core.Library;
using Shirabe.Core.Lyrics;
using Shirabe.Core.Metadata;

namespace Shirabe.Client.ViewModels;

/// <summary>The application shell: which page is showing, plus the player that outlives page changes.</summary>
public partial class MainViewModel : ViewModelBase
{
    private readonly HomeViewModel _home;
    private readonly Func<StudioViewModel>? _studioFactory;
    private StudioViewModel? _studio;

    // Where the person was each time a link took them to an artist or an album, so that "back" can return there.
    private readonly Stack<Place> _history = new();

    private sealed record Place(ViewModelBase Page, string? Artist, AlbumSummary? Album, Guid? Playlist);

    /// <param name="player">Null when the audio engine could not start.</param>
    /// <param name="songs">Null when the music library could not be opened.</param>
    /// <param name="startupError">Why the audio engine could not start, shown instead of the shell.</param>
    /// <param name="libraryNotice">Why the music library could not be opened, shown on the Home page.</param>
    /// <param name="settings">Null in tests: the settings page then works on defaults that are not saved.</param>
    /// <param name="studioFactory">Builds Studio when it is first opened, so listeners who never open it pay nothing. Null: no Studio.</param>
    /// <param name="lyricsSource">Where lyrics come from. Null: the lyrics panel always says there are none.</param>
    /// <param name="albums">Null when the music library could not be opened.</param>
    /// <param name="artists">Null when the music library could not be opened.</param>
    /// <param name="playlists">Null when the music library could not be opened.</param>
    /// <param name="metadata">The person's own fields, for immersive mode. Null when the library could not be opened.</param>
    public MainViewModel(PlayerViewModel? player, SongsViewModel? songs, string? startupError,
        string? libraryNotice = null,
        SettingsViewModel? settings = null, Func<StudioViewModel>? studioFactory = null,
        ILyricsSource? lyricsSource = null, AlbumsViewModel? albums = null, ArtistsViewModel? artists = null,
        PlaylistsViewModel? playlists = null, IMetadataStore? metadata = null, HomeViewModel? home = null, RewindViewModel? rewind = null)
    {
        Rewind = rewind;
        Settings = settings ?? new SettingsViewModel(new AppSettings(), new ThemeCatalog([], []));
        Lyrics = player is null ? null : new LyricsViewModel(player, lyricsSource, Settings.Settings);
        DesktopLyrics = player is null ? null : new LyricsViewModel(player, lyricsSource, Settings.Settings);
        Immersive = player is null ? null : new ImmersiveViewModel(player, lyricsSource, Settings.Settings, metadata);
        _studioFactory = studioFactory;
        Player = player;
        Songs = songs;
        Albums = albums;
        Artists = artists;
        Playlists = playlists;
        StartupError = startupError;
        _home = home ?? new HomeViewModel(player, libraryNotice);
        _home.PlaylistRequested += async (_, playlist) =>
            await ShowPlaylistAsync(new SidebarPlaylist(playlist.Id, playlist.Name));
        _home.AlbumRequested += async (_, album) => await ShowAlbumAsync(album);
        _home.AddFolderRequested += async (_, _) =>
        {
            await ShowSongsAsync(); // the Songs page shows how the scan goes
            Songs!.AddFolderCommand.Execute(null);
        };
        _home.RewindRequested += async (_, _) => await ShowRewindAsync();
        CurrentPage = _home;

        if (rewind is not null)
            rewind.HistorySettingsRequested += (_, _) =>
            {
                ShowSettings();
                Settings.SelectedPage = Settings.General;
            };

        Settings.General.RescanRequested += async (_, folder) =>
        {
            if (Songs is null) return;
            await ShowSongsAsync(); // the Songs page shows how the scan goes
            await Songs.RescanAsync(folder);
        };

        if (player is not null)
            player.PropertyChanged += async (_, e) =>
            {
                // A song is in the history by the time the next one starts.
                if (e.PropertyName == nameof(PlayerViewModel.CurrentTrack) && CurrentPage == _home)
                    await _home.LoadAsync();
            };

        if (playlists is not null)
        {
            playlists.EditorRequested += (_, editor) => OpenDialog(editor);
            playlists.DialogRequested += (_, dialog) => OpenDialog(dialog);
            playlists.Reported += (_, notice) => Notifications.Show(notice.Title, notice.Message);
            PlaylistActions = new PlaylistActions(playlists.Store, Notifications, playlists.FilePicker);
            PlaylistActions.EditorRequested += (_, editor) => OpenDialog(editor);
            PlaylistActions.Added += async (_, _) =>
            {
                if (CurrentPage == playlists) await playlists.LoadAsync(); // elsewhere it loads when it opens
            };

            PlaylistActions.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(ViewModels.PlaylistActions.Playlists)) ListInSidebar();
            };
            playlists.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(PlaylistsViewModel.OpenPlaylist)) MarkSidebar();
            };
            ListInSidebar();
        }

        if (player is not null)
        {
            player.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(PlayerViewModel.IsLyricsOpen)) ShowSideLyrics();
                if (e.PropertyName == nameof(PlayerViewModel.IsDesktopLyricsOpen))
                    DesktopLyrics!.IsActive = player.IsDesktopLyricsOpen;
            };
            Immersive!.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName != nameof(ImmersiveViewModel.IsOpen)) return;
                if (Immersive.IsOpen) Rewind?.CloseStoryCommand.Execute(null); // the slides would hide it
                ShowSideLyrics();
            };
        }

        if (player is not null)
            player.AudioSettingsRequested += (_, _) =>
            {
                Immersive?.Close();
                Settings.SelectedPage = Settings.Pages.OfType<AudioSettingsViewModel>().Single();
                CurrentPage = Settings;
            };

        foreach (var page in new SongPageViewModel?[] { songs, albums, artists, playlists }.OfType<SongPageViewModel>())
        {
            page.PlaylistActions = PlaylistActions;
            // A document of a song that the person wants to edit goes to Studio.
            if (studioFactory is not null)
                page.EditInStudioRequested += (_, request) => OpenEditorInStudio(request);
            page.ArtistRequested += async (_, name) => await ShowArtistAsync(name);
            page.AlbumRequested += async (_, album) => await ShowAlbumAsync(album);
        }

        if (player is not null)
            player.ArtistRequested += async (_, name) => await ShowArtistAsync(name);
    }

    /// <summary>Shows what changed in these releases, newest first, in a dialog. Nothing happens for none.</summary>
    public void ShowChangelog(IReadOnlyList<ChangelogRelease> releases)
    {
        if (releases.Count > 0) OpenDialog(new ChangelogViewModel(releases));
    }

    /// <summary>Shows an artist whose name was pressed. Nothing happens without a library.</summary>
    public async Task ShowArtistAsync(string name)
    {
        if (Artists is null) return;

        Immersive?.Close();
        if (CurrentPage == Artists && string.Equals(Artists.OpenArtist?.Name, name, StringComparison.OrdinalIgnoreCase))
            return;

        _history.Push(Here());
        Artists.Return = ReturnAsync;
        CurrentPage = Artists;
        await Artists.ShowAsync(name);
    }

    private async Task ShowAlbumAsync(AlbumSummary album)
    {
        if (Albums is null) return;

        _history.Push(Here());
        Albums.Return = ReturnAsync;
        CurrentPage = Albums;
        await Albums.ShowAsync(album);
    }

    private async Task ShowRewindAsync()
    {
        if (Rewind is null) return;

        _history.Push(Here());
        Rewind.Return = ReturnAsync;
        CurrentPage = Rewind;
        await Rewind.LoadAsync();
    }

    // Under immersive mode the side panel cannot be seen, so its lyrics do nothing.
    private void ShowSideLyrics() => Lyrics!.IsActive = Player!.IsLyricsOpen && !Immersive!.IsOpen;

    private void ListInSidebar()
    {
        var playlists = PlaylistActions?.Playlists ?? [];
        // Most changes of songs change nothing here, and building the entries anew would drop the keyboard focus.
        if (playlists.Select(p => (p.Id, p.Name, p.ArtworkPath, p.IsSmart))
            .SequenceEqual(SidebarPlaylists.Select(p => (p.Id, p.Name, p.ArtworkPath, p.IsSmart)))) return;

        SidebarPlaylists = [.. playlists.Select(p => new SidebarPlaylist(p.Id, p.Name, p.ArtworkPath, p.IsSmart))];
        MarkSidebar();
    }

    // One entry of the sidebar is marked at a time: the open playlist's own, or else "Playlists".
    private void MarkSidebar()
    {
        var shown = CurrentPage == Playlists ? Playlists?.OpenSummary?.Id : null;
        foreach (var entry in SidebarPlaylists) entry.IsSelected = entry.Id == shown;
        OnPropertyChanged(nameof(IsPlaylistsSelected));
    }

    partial void OnCurrentPageChanged(ViewModelBase value)
    {
        if (value != Rewind) Rewind?.CloseStoryCommand.Execute(null); // the slides cover the whole window
        MarkSidebar();
    }

    // Questions that come by themselves wait their turn: they must not replace a dialog the user is working in.
    private readonly List<DialogViewModel> _waiting = [];

    private void OpenWhenFree(DialogViewModel dialog)
    {
        dialog.Closed += (_, _) => _waiting.Remove(dialog);
        _waiting.Add(dialog);
        OpenWaiting();
    }

    private void OpenWaiting()
    {
        if (Dialog is not null || _waiting is not [var next, ..]) return;

        _waiting.RemoveAt(0);
        OpenDialog(next);
    }

    partial void OnDialogChanged(DialogViewModel? value)
    {
        if (value is null) OpenWaiting();
    }

    private void OpenDialog(DialogViewModel dialog)
    {
        dialog.Closed += (_, _) => Dialog = null;
        Dialog = dialog;
    }

    private Place Here() =>
        new(CurrentPage, Artists?.OpenArtist?.Name, Albums?.OpenAlbum, Playlists?.OpenSummary?.Id);

    private async Task ReturnAsync()
    {
        if (!_history.TryPop(out var place)) return;

        // The page being left closes what the link had opened, unless it is also where the person returns to.
        if (CurrentPage != place.Page)
        {
            if (CurrentPage == Albums) Albums!.Close();
            if (CurrentPage == Artists) Artists!.Close();
            if (CurrentPage == Playlists) Playlists!.Close();
        }

        if (CurrentPage is SongPageViewModel left) left.Return = null;
        if (place.Page is SongPageViewModel to) to.Return = _history.Count > 0 ? ReturnAsync : null;
        CurrentPage = place.Page;

        if (place.Page == Albums) await Albums!.ShowAsync(place.Album);
        else if (place.Page == Artists) await Artists!.ShowAsync(place.Artist);
        else if (place.Page == Playlists) await Playlists!.ShowAsync(place.Playlist);
        else if (place.Page == Songs) await Songs!.LoadAsync();
        else if (place.Page == _home) await _home.LoadAsync();
    }

    // The sidebar starts a new path: what links led through is forgotten.
    private void ForgetHistory()
    {
        Immersive?.Close(); // the person is going to a page, so it has to be seen
        _history.Clear();
        if (Albums is not null) Albums.Return = null;
        if (Artists is not null) Artists.Return = null;
        if (Playlists is not null) Playlists.Return = null;
    }

    private void OpenEditorInStudio(StudioEditRequest request)
    {
        var studio = GetStudio();
        CurrentPage = studio;
        studio.OpenEditor(request.Document.Json, request.Song,
            $"Editing the {request.Document.Layer} document of \"{request.Song.Title}\"");
    }

    public PlayerViewModel? Player { get; }

    /// <summary>Listening together; null when there is no player or library. Set once, before the window is made.</summary>
    public RoomViewModel? Room
    {
        get;
        set
        {
            field = value;
            if (value is null) return;
            value.Asked += OpenWhenFree;
            value.Told += text => Notifications.Show(Loc.Get("Nav_Room"), text);
        }
    }

    public bool HasRoom => Room is not null;

    public bool IsRoomSelected => CurrentPage is RoomViewModel;

    public SongsViewModel? Songs { get; }

    public AlbumsViewModel? Albums { get; }

    public ArtistsViewModel? Artists { get; }

    public PlaylistsViewModel? Playlists { get; }

    /// <summary>The recap of what was listened to; null when the library could not be opened.</summary>
    public RewindViewModel? Rewind { get; }

    /// <summary>"Add to playlist"; null when there are no playlists.</summary>
    public PlaylistActions? PlaylistActions { get; }

    /// <summary>Every playlist, by name, for the sidebar.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<SidebarPlaylist> SidebarPlaylists { get; private set; } = [];

    /// <summary>The dialog shown over the whole shell, or null.</summary>
    [ObservableProperty]
    public partial DialogViewModel? Dialog { get; private set; }

    /// <summary>The lyrics panel's content; null when there is no player.</summary>
    public LyricsViewModel? Lyrics { get; }

    /// <summary>The lyrics of the desktop window: looked up and followed only while it is open.</summary>
    public LyricsViewModel? DesktopLyrics { get; }

    public SettingsViewModel Settings { get; }

    /// <summary>Immersive mode; null when there is no player.</summary>
    public ImmersiveViewModel? Immersive { get; }

    /// <summary>The sounds of Christmas mode; null when the player cannot play them.</summary>
    public UiSounds? Sounds { get; set; }

    /// <summary>Messages over the bottom right of the shell (a new version is available...).</summary>
    public NotificationCenter Notifications { get; } = new();

    /// <summary>The short message in the title bar about the last scrobble.</summary>
    public ScrobbleStatusViewModel ScrobbleStatus { get; } = new();

    public string? StartupError { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsHomeSelected), nameof(IsSongsSelected), nameof(IsSettingsSelected),
        nameof(IsStudioSelected), nameof(IsAlbumsSelected), nameof(IsArtistsSelected), nameof(IsPlaylistsSelected),
        nameof(IsRoomSelected))]
    public partial ViewModelBase CurrentPage { get; set; }

    public bool IsHomeSelected => CurrentPage is HomeViewModel or RewindViewModel;

    public bool IsSongsSelected => CurrentPage is SongsViewModel;

    public bool IsAlbumsSelected => CurrentPage is AlbumsViewModel;

    public bool IsArtistsSelected => CurrentPage is ArtistsViewModel;

    /// <summary>The Playlists page is shown, and not a playlist that has its own entry in the sidebar.</summary>
    public bool IsPlaylistsSelected =>
        CurrentPage is PlaylistsViewModel && !SidebarPlaylists.Any(p => p.IsSelected);

    public bool IsSettingsSelected => CurrentPage is SettingsViewModel;

    public bool IsStudioSelected => CurrentPage is StudioViewModel;

    public bool HasStudio => _studioFactory is not null;

    public bool HasLibrary => Songs is not null;

    public bool HasAlbums => Albums is not null;

    public bool HasArtists => Artists is not null;

    public bool HasPlaylists => Playlists is not null;

    /// <summary>Set when the media keys arrive through the system's media controls.</summary>
    public bool SystemHandlesMediaKeys { get; set; }

    private const double SeekSeconds = 5;
    private const double VolumeStep = 0.05;

    /// <summary>Does what a keyboard shortcut stands for. False without a player: there is no shell to act on.</summary>
    public bool Run(ShortcutAction action)
    {
        if (Player is not { }) return false;

        switch (action)
        {
            case ShortcutAction.SeekBack: Player.SeekBy(-SeekSeconds); break;
            case ShortcutAction.SeekForward: Player.SeekBy(SeekSeconds); break;
            case ShortcutAction.VolumeUp: Player.ChangeVolume(VolumeStep); break;
            case ShortcutAction.VolumeDown: Player.ChangeVolume(-VolumeStep); break;
            // Outside immersive mode the key is not used up.
            case ShortcutAction.FullScreen:
                if (Immersive is not { IsOpen: true }) return false;
                Immersive.ToggleFullScreenCommand.Execute(null);
                break;
            // Immersive mode has panels of its own.
            case ShortcutAction.Lyrics when Immersive is { IsOpen: true }:
                Immersive.ToggleLyricsCommand.Execute(null);
                break;
            case ShortcutAction.Queue when Immersive is { IsOpen: true }:
                Immersive.ToggleQueueCommand.Execute(null);
                break;
            // Not waited for: a refusal shows in the player bar.
            case ShortcutAction.SectionStart or ShortcutAction.SectionEnd:
                _ = Player.MarkSectionHereAsync(action == ShortcutAction.SectionStart);
                break;
            default:
                ICommand command = action switch
                {
                    ShortcutAction.PlayPause => Player.TogglePlayPauseCommand,
                    ShortcutAction.Previous => Player.PreviousCommand,
                    ShortcutAction.Next => Player.NextCommand,
                    ShortcutAction.Mute => Player.ToggleMuteCommand,
                    ShortcutAction.Shuffle => Player.ToggleShuffleCommand,
                    ShortcutAction.Repeat => Player.CycleRepeatCommand,
                    ShortcutAction.Lyrics => Player.ToggleLyricsCommand,
                    ShortcutAction.Queue => Player.ToggleQueueCommand,
                    ShortcutAction.SectionToggle => Player.ToggleSectionCommand,
                    ShortcutAction.Immersive => Immersive!.ToggleCommand,
                    ShortcutAction.MiniPlayer => Player.ToggleMiniPlayerCommand,
                    ShortcutAction.Home => ShowHomeCommand,
                    ShortcutAction.Songs => ShowSongsCommand,
                    ShortcutAction.Albums => ShowAlbumsCommand,
                    ShortcutAction.Artists => ShowArtistsCommand,
                    ShortcutAction.Playlists => ShowPlaylistsCommand,
                    ShortcutAction.Studio => ShowStudioCommand,
                    ShortcutAction.Settings => ShowSettingsCommand,
                    _ => throw new ArgumentOutOfRangeException(nameof(action)),
                };
                if (command.CanExecute(null)) command.Execute(null); // Execute alone does not ask
                break;
        }

        return true;
    }

    /// <summary>Closes the queue or lyrics panel; false when neither was open.</summary>
    public bool ClosePanel()
    {
        if (Player is null || !(Player.IsQueueOpen || Player.IsLyricsOpen)) return false;
        Player.IsQueueOpen = Player.IsLyricsOpen = false;
        return true;
    }

    /// <summary>
    /// Escape: closes the shell's dialog, else immersive mode, else the queue or lyrics panel, else leaves the open album,
    /// artist or playlist, or the grid of everything added. False when there was none of these.
    /// </summary>
    public bool GoBack()
    {
        if (Dialog is { } dialog)
        {
            dialog.CancelCommand.Execute(null);
            return true;
        }

        if (Immersive is { IsOpen: true })
        {
            Immersive.Close();
            return true;
        }

        if (Rewind is { Story: not null })
        {
            Rewind.CloseStoryCommand.Execute(null);
            return true;
        }

        if (ClosePanel()) return true;
        if (CurrentPage is SongsViewModel { IsConfirmingRemoval: true } songs)
        {
            songs.CancelRemoveCommand.Execute(null);
            return true;
        }

        // Not from under an open dialog (it handles Escape itself when it has the focus).
        ICommand? back = CurrentPage switch
        {
            AlbumsViewModel { IsAlbumOpen: true, Properties: null } albums => albums.BackCommand,
            ArtistsViewModel { IsArtistOpen: true, Properties: null } artists => artists.BackCommand,
            PlaylistsViewModel { IsPlaylistOpen: true, Properties: null } playlists => playlists.BackCommand,
            HomeViewModel { ShowsAllAdded: true } home => home.HideAllAddedCommand,
            RewindViewModel rewind => rewind.BackCommand,
            _ => null,
        };
        back?.Execute(null);
        return back is not null;
    }

    /// <summary>
    /// Files and folders dropped on the window are added to the library and played; anything else is only played.
    /// </summary>
    public async Task DropAsync(IReadOnlyList<string> paths)
    {
        if (paths.Count == 0) return;

        if (Songs is not null && SongsViewModel.CanImport(paths))
        {
            await ShowSongsAsync(); // the Songs page shows how the adding goes
            await Songs.DropAsync(paths);
        }
        else if (Player is not null)
        {
            await Player.OpenAsync(paths[0]);
        }
    }

    [RelayCommand]
    private async Task ShowHomeAsync()
    {
        ForgetHistory();
        _home.ShowsAllAdded = false;
        CurrentPage = _home;
        await _home.LoadAsync();
    }

    /// <summary>
    /// "Settings" and "About" of the macOS menu bar: leaves immersive mode for the page. An open dialog stays.
    /// </summary>
    public void ShowFromMenu(bool about)
    {
        if (Dialog is not null) return;

        Immersive?.Close();
        ShowSettings();
        if (about) Settings.SelectedPage = Settings.Pages.OfType<AboutViewModel>().Single();
    }

    [RelayCommand]
    private void ShowSettings()
    {
        ForgetHistory();
        CurrentPage = Settings;
        _ = Settings.General.LoadFoldersAsync(); // says so itself when it fails
    }

    [RelayCommand(CanExecute = nameof(HasRoom))]
    private void ShowRoom()
    {
        ForgetHistory();
        CurrentPage = Room!;
    }

    [RelayCommand(CanExecute = nameof(HasStudio))]
    private void ShowStudio()
    {
        ForgetHistory();
        CurrentPage = GetStudio();
    }

    /// <summary>Shows a metadata document in Studio: a <c>.shirabe.json</c> the app was asked to open.</summary>
    public async Task OpenInStudioAsync(string path)
    {
        if (_studioFactory is null) return;

        var studio = GetStudio();
        Immersive?.Close();
        CurrentPage = studio;
        await studio.OpenPathAsync(path);
    }

    private StudioViewModel GetStudio() => _studio ??= _studioFactory!();

    /// <summary>Comes back to where the person was; asked for while already there, shows the list of albums.</summary>
    [RelayCommand(CanExecute = nameof(HasAlbums))]
    private async Task ShowAlbumsAsync()
    {
        ForgetHistory();
        if (CurrentPage == Albums) Albums!.Close();
        CurrentPage = Albums!;
        await Albums!.LoadAsync();
    }

    /// <summary>Like <see cref="ShowAlbumsAsync"/>, for artists.</summary>
    [RelayCommand(CanExecute = nameof(HasArtists))]
    private async Task ShowArtistsAsync()
    {
        ForgetHistory();
        if (CurrentPage == Artists) Artists!.Close();
        CurrentPage = Artists!;
        await Artists!.LoadAsync();
    }

    /// <summary>Like <see cref="ShowAlbumsAsync"/>, for playlists.</summary>
    [RelayCommand(CanExecute = nameof(HasPlaylists))]
    private async Task ShowPlaylistsAsync()
    {
        ForgetHistory();
        if (CurrentPage == Playlists) Playlists!.Close();
        CurrentPage = Playlists!;
        await Playlists!.LoadAsync();
    }

    /// <summary>The sidebar's "New playlist": asks for the name over the page shown, then shows the new playlist.</summary>
    [RelayCommand(CanExecute = nameof(HasPlaylists))]
    private void CreatePlaylist()
    {
        Playlists!.NewCommand.Execute(null); // opens the dialog, and remembers what to open once it is saved
        if (Dialog is PlaylistEditorViewModel dialog)
            dialog.Saved += (_, _) =>
            {
                ForgetHistory();
                CurrentPage = Playlists;
            };
    }

    /// <summary>Goes straight to a playlist chosen in the sidebar.</summary>
    [RelayCommand]
    private async Task ShowPlaylistAsync(SidebarPlaylist? playlist)
    {
        if (playlist is null || Playlists is null) return;

        ForgetHistory();
        CurrentPage = Playlists;
        await Playlists.ShowAsync(playlist.Id);
    }

    [RelayCommand(CanExecute = nameof(HasLibrary))]
    private async Task ShowSongsAsync()
    {
        ForgetHistory();
        CurrentPage = Songs!;
        await Songs!.LoadAsync(); // always fresh: cheap, and picks up scans and files that went missing
    }
}