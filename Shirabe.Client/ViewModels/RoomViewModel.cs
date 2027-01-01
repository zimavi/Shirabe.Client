using System.ComponentModel;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;

using Avalonia.Media.Imaging;

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

using Shirabe.Client.Localization;
using Shirabe.Client.Services;
using Shirabe.Core.Library;
using Shirabe.Rooms;

namespace Shirabe.Client.ViewModels;

public enum RoomStage
{
    Out,
    Joining,
    Member,
    Host,
}

public sealed record PermissionOption(RoomPermission Level, string Name);

public sealed record QualityOption(RoomQuality Value, string Name);

/// <summary>One person in the room, as the list shows them.</summary>
public sealed class RoomMemberRow(
    MemberInfo info,
    Bitmap? picture,
    IReadOnlyList<PermissionOption> options,
    RoomViewModel? manager)
{
    public int Id { get; } = info.Id;
    public string Name { get; } = info.Nickname;
    public Bitmap? Picture { get; } = picture;
    public IReadOnlyList<PermissionOption> Options { get; } = options;
    public string PermissionName => Permission.Name;

    /// <summary>The host may change this one; never the host's own line.</summary>
    public bool CanManage => manager is not null && Id != 0;

    public bool ShowsPermission => !CanManage;

    public PermissionOption Permission
    {
        get => Options.First(o => o.Level == info.Permission);
        set
        {
            // The list also sets this back while it is rebuilt.
            if (value is not null && value.Level != info.Permission) manager?.SetPermission(Id, value.Level);
        }
    }

    public void Kick() => manager?.Kick(Id);

    public void Block() => manager?.Block(Id);
}

/// <summary>
/// The Room page: this user's profile, opening and joining a room, and who is in it. One room at a time.
/// Use it on the UI thread.
/// </summary>
public sealed partial class RoomViewModel : ViewModelBase
{
    private const string IdentityName = "room-identity";
    private static readonly TimeSpan ConnectFor = TimeSpan.FromSeconds(30);

    private readonly PlayerViewModel _player;
    private readonly AppSettings _settings;
    private readonly SongIndex _songs;
    private readonly Func<TrackSummary, Task<SongDetails?>>? _details;
    private readonly ISecretStore? _secrets;
    private readonly IFilePicker? _files;
    private readonly Action<Action> _post;
    private readonly Func<int, Task<RouterPort?>> _openPort;
    private readonly string _pictureFile;
    private readonly Lazy<FriendList> _friends;
    private readonly Dictionary<string, Bitmap?> _bitmaps = [];

    private byte[]? _picture;
    private CancellationTokenSource? _joining;
    private RoomMemberSession? _session;
    private RoomMemberPlayer? _member;
    private RoomHostSession? _host;
    private RoomHostPlayer? _hostPlayer;
    private (PendingJoin Who, ConfirmViewModel Dialog)? _asking;
    private ConfirmViewModel? _quitting;
    private RouterPort? _routerPort;

    public RoomViewModel(PlayerViewModel player, AppSettings settings, SongIndex songs, string folder,
        ISecretStore? secrets, IFilePicker? files, Action<Action> post,
        Func<int, Task<RouterPort?>>? openPort = null,
        Func<TrackSummary, Task<SongDetails?>>? details = null)
    {
        _details = details;
        _openPort = openPort ?? RouterPort.OpenAsync;
        _player = player;
        _settings = settings;
        _songs = songs;
        _secrets = secrets;
        _files = files;
        _post = post;
        _friends = new Lazy<FriendList>(() => new FriendList(folder));
        _pictureFile = Path.Combine(folder, "me.png");
        _picture = ReadPicture();
        OwnPicture = ProfilePicture.Load(_picture);

        settings.PropertyChanged += OnSettingsChanged;
        Loc.Instance.LanguageChanged += (_, _) => Refresh();
        Refresh();
    }

