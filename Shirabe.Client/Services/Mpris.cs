using System.ComponentModel;
using System.Diagnostics;

using Shirabe.Client.ViewModels;
using Shirabe.Core.Library;
using Shirabe.Core.Playback;

using Tmds.DBus;

namespace Shirabe.Client.Services;

// The D-Bus interfaces of https://specifications.freedesktop.org/mpris-spec/latest/. Public because the library
// generates the code that serves them at run time. The property classes only describe them for introspection.

[DBusInterface("org.mpris.MediaPlayer2", PropertyType = typeof(MprisRootProperties))]
public interface IMprisRoot : IDBusObject
{
    Task RaiseAsync();
    Task QuitAsync();
    Task<object> GetAsync(string prop);
    Task<IDictionary<string, object>> GetAllAsync();
    Task SetAsync(string prop, object val);
    Task<IDisposable> WatchPropertiesAsync(Action<PropertyChanges> handler);
}

[DBusInterface("org.mpris.MediaPlayer2.Player", PropertyType = typeof(MprisPlayerProperties))]
public interface IMprisPlayer : IDBusObject
{
    Task NextAsync();
    Task PreviousAsync();
    Task PauseAsync();
    Task PlayPauseAsync();
    Task StopAsync();
    Task PlayAsync();
    Task SeekAsync(long offset);
    Task SetPositionAsync(ObjectPath trackId, long position);
    Task OpenUriAsync(string uri);
    Task<IDisposable> WatchSeekedAsync(Action<long> handler, Action<Exception>? onError = null);
    Task<object> GetAsync(string prop);
    Task<IDictionary<string, object>> GetAllAsync();
    Task SetAsync(string prop, object val);
    Task<IDisposable> WatchPropertiesAsync(Action<PropertyChanges> handler);
}

[Dictionary]
public sealed class MprisRootProperties
{
    [Property(Access = PropertyAccess.Read)] public bool CanQuit;
    [Property(Access = PropertyAccess.Read)] public bool CanRaise;
    [Property(Access = PropertyAccess.Read)] public bool HasTrackList;
    [Property(Access = PropertyAccess.Read)] public string? Identity;
    [Property(Access = PropertyAccess.Read)] public string? DesktopEntry;
    [Property(Access = PropertyAccess.Read)] public string[]? SupportedUriSchemes;
    [Property(Access = PropertyAccess.Read)] public string[]? SupportedMimeTypes;
}

[Dictionary]
public sealed class MprisPlayerProperties
{
    [Property(Access = PropertyAccess.Read)] public string? PlaybackStatus;
    [Property(Access = PropertyAccess.ReadWrite)] public string? LoopStatus;
    [Property(Access = PropertyAccess.ReadWrite)] public double Rate;
    [Property(Access = PropertyAccess.ReadWrite)] public bool Shuffle;
    [Property(Access = PropertyAccess.Read)] public IDictionary<string, object>? Metadata;
    [Property(Access = PropertyAccess.ReadWrite)] public double Volume;
    [Property(Access = PropertyAccess.Read)] public long Position;
    [Property(Access = PropertyAccess.Read)] public double MinimumRate;
    [Property(Access = PropertyAccess.Read)] public double MaximumRate;
    [Property(Access = PropertyAccess.Read)] public bool CanGoNext;
    [Property(Access = PropertyAccess.Read)] public bool CanGoPrevious;
    [Property(Access = PropertyAccess.Read)] public bool CanPlay;
    [Property(Access = PropertyAccess.Read)] public bool CanPause;
    [Property(Access = PropertyAccess.Read)] public bool CanSeek;
    [Property(Access = PropertyAccess.Read)] public bool CanControl;
}

/// <summary>
/// Shows the player to Linux desktops over MPRIS: media panels, media keys and tools such as playerctl. Everything
/// here runs on the UI thread; the connection delivers incoming calls there.
/// </summary>
public sealed class Mpris : IMprisRoot, IMprisPlayer
{
    private const string BusNamePrefix = "org.mpris.MediaPlayer2.";
    private static readonly ObjectPath Root = new("/org/mpris/MediaPlayer2");

