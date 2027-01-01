using System.ComponentModel;
using System.Text;

using DiscordRPC;

using Shirabe.Client.Plugins;
using Shirabe.Client.ViewModels;
using Shirabe.Core.Library;

namespace Shirabe.Client.Services;

/// <summary>A hosted room as Discord may offer it to others.</summary>
/// <param name="Secret">The invite link's payload: whoever Discord gives it to can ask to come in.</param>
public sealed record DiscordRoom(string PartyId, string Secret, int Count, int Max);

/// <summary>
/// Shows the song that is playing as a "Listening to" card on the user's Discord profile, and offers the room the user
/// hosts there. Does nothing if Discord is not running.
/// </summary>
public sealed class DiscordPresence : IDisposable
{
    /// <summary>Id of the "Shirabe" application in the Discord developer portal; its name is the card's header.</summary>
    public const string ApplicationId = "1574052178073755758";

    public const string PlayingId = "playing";
    public const string PausedId = "paused";
    public const string PlaylistRepeatId = "playlist_repeat";
    public const string RepeatId = "repeat";

    /// <summary>Key of the image uploaded under the application's Rich Presence assets.</summary>
    private const string FallbackImage = "main";

    /// <summary>The longest image address the Discord library takes; it throws on a longer one.</summary>
    private const int MaxImageAddress = 256;

    private readonly PlayerViewModel _player;
    private readonly AppSettings _settings;
    private readonly DiscordRpcClient _client;
    private readonly CoverLookup _covers = new();
    private readonly PluginCoverSource? _plugins;

    // What the plugins said about the last song asked about: the card is redrawn on every seek, and must not ask again.
    private (TrackSummary Track, string Asking, Task<string?> Url)? _asked;

    // Discord was told how to start this app; without that it takes no invites.
    private readonly bool _joinable;
    private DiscordRoom? _room;

    public DiscordPresence(PlayerViewModel player, AppSettings settings, PluginCoverSource? plugins = null)
    {
        _player = player;
        _settings = settings;
        _plugins = plugins;
        _client = new DiscordRpcClient(ApplicationId);
        _joinable = Register(_client);
        if (_joinable)
        {
            _client.OnJoin += (_, message) => JoinAsked?.Invoke(message.Secret);
            // Yes to whoever asks: the room itself then asks about anyone it does not know.
            _client.OnJoinRequested += (_, message) =>
            {
                if (_room is not null) _client.Respond(message, true);
            };
            _client.Subscribe(EventType.Join | EventType.JoinRequest);
        }

        _client.Initialize();
        _player.PropertyChanged += OnPlayerPropertyChanged;
        _player.Seeked += OnSeeked;
        _player.TrackLoaded += OnTrackLoaded;
        _settings.PropertyChanged += OnSettingsChanged;
        if (_player.IsPlaying) Update(); // switched on while a song is playing
    }

    /// <summary>The user accepted an invite, or was let into a room they asked to join. Off the UI thread.</summary>
    public event Action<string>? JoinAsked;

    /// <summary>The room to offer on the card; null for none.</summary>
    public DiscordRoom? Room
    {
        set
        {
            if (_room == value) return;
            _room = value;
            // A room shows a card of its own accord; without one, an empty player shows none.
            if (value is null && _player.CurrentTrack is null) _client.ClearPresence();
            else Update();
        }
    }

