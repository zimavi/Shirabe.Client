using System.Diagnostics;
using System.Windows.Input;

using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Platform;
using Avalonia.Threading;

using Shirabe.Audio;
using Shirabe.Client.Christmas;
using Shirabe.Client.Immersive;
using Shirabe.Client.Localization;
using Shirabe.Client.Plugins;
using Shirabe.Client.Services;
using Shirabe.Client.Studio;
using Shirabe.Client.ViewModels;
using Shirabe.Client.Views;
using Shirabe.Core.Library;
using Shirabe.Core.Lyrics;
using Shirabe.Core.Metadata;
using Shirabe.Core.Playback;
using Shirabe.Library;
using Shirabe.PluginHost;
using Shirabe.Rooms;

namespace Shirabe.Client;

public partial class App : Application
{
    private static string? _libraryPath;

    private const string SafeModeOption = "--no-plugins";

    /// <summary>
    /// Where the newest released version of a channel is asked from; the head provides it. Null: no update check.
    /// </summary>
    public Func<UpdateChannel, IReleaseSource>? UpdateSource { get; init; }

    /// <summary>
    /// The system's media controls for the main window, where the head project has to make them (Windows: its API is
    /// not there for this project). macOS is handled here, Linux by <see cref="Mpris"/>.
    /// </summary>
    public Func<Window, IMediaCentre?>? MediaCentre { get; init; }