    private readonly PlayerViewModel _player;
    private readonly string _desktopEntry;
    private readonly Action _raise;
    private readonly Action _quit;
    private readonly Action<Action> _later;
    private IDictionary<string, object> _published;
    private Action<PropertyChanges>? _propertiesChanged;
    private Action<long>? _seeked;
    private Connection? _connection;
    private bool _pending;
    private bool _jumped;

    /// <param name="desktopEntry">Name of the installed .desktop file, from which desktops take the icon.</param>
    /// <param name="later">
    /// Runs an action after what the UI thread is doing now: the player changes its properties one by one, and only
    /// the finished state may be sent.
    /// </param>
    public Mpris(PlayerViewModel player, AppSettings settings, string desktopEntry, Action raise, Action quit,
        Action<Action> later)
    {
        _player = player;
        _desktopEntry = desktopEntry;
        _raise = raise;
        _quit = quit;
        _later = later;
        _published = PlayerProperties();

        _player.PropertyChanged += OnPlayerPropertyChanged;
        _player.Seeked += (_, _) => Jumped();
        // A repeated song looks unchanged, so the desktop also has to be told where it now is.
        _player.TrackLoaded += (_, _) => Jumped();
        settings.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(AppSettings.PlaybackSpeed) or nameof(AppSettings.PlaybackSpeedControl))
                Changed();
        };
    }

    ObjectPath IDBusObject.ObjectPath => Root;

    /// <summary>
    /// Puts the player on the session bus, for as long as the app runs. Does nothing when there is no bus. Call on the
    /// UI thread.
    /// </summary>
    public async Task StartAsync()
    {
        try
        {
            var connection = new Connection(new ClientConnectionOptions(Address.Session!)
            {
                SynchronizationContext = SynchronizationContext.Current,
            });
            await connection.ConnectAsync();
            await connection.RegisterObjectAsync(this);

            // Under Flatpak only a name made from the app id may be taken, and the desktop file is named after it too.
            var name = BusNamePrefix + _desktopEntry;
            try
            {
                await connection.RegisterServiceAsync(name, ServiceRegistrationOptions.None);
            }
            catch (InvalidOperationException) // another Shirabe has it
            {
                await connection.RegisterServiceAsync($"{name}.instance{Environment.ProcessId}",
                    ServiceRegistrationOptions.None);
            }

            _connection = connection; // kept for as long as this object, which the player's events keep alive
        }
        catch (Exception ex) // an extra: whatever goes wrong with the bus, the player has to keep working
        {
            Trace.WriteLine($"MPRIS is not available: {ex.Message}");
        }
    }

    Task IMprisRoot.RaiseAsync()
    {
        _raise();
        return Task.CompletedTask;
    }

    Task IMprisRoot.QuitAsync()
    {
        _quit();
        return Task.CompletedTask;
    }

    Task<object> IMprisRoot.GetAsync(string prop) => Task.FromResult(RootProperties()[prop]);

    Task<IDictionary<string, object>> IMprisRoot.GetAllAsync() => Task.FromResult(RootProperties());

    Task IMprisRoot.SetAsync(string prop, object val) => Task.CompletedTask; // nothing there can be set

    // The root properties never change.
    Task<IDisposable> IMprisRoot.WatchPropertiesAsync(Action<PropertyChanges> handler) =>
        Task.FromResult<IDisposable>(new Subscription(() => { }));

    public Task NextAsync() =>
        _player.NextCommand.CanExecute(null) ? _player.NextCommand.ExecuteAsync(null) : Task.CompletedTask;

    public Task PreviousAsync() =>
        _player.PreviousCommand.CanExecute(null) ? _player.PreviousCommand.ExecuteAsync(null) : Task.CompletedTask;

    public Task PauseAsync()
    {
        _player.Pause();
        return Task.CompletedTask;
    }

    public Task PlayPauseAsync()
    {
        if (_player.TogglePlayPauseCommand.CanExecute(null)) _player.TogglePlayPauseCommand.Execute(null);
        return Task.CompletedTask;
    }

    public Task StopAsync()
    {
        _player.Stop();
        Changed(); // from paused to stopped changes no property of the player
        return Task.CompletedTask;
    }

    public Task PlayAsync()
    {
        _player.Play();
        return Task.CompletedTask;
    }

    public Task SeekAsync(long offset)
    {
        if (!CanSeek) return Task.CompletedTask;

        var seconds = _player.EnginePosition.TotalSeconds + offset / 1e6;
        if (seconds > _player.DurationSeconds) return NextAsync(); // what the specification asks for

        _player.SeekTo(TimeSpan.FromSeconds(Math.Max(0, seconds)));
        return Task.CompletedTask;
    }

    public Task SetPositionAsync(ObjectPath trackId, long position)
    {
        // The id guards against a request made for the song before this one.
        if (CanSeek && trackId == TrackId(_player.CurrentTrack!) &&
            position >= 0 && position / 1e6 <= _player.DurationSeconds)
            _player.SeekTo(TimeSpan.FromSeconds(position / 1e6));
        return Task.CompletedTask;
    }

    /// <summary>Plays a local file, like dropping it on the window. Other addresses are ignored.</summary>
    public Task OpenUriAsync(string uri) =>
        uri.StartsWith("file://", StringComparison.OrdinalIgnoreCase) &&
        Uri.TryCreate(uri, UriKind.Absolute, out var file) && !file.IsUnc
            ? _player.OpenAsync(file.LocalPath)
            : Task.CompletedTask;

    public Task<IDisposable> WatchSeekedAsync(Action<long> handler, Action<Exception>? onError = null)
    {
        _seeked = handler;
        return Task.FromResult<IDisposable>(new Subscription(() => _seeked = null));
    }

    Task<object> IMprisPlayer.GetAsync(string prop) => Task.FromResult(PlayerProperties()[prop]);

    Task<IDictionary<string, object>> IMprisPlayer.GetAllAsync() => Task.FromResult(PlayerProperties());

    // Rate is only reported: the speed is changed in the app.
    Task IMprisPlayer.SetAsync(string prop, object val)
    {
        switch (prop, val)
        {
            case ("Volume", double volume) when double.IsFinite(volume):
                _player.Volume = Math.Clamp(volume, 0, 1);
                break;
            case ("Shuffle", bool shuffle) when shuffle != _player.IsShuffleOn:
                _player.ToggleShuffleCommand.Execute(null);
                break;
            case ("LoopStatus", "None"):
                _player.SetRepeat(RepeatMode.Off);
                break;
            case ("LoopStatus", "Track"):
                _player.SetRepeat(RepeatMode.One);
                break;
            case ("LoopStatus", "Playlist"):
                _player.SetRepeat(RepeatMode.All);
                break;
        }

        return Task.CompletedTask;
    }

    Task<IDisposable> IMprisPlayer.WatchPropertiesAsync(Action<PropertyChanges> handler)
    {
        _propertiesChanged = handler;
        return Task.FromResult<IDisposable>(new Subscription(() => _propertiesChanged = null));
    }

    private bool CanSeek => _player.HasMedia && _player.DurationSeconds > 0;

    private void OnPlayerPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        // Not the position, which changes all the time: desktops ask for it, and are told when it jumps.
        if (e.PropertyName is nameof(PlayerViewModel.IsPlaying) or nameof(PlayerViewModel.HasMedia)
            or nameof(PlayerViewModel.CurrentTrack) or nameof(PlayerViewModel.ArtworkPath)
            or nameof(PlayerViewModel.DurationSeconds) or nameof(PlayerViewModel.Volume)
            or nameof(PlayerViewModel.IsShuffleOn) or nameof(PlayerViewModel.Repeat))
            Changed();
    }

    private void Jumped()
    {
        _jumped = true;
        Changed();
    }

    private void Changed()
    {
        if (_pending) return;
        _pending = true;
        _later(Publish);
    }

    private void Publish()
    {
        _pending = false;
        var now = PlayerProperties();
        var changed = now.Where(p => p.Key != "Position" && !Same(p.Value, _published[p.Key])).ToArray();
        _published = now;
        if (changed.Length > 0) _propertiesChanged?.Invoke(new PropertyChanges(changed));

        if (!_jumped) return;
        _jumped = false;
        _seeked?.Invoke((long)now["Position"]);
    }

    private static bool Same(object a, object b) => (a, b) switch
    {
        (IDictionary<string, object> x, IDictionary<string, object> y) =>
            x.Count == y.Count && x.All(p => y.TryGetValue(p.Key, out var other) && Same(p.Value, other)),
        (string[] x, string[] y) => x.SequenceEqual(y),
        _ => a.Equals(b),
    };

    private IDictionary<string, object> RootProperties() => new Dictionary<string, object>
    {
        ["CanQuit"] = true,
        ["CanRaise"] = true,
        ["HasTrackList"] = false,
        ["Identity"] = "Shirabe",
        ["DesktopEntry"] = _desktopEntry,
        ["SupportedUriSchemes"] = new[] { "file" },
        // The types the .desktop file names.
        ["SupportedMimeTypes"] = new[]
        {
            "audio/mpeg", "audio/flac", "audio/x-flac", "audio/ogg", "audio/opus", "audio/x-wav", "audio/mp4",
            "audio/aac",
        },
    };

    private IDictionary<string, object> PlayerProperties()
    {
        var speed = _player.EffectiveSpeed;
        var hasMedia = _player.HasMedia;
        return new Dictionary<string, object>
        {
            ["PlaybackStatus"] = !hasMedia ? "Stopped" : _player.State.ToString(), // the enum has the same words
            ["LoopStatus"] = _player.Repeat switch
            {
                RepeatMode.One => "Track",
                RepeatMode.All => "Playlist",
                _ => "None",
            },
            ["Rate"] = speed,
            ["Shuffle"] = _player.IsShuffleOn,
            ["Metadata"] = Metadata(),
            ["Volume"] = _player.Volume,
            ["Position"] = (long)_player.EnginePosition.TotalMicroseconds,
            // The specification wants 1 inside the range.
            ["MinimumRate"] = Math.Min(1, speed),
            ["MaximumRate"] = Math.Max(1, speed),
            // shortcut: true with nothing before or after in the queue, like the app's own buttons
            ["CanGoNext"] = hasMedia,
            ["CanGoPrevious"] = hasMedia,
            ["CanPlay"] = hasMedia,
            ["CanPause"] = hasMedia,
            ["CanSeek"] = CanSeek,
            ["CanControl"] = true,
        };
    }

    private IDictionary<string, object> Metadata()
    {
        var metadata = new Dictionary<string, object>();
        if (_player.CurrentTrack is not { } track) return metadata;

        metadata["mpris:trackid"] = TrackId(track);
        metadata["xesam:title"] = track.Title;
        metadata["xesam:url"] = track.MediaUri;
        if (_player.DurationSeconds > 0) metadata["mpris:length"] = (long)(_player.DurationSeconds * 1e6);
        if (!string.IsNullOrWhiteSpace(track.Album)) metadata["xesam:album"] = track.Album;

        string[] artists = track.Artists.Count > 0
            ? [.. track.Artists.Select(artist => artist.Name)]
            : track.Artist is { } name && name != PlayerViewModel.DroppedFileArtist
                ? [name]
                : [];
        if (artists.Length > 0) metadata["xesam:artist"] = artists;

        // The cached picture; without one, the address the song's metadata names, which the desktop may then fetch.
        var art = _player.ArtworkPath is { } path
            ? new Uri(Path.GetFullPath(path)).AbsoluteUri
            : track.CoverUrl;
        if (art is not null) metadata["mpris:artUrl"] = art;

        return metadata;
    }

    private static ObjectPath TrackId(TrackSummary track) => new($"/app/shirabe/track/{track.RecordingId:N}");

    private sealed class Subscription(Action end) : IDisposable
    {
        public void Dispose() => end();
    }
}