    // The discord-<id>:// address, with which Discord starts the app for an invite when it is not running.
    private static bool Register(DiscordRpcClient client)
    {
        var exe = Environment.GetEnvironmentVariable("APPIMAGE") ?? Environment.ProcessPath;
        // Run through "dotnet Shirabe.dll", the path is dotnet's, which is no use to Discord.
        if (exe is null || Path.GetFileNameWithoutExtension(exe).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            return false;

        try
        {
            return client.RegisterUriScheme(null, exe);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            // The library writes the registry or desktop files, each system failing in its own way.
            return false;
        }
    }

    /// <summary>Puts the room on a card. Discord takes no link button beside it.</summary>
    public static RichPresence Offer(RichPresence presence, DiscordRoom room)
    {
        presence.Party = new Party
        {
            ID = room.PartyId,
            Size = room.Count,
            Max = room.Max,
            Privacy = Party.PrivacySetting.Private,
        };
        presence.Secrets = new Secrets { JoinSecret = room.Secret };
        presence.Buttons = null;
        return presence;
    }

    public void Dispose()
    {
        _player.PropertyChanged -= OnPlayerPropertyChanged;
        _player.Seeked -= OnSeeked;
        _player.TrackLoaded -= OnTrackLoaded;
        _settings.PropertyChanged -= OnSettingsChanged;
        _client.Dispose();
    }

    private void OnSeeked(object? sender, EventArgs e) => Update();

    private void OnSettingsChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(AppSettings.PlaybackSpeed) or nameof(AppSettings.PlaybackSpeedControl)
            && _player.IsPlaying) Update();
    }

    // Switching songs while one plays leaves IsPlaying true, so nothing else would tell us. A song loaded paused (the
    // restored session) shows no card; pressing play does.
    private void OnTrackLoaded(object? sender, EventArgs e)
    {
        if (_player.IsPlaying) Update();
    }

    private void OnPlayerPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(PlayerViewModel.IsPlaying) or
            nameof(PlayerViewModel.IsRepeatActive) or
            nameof(PlayerViewModel.IsRepeatOne)) Update();
    }

    private async void Update()
    {
        // A cover the song's own metadata points to is already a public address: no need to look one up.
        var track = _player.CurrentTrack;
        if (track is not { CoverUrl: null } || !_settings.CoverLookupEnabled)
        {
            SetPresence(track?.CoverUrl);
            return;
        }

        var lookup = LookUpAsync(track, _player.Subtitle, _player.Album);
        SetPresence(lookup.IsCompletedSuccessfully ? lookup.Result : null);
        if (lookup.IsCompleted) return;

        // Show the card at once, then again with the cover once it is found (if the same song is still playing).
        var found = await lookup;
        if (found is not null && !_client.IsDisposed && _player.IsPlaying && _player.CurrentTrack == track)
            SetPresence(found);
    }

    /// <summary>The plugins first, then iTunes.</summary>
    private async Task<string?> LookUpAsync(TrackSummary track, string? artist, string? album)
    {
        if (await FromPluginsAsync(track) is { } offered) return offered;

        if (artist is null or "Unknown artist" || string.IsNullOrWhiteSpace(album)) return null;

        return await _covers.FindAsync(artist, album);
    }

    private Task<string?> FromPluginsAsync(TrackSummary track)
    {
        if (_plugins is null) return Task.FromResult<string?>(null);

        var asking = _plugins.Asking;
        if (_asked is not { } last || last.Track != track || last.Asking != asking)
            _asked = (track, asking, FirstOfferAsync(_plugins, track));
        return _asked.Value.Url;
    }

    private static async Task<string?> FirstOfferAsync(PluginCoverSource plugins, TrackSummary track)
    {
        await foreach (var offer in plugins.OffersAsync(track))
            if (offer.Url.Length <= MaxImageAddress) return offer.Url;

        return null;
    }

    private void SetPresence(string? cover)
    {
        var presence = Build(_player.Title, _player.Subtitle, _player.Album, cover, _player.IsPlaying,
            _player.IsRepeatActive, _player.IsRepeatOne,
            TimeSpan.FromSeconds(_player.PositionSeconds / _player.EffectiveSpeed),
            TimeSpan.FromSeconds(_player.DurationSeconds / _player.EffectiveSpeed),
            DateTime.UtcNow, _player.CurrentTrack?.LinkUrl, _player.CurrentTrack?.LinkLabel);
        _client.SetPresence(_joinable && _room is { } room ? Offer(presence, room) : presence);
    }

    /// <summary>Title on the first line, artist on the second, album on the third. Timestamps make the progress bar.</summary>
    public static RichPresence Build(string title, string? artist, string? album, string? coverUrl, bool isPlaying,
        bool isRepeat, bool isRepeatOne, TimeSpan position, TimeSpan duration, DateTime now, string? linkUrl = null,
        string? linkLabel = null)
    {
        var start = now - position;
        var presence = new RichPresence
        {
            Type = ActivityType.Listening,
            Details = Fit(title),
            State = Fit(artist),
            Timestamps = new Timestamps
            {
                Start = start,
                End = duration > TimeSpan.Zero && isPlaying ? start + duration : null
            },
        };

        // A cover must be a public URL (see CoverLookup); without one, show the app's own image uploaded in the portal.
        presence.Assets = new Assets
        {
            LargeImageKey = coverUrl is { Length: <= MaxImageAddress } ? coverUrl : FallbackImage,
            LargeImageText = Fit(album),
            SmallImageKey =
                isPlaying ? (isRepeatOne ? RepeatId : isRepeat ? PlaylistRepeatId : PlayingId) : PausedId,
            SmallImageText =
                isPlaying ? (isRepeatOne ? "On repeat" : isRepeat ? "Playlist on repeat" : "Playing") : "Paused"
        };

        // The link the song's metadata gives, as the card's button (Discord shows it to others, not to you). Its limits: a
        // label of up to 31 bytes, an address of up to 512 characters; a long label is cut, a long address leaves the button out.
        if (linkUrl is { Length: <= 512 } && Fit(linkLabel, 31) is { } label)
            presence.Buttons = [new Button { Label = label, Url = linkUrl }];

        return presence;
    }

    // Discord rejects fields shorter than 2 or longer than 128 bytes; the library throws on the latter.
    private static string? Fit(string? text, int maxBytes = 120)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;

        text = text.Trim();
        while (Encoding.UTF8.GetByteCount(text) > maxBytes) text = text[..^1];
        return text.Length < 2 ? text + "​" : text;
    }
}