    /// <summary>Hears of later starts, which hand over what they were asked to open. Set by the desktop head.</summary>
    public SingleInstance? Instance { get; init; }

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
#if DEBUG
        this.AttachDeveloperTools();
#endif
    }

    public override void OnFrameworkInitializationCompleted()
    {
        // Settings and custom themes live next to the library database.
        var dataFolder = Path.GetDirectoryName(Path.GetFullPath(GetLibraryPath()))!;
        var settings = AppSettings.Load(Path.Combine(dataFolder, "settings.json"));
        var usedBefore = File.Exists(GetLibraryPath()); // asked before the library is opened, which creates it

        // The language is set before anything is read that can produce a text (the theme problems below) or any view
        // exists, and follows the setting while the app runs.
        Loc.Instance.SetLanguage(settings.Language);
        settings.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(AppSettings.Language)) Loc.Instance.SetLanguage(settings.Language);
        };

        ShortcutHints.Instance.Attach(settings);

        // shortcut: the theme problems are texts made once here, so they keep the startup language until a restart
        var themes = ThemeCatalog.Load(Path.Combine(dataFolder, "themes"));

        // The date is looked at here only: the season does not begin or end while the app runs.
        var christmas = new ChristmasState(settings, DateOnly.FromDateTime(TimeProvider.System.GetLocalNow().DateTime));

        // Plugins live in the data folder too. "--no-plugins" starts the app without loading any (safe mode).
        var pluginServices = new PluginServices(ISecretStore.ForThisPlatform());
        var plugins = new PluginManager(dataFolder, pluginServices)
        {
            SafeMode = Environment.GetCommandLineArgs().Contains(SafeModeOption),
        };

        var mainViewModel = CreateMainViewModel(
            themes, new EqualizerPresetStore(Path.Combine(dataFolder, "presets")),
            (library, store) => new StudioViewModel(new FilePicker(GetMainWindow), library, store), settings,
            christmas, new PluginsSettingsViewModel(plugins, pluginServices, new FilePicker(GetMainWindow),
                new FolderPicker(GetMainWindow)), pluginServices, plugins, out var player);
        _ = new Appearance(this, settings, themes, christmas,
            mainViewModel.Player); // subscribes itself; applies the theme before any window exists
        if (mainViewModel.Player is { } playerForPlugins) pluginServices.UsePlayer(playerForPlugins);
        if (player is HibikiAudioPlayer hibiki) _ = new PluginEffects(plugins, hibiki, pluginServices.Log);
        if (player is ISoundEffects effects)
        {
            var engine = player;
            mainViewModel.Sounds = new UiSounds(effects, ReadSound, () => christmas.IsSounding,
                () => engine.State == PlaybackState.Playing, TimeProvider.System);
            mainViewModel.Sounds.Attach(mainViewModel);
        }


        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var window = new MainWindow { DataContext = mainViewModel };
            desktop.MainWindow = window;
            CompactWindows? compact = null;
            if (mainViewModel.Player is { } compactPlayer)
            {
                compact = new CompactWindows(compactPlayer, settings,
                    () => window.IsVisible && window.WindowState != WindowState.Minimized, () => ShowWindow(window),
                    // Posted: it can be asked for while the window is still busy minimizing.
                    () => Dispatcher.UIThread.Post(() =>
                    {
                        if (compactPlayer.IsMiniPlayerOpen) HideWindow(window);
                    }));
                compact.Attach(window, () =>
                {
                    var mini = new MiniPlayerWindow(mainViewModel, compact.Expand) { DataContext = compactPlayer };
                    mini.Classes.Set("motion", !settings.ReduceMotion);
                    return mini;
                }, () =>
                {
                    var lyrics = new DesktopLyricsWindow(mainViewModel);
                    lyrics.Classes.Set("motion", !settings.ReduceMotion);
                    return lyrics;
                });
            }

            var room = mainViewModel.Room;
            SetUpTray(desktop, window, mainViewModel.Player, settings, mainViewModel.ShowFromMenu, compact,
                () => Quit(desktop, room));
            if (room is not null)
            {
                // A question needs its window, also out of the tray.
                room.Asked += _ => ShowWindow(window);
                DispatcherTimer.Run(() =>
                {
                    room.Tick();
                    return true;
                }, TimeSpan.FromSeconds(1));
                // After the tray's own handler: a close that only hides the window ends no room.
                window.Closing += (_, e) =>
                {
                    if (e.Cancel || e.CloseReason != WindowCloseReason.WindowClosing || !room.HasFriends) return;
                    e.Cancel = true;
                    Quit(desktop, room);
                };
                desktop.ShutdownRequested += (_, e) =>
                {
                    if (!room.HasFriends) return;
                    e.Cancel = true;
                    Quit(desktop, room);
                };
            }

            var releases = Changelog.Embedded();
            if (releases.Count > 0
                && mainViewModel.Settings.Pages.OfType<AboutViewModel>().FirstOrDefault() is { } about)
                about.ShowWhatsNew = () => mainViewModel.ShowChangelog(releases);
            mainViewModel.ShowChangelog(
                Changelog.OnStart(settings, releases, AppVersion.Current.Version, usedBefore));

            // What a plugin says to the user, and starting the enabled plugins once the window is up (never before: a slow
            // plugin must not delay the start). They are stopped when the app closes.
            pluginServices.Notified += (_, notice) => Dispatcher.UIThread.Post(() =>
                mainViewModel.Notifications.Show(plugins.Find(notice.PluginId)?.Name ?? notice.PluginId, notice.Message));
            Dispatcher.UIThread.Post(() => _ = plugins.LoadEnabledAsync(), DispatcherPriority.Background);

            if (OperatingSystem.IsLinux() && mainViewModel.Player is { } mediaPlayer)
                // The desktop file of the Flatpak is named after its app id, that of the packages "shirabe".
                _ = new Mpris(mediaPlayer, settings,
                    Environment.GetEnvironmentVariable("FLATPAK_ID") ?? "shirabe",
                    () => ShowWindow(window),
                    // Posted, so that the reply leaves before the app does.
                    () => Dispatcher.UIThread.Post(() => Quit(desktop, mainViewModel.Room)),
                    action => Dispatcher.UIThread.Post(action, DispatcherPriority.Background)).StartAsync();

            if (mainViewModel.Player is { } controlled)
            {
                try
                {
                    if ((OperatingSystem.IsMacOS() ? new MacMediaCentre() : MediaCentre?.Invoke(window)) is { } centre)
                    {
                        _ = new MediaSession(controlled, settings, centre,
                            action => Dispatcher.UIThread.Post(action, DispatcherPriority.Background));
                        mainViewModel.SystemHandlesMediaKeys = true;
                    }
                }
                catch (Exception ex) // an extra, like MPRIS: the player works without it
                {
                    Trace.WriteLine($"The system's media controls are not available: {ex.Message}");
                }
            }

            if (mainViewModel is { Immersive: { } immersive, Player: { } shown }
                && IScreenAwake.ForThisPlatform() is { } screen)
            {
                var keeper = new ScreenAwakeKeeper(screen, immersive, shown, settings); // subscribes itself
                window.PropertyChanged += (_, e) =>
                {
                    if (e.Property == Visual.IsVisibleProperty || e.Property == Window.WindowStateProperty)
                        keeper.IsWindowShown = window.IsVisible && window.WindowState != WindowState.Minimized;
                };
            }

            // Animation styles apply under ".motion" (Styles/Controls.axaml); "Reduce motion" removes the class.
            void SyncMotion()
            {
                foreach (var open in desktop.Windows.Append(window)) open.Classes.Set("motion", !settings.ReduceMotion);
            }

            settings.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(AppSettings.ReduceMotion)) SyncMotion();
            };
            SyncMotion();

            // Once at startup, in the background; a newer release shows as a notification (Settings > Connections turns it off).
            if (UpdateSource is { } updateSource)
            {
                UpdateNotifier Notifier() => new(updateSource(settings.UpdateChannel), mainViewModel.Notifications,
                    AppVersion.Current);

                if (settings.CheckForUpdatesEnabled) _ = Notifier().CheckAsync();

                // The button works with the startup check switched off, and uses the channel as it is now.
                if (mainViewModel.Settings.Pages.OfType<ConnectionsSettingsViewModel>().FirstOrDefault() is { } connections)
                    connections.CheckForUpdatesNow = () => Notifier().CheckAsync(report: true);
            }

            // Unless Christmas mode is switched off. Not tied to the season being on: that is decided at startup, and an
            // app left running since November is still open at midnight.
            var newYear = new NewYearGreeting(mainViewModel.Notifications,
                () => settings.Christmas != ChristmasMode.Off, TimeProvider.System);
            DispatcherTimer.Run(() =>
            {
                newYear.Check();
                return true; // for as long as the app runs
            }, TimeSpan.FromSeconds(1));

            // Follows the "Discord presence" setting while the app runs.
            DiscordPresence? presence = null;

            void SyncPresence()
            {
                var wanted = settings.DiscordPresenceEnabled && DiscordPresence.ApplicationId.Length > 0 &&
                             mainViewModel.Player is not null;
                if (wanted && presence is null)
                {
                    presence = new DiscordPresence(mainViewModel.Player!, settings, new PluginCoverSource(plugins));
                    // An invite is a link like any other: the user is asked before anything is connected to.
                    presence.JoinAsked += secret => Dispatcher.UIThread.Post(async () =>
                    {
                        ShowWindow(window);
                        await OpenArgumentsAsync([InviteLink.Prefix + secret]);
                    });
                    presence.Room = room?.DiscordOffer;
                }
                else if (!wanted && presence is not null)
                {
                    presence.Dispose();
                    presence = null;
                }
            }

            settings.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(AppSettings.DiscordPresenceEnabled)) SyncPresence();
            };
            SyncPresence();
            if (room is not null)
                room.PropertyChanged += (_, e) =>
                {
                    if (e.PropertyName == nameof(RoomViewModel.DiscordOffer) && presence is not null)
                        presence.Room = room.DiscordOffer;
                };
            var session = new SessionStore(Path.Combine(dataFolder, "session.json"), settings);
            var gcLog = player is null ? null : GcLog.FromEnvironment(player); // only with SHIRABE_GC_LOG set
            var gcMode = player is null ? null : new PlaybackGcMode(player);
            desktop.Exit += (_, _) =>
            {
                session.Flush(); // before the player goes away: it reads the position
                room?.Shutdown();
                gcLog?.Dispose();
                gcMode?.Dispose();
                presence?.Dispose();
                plugins.StopAllAsync().Wait(TimeSpan.FromSeconds(5)); // the plugins' own stop calls are cut off after ten seconds each
                mainViewModel.Player?.Video?.Dispose(); // before the player whose position it reads
                player?.Dispose();
            };

            // "Open with Shirabe" / `Shirabe.Client.Desktop.exe song.mp3`, and the same from a later start while this one runs.
            // A metadata document opens in Studio; anything else is audio to play.
            async Task OpenArgumentsAsync(IReadOnlyList<string> args)
            {
                // A link comes from outside: nothing else that arrives with one is acted on.
                if (args.FirstOrDefault(arg => arg.StartsWith("shirabe:", StringComparison.OrdinalIgnoreCase)) is { } text)
                {
                    if (room is null) return;
                    mainViewModel.ShowRoomCommand.Execute(null);
                    room.OpenInvite(text);
                    return;
                }

                if (args.FirstOrDefault(arg => arg != SafeModeOption) is not { } path) return;

                if (path.EndsWith(".shirabe.json", StringComparison.OrdinalIgnoreCase))
                    await mainViewModel.OpenInStudioAsync(path);
                else if (mainViewModel.Player is { } opener) await opener.OpenAsync(path);
            }

            Dispatcher.UIThread.Post(async () =>
            {
                if (mainViewModel.Player is { } playerViewModel)
                {
                    // Bring back the last session (paused), then save changes from here on.
                    if (settings.ResumeLastSession && session.Load() is { } saved)
                        await playerViewModel.RestoreAsync(saved);
                    session.Attach(playerViewModel);
                }

                // The first argument plays instead of the restored song.
                await OpenArgumentsAsync(desktop.Args ?? []);

                Instance?.Listen(args => Dispatcher.UIThread.Post(async () =>
                {
                    ShowWindow(window);
                    await OpenArgumentsAsync(args);
                }));
            });
        }
        else if (ApplicationLifetime is IActivityApplicationLifetime singleViewFactoryApplicationLifetime)
        {
            singleViewFactoryApplicationLifetime.MainViewFactory =
                () => new MainView { DataContext = mainViewModel };
        }
        else if (ApplicationLifetime is ISingleViewApplicationLifetime singleViewPlatform)
        {
            singleViewPlatform.MainView = new MainView { DataContext = mainViewModel };
        }

        base.OnFrameworkInitializationCompleted();
    }

    /// <summary>
    /// Tray icon with Open, media controls and Quit. Closing the window hides it instead of ending the app, unless the
    /// user turned "Keep running in the tray" off and no small window is open. On macOS also the app menu and the Dock icon, which bring the
    /// window back the same way.
    /// </summary>
    private void SetUpTray(IClassicDesktopStyleApplicationLifetime desktop, Window window, PlayerViewModel? player,
        AppSettings settings, Action<bool> showSettings, CompactWindows? compact, Action quit)
    {
        if (TrayIcon.GetIcons(this)?.FirstOrDefault() is not { } tray) return;

        void SetIcon() => tray.Icon = new WindowIcon(AssetLoader.Open(
            new Uri($"avares://Shirabe.Client/Assets/{(settings.WhiteTrayIcon ? "tray-white" : "tray-color")}.png")));
        SetIcon();
        settings.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(AppSettings.WhiteTrayIcon)) SetIcon();
        };

        // Items go into the menu declared in App.axaml; replacing it (tray.Menu = new ...) crashes the macOS backend.
        if (tray.Menu is not { } menu) return;

        void Open() => ShowWindow(window);

        // Each item gets its text from a key, again whenever the language changes.
        void AddItem(string key, Action? click = null, ICommand? command = null, NativeMenu? into = null, int at = 0)
        {
            var item = new NativeMenuItem { Command = command };
            if (click is not null) item.Click += (_, _) => click();
            void SetText() => item.Header = Loc.Get(key);
            SetText();
            Loc.Instance.LanguageChanged += (_, _) => SetText();
            if (into is null) menu.Add(item);
            else into.Items.Insert(at, item);
        }

        AddItem("Tray_Open", Open);
        menu.Add(new NativeMenuItemSeparator());
        if (player is not null)
        {
            var playPause = new NativeMenuItem(player.PlayPauseText) { Command = player.TogglePlayPauseCommand };
            player.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(PlayerViewModel.PlayPauseText)) playPause.Header = player.PlayPauseText;
            };
            AddItem("Player_Previous", command: player.PreviousCommand);
            menu.Add(playPause);
            AddItem("Player_Next", command: player.NextCommand);
            menu.Add(new NativeMenuItemSeparator());

            // A checkable item that follows one of the player's switches.
            void AddSwitch(string key, string property, ICommand command, Func<bool> isOn)
            {
                var item = new NativeMenuItem { Command = command, ToggleType = MenuItemToggleType.CheckBox };
                void SetText() => item.Header = Loc.Get(key);
                SetText();
                Loc.Instance.LanguageChanged += (_, _) => SetText();
                player.PropertyChanged += (_, e) =>
                {
                    if (e.PropertyName == property) item.IsChecked = isOn();
                };
                menu.Add(item);
            }

            AddSwitch("Player_MiniPlayer", nameof(PlayerViewModel.IsMiniPlayerOpen), player.ToggleMiniPlayerCommand,
                () => player.IsMiniPlayerOpen);
            AddSwitch("Player_DesktopLyrics", nameof(PlayerViewModel.IsDesktopLyricsOpen),
                player.ToggleDesktopLyricsCommand, () => player.IsDesktopLyricsOpen);
            menu.Add(new NativeMenuItemSeparator());
        }

        AddItem("Tray_Quit", quit);
        tray.Clicked += (_, _) => Open();

        if (OperatingSystem.IsMacOS() && NativeMenu.GetMenu(this) is { } appMenu)
        {
            void OpenSettings(bool about)
            {
                Open();
                showSettings(about);
            }

            // Inserted at the top: the Hide and Quit items that are there by themselves stay last.
            AddItem("Menu_About", () => OpenSettings(true), into: appMenu, at: 0);
            appMenu.Items.Insert(1, new NativeMenuItemSeparator());
            AddItem("Menu_Settings", () => OpenSettings(false), into: appMenu, at: 2);

            // A click on the Dock icon, also while the window is hidden.
            if (this.TryGetFeature<IActivatableLifetime>() is { } activation)
                activation.Activated += (_, e) =>
                {
                    if (e.Kind == ActivationKind.Reopen) Open();
                };
        }

        // Only the user's own close (X, Alt+F4) is intercepted: Quit and OS shutdown must still end the app.
        window.Closing += (_, e) =>
        {
            // Also while a small window is open: the app goes on, and a closed window could not be shown again.
            if (e.CloseReason != WindowCloseReason.WindowClosing
                || !(settings.KeepRunningInTray || compact?.HasOpenWindow == true)) return;
            e.Cancel = true;
            HideWindow(window);
        };
    }

    // Ends the app, after asking when friends are in a room this user hosts.
    private static void Quit(IClassicDesktopStyleApplicationLifetime desktop, RoomViewModel? room)
    {
        if (room is null) desktop.Shutdown();
        else room.AskToQuit(() => desktop.Shutdown());
    }

    // A hide that waits for macOS to leave full screen; showing the window again calls it off.
    private static IDisposable? _pendingHide;

    private static void HideWindow(Window window)
    {
        if (!OperatingSystem.IsMacOS() || window.WindowState != WindowState.FullScreen)
        {
            window.Hide();
            return;
        }

        // Hiding a full-screen window on macOS leaves its space behind, black: leave full screen first.
        window.WindowState = WindowState.Normal;
        // shortcut: the animation is waited out by time; watch for windowDidExitFullScreen if a slow Mac needs it.
        _pendingHide = DispatcherTimer.RunOnce(window.Hide, TimeSpan.FromSeconds(1.5));
    }

    // Brings the window to the front, also out of the tray.
    private static void ShowWindow(Window window)
    {
        _pendingHide?.Dispose();
        window.Show();
        if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
        window.Activate();
    }

    // The app still opens without a working audio engine so the reason can be shown, e.g. a missing native library.
    private static MainViewModel CreateMainViewModel(
        ThemeCatalog themes, EqualizerPresetStore presets, Func<LocalLibrary?, IDocumentStore?, StudioViewModel> studio,
        AppSettings appSettings, ChristmasState christmas, PluginsSettingsViewModel pluginsPage,
        PluginServices pluginServices, PluginManager plugins, out IAudioPlayer? player)
    {
        try
        {
            player = new HibikiAudioPlayer();
        }
        catch (Exception ex) when (ex is DllNotFoundException or BadImageFormatException
                                       or EntryPointNotFoundException or InvalidOperationException)
        {
            player = null;
            return new MainViewModel(null, null,
                Loc.Get("Startup_AudioEngine", ex.Message));
        }

        // Downloaded videos are kept beside the library, like artwork.
        var videos = new VideoCache(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(GetLibraryPath()))!, "video"));
        var videoPlayer = new HibikiVideoPlayer(player, LocalVideoSource.Beside, videos);
        var playerViewModel = new PlayerViewModel(player, appSettings, new ReplayGainReader(), videoPlayer);
        // A build made without a Last.fm API key has no client, and so no account to sign in to.
        var lastFm = LastFmClient.FromBuild();
        var account = lastFm is null ? null : CreateLastFmAccount(lastFm);

        // Made now, not when first shown: it moves the player to the saved output device.
        var settings = new SettingsViewModel(appSettings, themes, player as IAudioOutput, playerViewModel,
            new LastFmViewModel(account, OpenInBrowser, appSettings), christmas, pluginsPage,
            new FilePicker(GetMainWindow), presets, videoPlayer, player as ICodecSupport,
            new FolderPicker(GetMainWindow), videoPlayer);

        var libraryPath = GetLibraryPath();

        // A library that cannot be opened (damaged file, locked folder...) must not stop the player from working.
        try
        {
            var library = LocalLibrary.Open(libraryPath);
            playerViewModel.SectionStore = library;
            var covers = new LinkedCovers(playerViewModel, appSettings, library, library, new PluginCoverSource(plugins));
            plugins.Changed += (_, _) => Dispatcher.UIThread.Post(covers.PluginsChanged);
            pluginServices.UseCovers(library);
            Func<TrackSummary, PropertiesViewModel> properties = track =>
                new PropertiesViewModel(library, library, track, new FilePicker(GetMainWindow), library,
                    new PluginMetadataSource(plugins));
            var songs = new SongsViewModel(library, library, new FolderPicker(GetMainWindow), playerViewModel,
                properties, new FilePicker(GetMainWindow), appSettings);
            var playlists = new PlaylistsViewModel(library, playerViewModel, properties,
                new FilePicker(GetMainWindow), library, appSettings);
            var home = new HomeViewModel(playerViewModel, null, library, library, playlists);
            // Studio writes through the player-aware store: the song that is playing is open, and a file that is open cannot be written to.
            var shell = new MainViewModel(playerViewModel, songs, null, settings: settings,
                studioFactory: () => studio(library, new PlayerAwareDocumentStore(library, playerViewModel)),
                lyricsSource: new FirstLyricsSource([new LocalLyricsSource(), new PluginLyricsSource(plugins)]),
                albums: new AlbumsViewModel(library, playerViewModel, appSettings, properties),
                artists: new ArtistsViewModel(library, playerViewModel, properties),
                playlists: playlists,
                metadata: library,
                home: home,
                rewind: new RewindViewModel(library, library, appSettings, new FilePicker(GetMainWindow),
                    new FolderPicker(GetMainWindow)));
            Dispatcher.UIThread.Post(() => _ = home.LoadAsync()); // the first page shown, once the window is up
            if (account is not null)
                StartScrobbling(new Scrobbler(playerViewModel, appSettings, account, lastFm!, library), shell);
            StartRecording(new PlayRecorder(playerViewModel, appSettings, library));
            settings.General.History = library;
            settings.General.Scanner = library;
            shell.Room = new RoomViewModel(playerViewModel, appSettings, new SongIndex(() => library.GetTracksAsync()),
                Path.Combine(Path.GetDirectoryName(Path.GetFullPath(libraryPath))!, "rooms"),
                ISecretStore.ForThisPlatform(), new FilePicker(GetMainWindow),
                action => Dispatcher.UIThread.Post(action),
                details: track => RoomDetails.ReadAsync(library, library, track));
            return shell;
        }
        catch (Exception ex)
        {
            var shell = new MainViewModel(playerViewModel, null, null,
                Loc.Get("Startup_LibraryOpen", libraryPath, ex.Message), settings,
                () => studio(null, null));
            if (account is not null)
                StartScrobbling(new Scrobbler(playerViewModel, appSettings, account, lastFm!), shell);
            return shell;
        }
    }

    private static byte[] ReadSound(UiSound sound)
    {
        using var file = AssetLoader.Open(
            new Uri($"avares://Shirabe.Client/Assets/Sounds/{sound.ToString().ToLowerInvariant()}.wav"));
        var bytes = new MemoryStream();
        file.CopyTo(bytes);
        return bytes.ToArray();
    }

    private static LastFmAccount CreateLastFmAccount(LastFmClient client)
    {
        var account = new LastFmAccount(client, ISecretStore.ForThisPlatform());
        Dispatcher.UIThread.Post(() => _ = account.LoadAsync()); // the saved session, without holding up the start
        return account;
    }

    private static void StartScrobbling(Scrobbler scrobbler, MainViewModel shell)
    {
        scrobbler.Reported += (_, report) => _ = shell.ScrobbleStatus.ShowAsync(report);
        DispatcherTimer.Run(() =>
        {
            _ = scrobbler.TickAsync();
            return true; // for as long as the app runs
        }, TimeSpan.FromSeconds(1));
    }

    private static void StartRecording(PlayRecorder recorder) =>
        DispatcherTimer.Run(() =>
        {
            _ = recorder.TickAsync();
            return true; // for as long as the app runs
        }, TimeSpan.FromSeconds(1));

    private static void OpenInBrowser(string address)
    {
        if (GetMainWindow() is { } window) LinkLauncher.Open(window, address);
    }

    // SHIRABE_LIBRARY_DB points the app at another database file (testing, portable setups); settings and themes follow it.
    // Found once per run: the first call may move the data, and every later one must agree with it.
    private static string GetLibraryPath() => _libraryPath ??=
        Environment.GetEnvironmentVariable("SHIRABE_LIBRARY_DB") is { Length: > 0 } custom
            ? custom
            : Path.Combine(DataFolder.Locate(), "library.db");

    private static TopLevel? GetMainWindow() =>
        (Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow;
}