    /// <summary>A question for the user, to show over whatever page is open.</summary>
    public event Action<ConfirmViewModel>? Asked;

    /// <summary>A short message for the user.</summary>
    public event Action<string>? Told;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsOut), nameof(IsJoining), nameof(IsInRoom), nameof(IsHost), nameof(IsMember))]
    public partial RoomStage Stage { get; private set; }

    public bool IsOut => Stage == RoomStage.Out;
    public bool IsJoining => Stage == RoomStage.Joining;
    public bool IsInRoom => Stage is RoomStage.Member or RoomStage.Host;
    public bool IsHost => Stage == RoomStage.Host;
    public bool IsMember => Stage == RoomStage.Member;

    public string Nickname
    {
        get => _settings.RoomNickname;
        set => _settings.RoomNickname = value.Trim();
    }

    /// <summary>As typed; the box takes 0 to 65535, and empty is 0: a random port.</summary>
    public decimal? Port
    {
        get => _settings.RoomPort;
        set => _settings.RoomPort = (int)Math.Clamp(value ?? 0, 0, ushort.MaxValue);
    }

    public bool Streaming
    {
        get => _settings.RoomStreaming;
        set => _settings.RoomStreaming = value;
    }

    [ObservableProperty] public partial IReadOnlyList<QualityOption> Qualities { get; private set; } = [];

    public QualityOption? Quality
    {
        get => Qualities.FirstOrDefault(q => q.Value == _settings.RoomQuality);
        set
        {
            if (value is not null) _settings.RoomQuality = value.Value;
        }
    }

    public bool UseInternet
    {
        get => _settings.RoomUseInternet;
        set => _settings.RoomUseInternet = value;
    }

    public bool OpenRouterPort
    {
        get => _settings.RoomOpenPort;
        set => _settings.RoomOpenPort = value;
    }

    public string StunServers
    {
        get => _settings.RoomStunServers;
        set => _settings.RoomStunServers = value.Trim();
    }

    public string BuiltInStunServers { get; } = string.Join('\n', Stun.BuiltIn);

    public string DhtNodes
    {
        get => _settings.RoomDhtNodes;
        set => _settings.RoomDhtNodes = value.Trim();
    }

    public string BuiltInDhtNodes { get; } = string.Join('\n', Stun.DhtNodes(""));

    private InternetLookup? Lookup() =>
        UseInternet ? new InternetLookup(Stun.Servers(StunServers), Stun.DhtNodes(DhtNodes)) : null;

    public IReadOnlyList<int> Sizes { get; } = Enumerable.Range(2, RoomLimits.MaxMembers - 1).ToList();

    public int Size
    {
        get => _settings.RoomSize;
        set => _settings.RoomSize = value;
    }

    [ObservableProperty] public partial IReadOnlyList<PermissionOption> Permissions { get; private set; } = [];

    public PermissionOption? DefaultPermission
    {
        get => Permissions.FirstOrDefault(o => o.Level == _settings.RoomPermission);
        set
        {
            if (value is not null) _settings.RoomPermission = value.Level;
        }
    }

    [ObservableProperty] public partial Bitmap? OwnPicture { get; private set; }

    /// <summary>A link pasted here, for systems where clicking one does not reach the app.</summary>
    [ObservableProperty] public partial string LinkText { get; set; } = "";

    /// <summary>The link of the room this user hosts.</summary>
    [ObservableProperty] public partial string? Invite { get; private set; }

    /// <summary>What the Discord card may offer: this user's open room, if they want it there.</summary>
    [ObservableProperty] public partial DiscordRoom? DiscordOffer { get; private set; }

    public bool DiscordInvite
    {
        get => _settings.RoomDiscordInvite;
        set => _settings.RoomDiscordInvite = value;
    }

    partial void OnInviteChanged(string? value) => UpdateDiscordOffer();

    private void UpdateDiscordOffer() =>
        DiscordOffer = _settings.RoomDiscordInvite && _host is { } host && InviteLink.TryParse(Invite, out var link)
            ? new DiscordRoom(Convert.ToHexString(link.RoomHash), link.Payload, host.Members.Count,
                host.Settings.Size)
            : null;

    /// <summary>What went wrong with the last thing asked for.</summary>
    [ObservableProperty] public partial string? Problem { get; private set; }

    [ObservableProperty] public partial IReadOnlyList<RoomMemberRow> Members { get; private set; } = [];

    /// <summary>The current song is not in this member's library, and the host is not sending it.</summary>
    [ObservableProperty] public partial bool IsSongMissing { get; private set; }

    /// <summary>The current song is on its way from the host.</summary>
    [ObservableProperty] public partial bool IsSongArriving { get; private set; }

    /// <summary>What this member hears is a smaller copy from the host.</summary>
    [ObservableProperty] public partial bool IsSongCompressed { get; private set; }

    /// <summary>Someone other than this user is in the room they host.</summary>
    public bool HasFriends => _host?.Members.Count > 1;

    [RelayCommand]
    private async Task OpenRoomAsync()
    {
        if (!NicknameIsSet()) return;
        await LeaveAsync();

        var hostPlayer = new RoomHostPlayer(_player, _songs, details: _details);
        var host = new RoomHostSession(hostPlayer, _friends.Value, new RoomProfile(Nickname, _picture), RoomNow(),
            _post);
        try
        {
            host.Start(_settings.RoomPort);
        }
        catch (IOException)
        {
            hostPlayer.Dispose();
            await host.DisposeAsync();
            Problem = Loc.Get("Room_PortTaken", _settings.RoomPort);
            return;
        }

        (_host, _hostPlayer) = (host, hostPlayer);
        host.Changed += OnHostChanged;
        Stage = RoomStage.Host;
        Refresh();

        var lookup = Lookup();
        // Both at once: the link waits for the slower one only.
        var asked = lookup is null ? Task.FromResult<IPEndPoint?>(null) : host.FindPublicAddressAsync(lookup.Stun);
        var opening = OpenRouterPort ? _openPort(host.Port) : Task.FromResult<RouterPort?>(null);
        var seen = await asked;
        var opened = await opening;
        if (_host != host) // closed meanwhile
        {
            if (opened is not null) await opened.CloseAsync();
            return;
        }

        _routerPort = opened;
        if (OpenRouterPort && opened is null) Problem = Loc.Get("Room_NoRouterPort");
        // The router's word is better than a STUN server's: this one is open to anyone.
        seen = opened?.Outside ?? seen;
        var local = RoomAddresses.Local();
        var picked = RoomAddresses.Pick(local, host.Port);
        Invite = host.Invite(RoomAddresses.WithPublic(seen, picked)).ToString();
        if (lookup is not null)
        {
            var all = RoomAddresses.Pick(local, host.Port, RoomAddresses.MaxListed);
            _ = host.AdvertiseAsync(RoomAddresses.WithPublic(seen, all, RoomAddresses.MaxListed), lookup.Dht);
        }
    }

    [RelayCommand]
    private void JoinLink() => OpenInvite(LinkText);

    /// <summary>A link arrived, clicked or pasted: nothing is connected to before the user says so.</summary>
    public void OpenInvite(string text)
    {
        if (!InviteLink.TryParse(text.Trim(), out var invite))
        {
            Told?.Invoke(Loc.Get("Room_BadLink"));
            return;
        }

        var question = Loc.Get(Stage switch
        {
            RoomStage.Host => "Room_JoinClosesYours",
            RoomStage.Member => "Room_JoinLeaves",
            _ => "Room_JoinQuestion",
        });
        var dialog = new ConfirmViewModel(Loc.Get("Room_JoinTitle"), question, Loc.Get("Room_Join"),
            Loc.Get("Common_Cancel"));
        dialog.Closed += async (_, _) =>
        {
            if (dialog.Accepted) await JoinAsync(invite);
        };
        Asked?.Invoke(dialog);
    }

    public async Task JoinAsync(InviteLink invite)
    {
        if (!NicknameIsSet())
        {
            LinkText = invite.ToString(); // for after the nickname is typed
            Told?.Invoke(Problem!);
            return;
        }

        await LeaveAsync();
        var attempt = _joining = new CancellationTokenSource();
        Stage = RoomStage.Joining;
        var profile = new RoomProfile(Nickname, _picture);
        try
        {
            using var identity = await IdentityAsync();
            var client = await RoomClient.ConnectAsync(invite, identity, profile.Nickname, profile.PictureHash,
                AppVersion.Current.Version, ConnectFor, attempt.Token, Lookup());
            if (_joining != attempt) // cancelled meanwhile
            {
                await client.DisposeAsync();
                return;
            }

            var member = new RoomMemberPlayer(_player, _songs, text => Told?.Invoke(text), details: _details);
            var session = new RoomMemberSession(client, member, _friends.Value, profile, _post)
            {
                Quality = _settings.RoomQuality,
            };
            (_member, _session) = (member, session);
            session.Changed += OnMemberChanged;
            session.Ended += OnEnded;
            _ = session.RunAsync();
            if (_picture is not null) _friends.Value.SavePicture(profile.PictureHash!, _picture);
        }
        catch (Exception ex) when (ex is TimeoutException or SocketException or SecretStoreException
                                       or OperationCanceledException)
        {
            if (_joining != attempt) return;
            _joining = null;
            Stage = RoomStage.Out;
            if (ex is OperationCanceledException) return;

            Problem = ex is SecretStoreException
                ? Loc.Get("Room_NoKey", ex.Message)
                : Loc.Get("Room_Unreachable");
            Told?.Invoke(Problem);
        }
    }

    // Who this user is to their friends: made once and kept in the system's secure storage.
    private Task<ECDsa> IdentityAsync()
    {
        var secrets = _secrets ?? throw new SecretStoreException(Loc.Get("Room_NoStorage"));
        return Task.Run(() =>
        {
            var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            if (secrets.Read(IdentityName) is { } saved)
            {
                try
                {
                    key.ImportPkcs8PrivateKey(Convert.FromBase64String(saved), out _);
                    return key;
                }
                catch (Exception ex) when (ex is FormatException or CryptographicException)
                {
                    // Damaged: a new one, which hosts see as a new person.
                    key.Dispose();
                    key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
                }
            }

            secrets.Write(IdentityName, Convert.ToBase64String(key.ExportPkcs8PrivateKey()));
            return key;
        });
    }

    /// <summary>Leaves the room, or closes it for good when this user hosts it.</summary>
    [RelayCommand]
    public async Task LeaveAsync()
    {
        Problem = null;
        _joining?.Cancel();
        _joining = null;
        var (session, member, host, hostPlayer) = (_session, _member, _host, _hostPlayer);
        (_session, _member, _host, _hostPlayer) = (null, null, null, null);
        var routerPort = _routerPort;
        _routerPort = null;
        _asking?.Dialog.Withdraw();
        _asking = null;
        Invite = null;
        IsSongMissing = IsSongArriving = IsSongCompressed = false;
        Stage = RoomStage.Out;
        Refresh();

        if (session is not null)
        {
            session.Changed -= OnMemberChanged;
            session.Ended -= OnEnded;
            session.DropStreams(); // first: the player must not wait for a song while letting go of it
            await member!.LeaveAsync();
            await session.DisposeAsync();
        }

        if (host is not null)
        {
            host.Changed -= OnHostChanged;
            hostPlayer!.Dispose();
            await host.DisposeAsync();
        }

        if (routerPort is not null) await routerPort.CloseAsync();
    }

    /// <summary>The app is ending: says goodbye to the others without bringing this user's queue back.</summary>
    public void Shutdown()
    {
        var goodbye = _host?.DisposeAsync() ?? _session?.DisposeAsync() ?? ValueTask.CompletedTask;
        // Off the UI thread: the router's answer must not need it.
        var closing = Task.Run(() => _routerPort?.CloseAsync() ?? Task.CompletedTask);
        Task.WaitAll([goodbye.AsTask(), closing], TimeSpan.FromSeconds(2));
    }

    /// <summary>Call about once a second.</summary>
    public void Tick()
    {
        _host?.Tick();
        _session?.Tick();
    }

    /// <summary>Runs <paramref name="quit"/> at once, or after the user agrees to close a room with friends in it.</summary>
    public void AskToQuit(Action quit)
    {
        if (!HasFriends)
        {
            quit();
            return;
        }

        if (_quitting is not null) return; // already asking

        var dialog = _quitting = new ConfirmViewModel(Loc.Get("Room_QuitTitle"), Loc.Get("Room_QuitQuestion"),
            Loc.Get("Room_Quit"), Loc.Get("Common_Cancel"));
        dialog.Closed += (_, _) =>
        {
            _quitting = null;
            if (dialog.Accepted) quit();
        };
        Asked?.Invoke(dialog);
    }

    [RelayCommand]
    private async Task ChoosePictureAsync()
    {
        if (_files is null) return;
        if (await _files.PickOpenAsync(Loc.Get("Room_ChoosePicture"), Loc.Get("Room_Pictures"), "*.png", "*.jpg",
                "*.jpeg", "*.webp", "*.bmp") is not { } path) return;

        if (ProfilePicture.Make(path) is not { } made)
        {
            Problem = Loc.Get("Room_BadPicture");
            return;
        }

        SetPicture(made);
    }

    [RelayCommand]
    private void RemovePicture() => SetPicture(null);

    private void SetPicture(byte[]? picture)
    {
        try
        {
            if (picture is null) File.Delete(_pictureFile);
            else
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_pictureFile)!);
                File.WriteAllBytes(_pictureFile, picture);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Problem = ex.Message;
            return;
        }

        Problem = null;
        _picture = picture;
        OwnPicture = ProfilePicture.Load(picture);
    }

    private byte[]? ReadPicture()
    {
        try
        {
            var file = new FileInfo(_pictureFile);
            return file.Exists && file.Length <= RoomLimits.MaxPictureBytes ? File.ReadAllBytes(_pictureFile) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    internal void SetPermission(int member, RoomPermission level) => _host?.SetPermission(member, level);

    internal void Kick(int member) => _host?.Kick(member);

    internal void Block(int member) => _host?.Block(member);

    private bool NicknameIsSet()
    {
        var name = Nickname;
        var good = name.Length is > 0 and <= RoomLimits.MaxNickname && !name.Any(char.IsControl);
        Problem = good ? null : Loc.Get("Room_NeedNickname");
        return good;
    }

    private RoomSettings RoomNow() => new(_settings.RoomSize, _settings.RoomStreaming, _settings.RoomPermission,
        _settings.CrossfadeSeconds * 1000);

    private void OnSettingsChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(AppSettings.RoomNickname): OnPropertyChanged(nameof(Nickname)); break;
            case nameof(AppSettings.RoomPort): OnPropertyChanged(nameof(Port)); break;
            case nameof(AppSettings.RoomOpenPort): OnPropertyChanged(nameof(OpenRouterPort)); break;
            case nameof(AppSettings.RoomUseInternet): OnPropertyChanged(nameof(UseInternet)); break;
            case nameof(AppSettings.RoomDiscordInvite):
                OnPropertyChanged(nameof(DiscordInvite));
                UpdateDiscordOffer();
                break;
            case nameof(AppSettings.RoomQuality):
                if (_session is not null) _session.Quality = _settings.RoomQuality;
                OnPropertyChanged(nameof(Quality));
                break;
            case nameof(AppSettings.RoomSize) or nameof(AppSettings.RoomPermission)
                or nameof(AppSettings.CrossfadeSeconds) or nameof(AppSettings.RoomStreaming):
                OnPropertyChanged(nameof(Streaming));
                OnPropertyChanged(nameof(Size));
                OnPropertyChanged(nameof(DefaultPermission));
                _host?.ChangeSettings(RoomNow());
                break;
        }
    }

    private void OnHostChanged()
    {
        if (_host is not { } host) return;

        Refresh();

        // Who asked has gone, or was answered: the question goes with them.
        if (_asking is { } asked && !host.Pending.Contains(asked.Who))
        {
            _asking = null;
            asked.Dialog.Withdraw();
        }

        if (_asking is not null || host.Pending.Count == 0) return;

        var who = host.Pending[0];
        var dialog = new ConfirmViewModel(Loc.Get("Room_AskTitle"), Loc.Get("Room_AskQuestion", who.Nickname),
            Loc.Get("Room_Accept"), Loc.Get("Room_Decline"));
        _asking = (who, dialog);
        dialog.Closed += (_, _) =>
        {
            if (dialog.Withdrawn) return;
            _asking = null;
            if (dialog.Accepted) host.Accept(who);
            else host.Decline(who);
        };
        Asked?.Invoke(dialog);
    }

    private void OnMemberChanged()
    {
        if (_session is not { Me: > 0 } session) return;

        if (Stage == RoomStage.Joining)
        {
            // Let in: only now does the room take over the player.
            _joining = null;
            _member!.Join(session);
            Stage = RoomStage.Member;
        }

        IsSongArriving = session.IsArriving;
        IsSongCompressed = session.IsCompressed;
        IsSongMissing = session.IsMissing && !IsSongArriving;
        Refresh();
    }

    private async void OnEnded(RoomMessage? why)
    {
        var wasIn = Stage == RoomStage.Member;
        var reason = Loc.Get(why switch
        {
            Refused { Reason: RefusalReason.Full } => "Room_Full",
            Refused { Reason: RefusalReason.Declined } => "Room_Declined",
            Refused { Reason: RefusalReason.Blocked } => "Room_Blocked",
            Refused => "Room_WrongVersion",
            Shirabe.Rooms.Kick => "Room_Kicked",
            Closed => "Room_Closed",
            _ => wasIn ? "Room_Lost" : "Room_Unreachable",
        });
        await LeaveAsync();
        Problem = reason;
        Told?.Invoke(reason);
    }

    private void Refresh()
    {
        UpdateDiscordOffer();
        Permissions =
        [
            new(RoomPermission.Listen, Loc.Get("Room_Listen")),
            new(RoomPermission.Queue, Loc.Get("Room_Queue")),
            new(RoomPermission.Control, Loc.Get("Room_Control")),
        ];
        OnPropertyChanged(nameof(DefaultPermission));
        Qualities =
        [
            new(RoomQuality.Automatic, Loc.Get("Room_QualityAutomatic")),
            new(RoomQuality.Original, Loc.Get("Room_QualityOriginal")),
            new(RoomQuality.Compressed, Loc.Get("Room_QualityCompressed")),
        ];
        OnPropertyChanged(nameof(Quality));

        var members = _host?.Members ?? _session?.Members ?? [];
        var manager = _host is null ? null : this;
        Members = members.Select(m => new RoomMemberRow(m, PictureOf(m.PictureHash), Permissions, manager)).ToList();
    }

    private Bitmap? PictureOf(string? hash)
    {
        if (hash is null) return null;
        if (_bitmaps.TryGetValue(hash, out var known)) return known;

        // Not kept while missing: it may still be on its way.
        var image = _friends.Value.Picture(hash);
        return image is null ? null : _bitmaps[hash] = ProfilePicture.Load(image);
    }
}