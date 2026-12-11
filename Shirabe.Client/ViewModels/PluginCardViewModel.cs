using System.Collections.ObjectModel;

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

using Shirabe.Client.Localization;
using Shirabe.PluginHost;
using Shirabe.Plugins;

namespace Shirabe.Client.ViewModels;

/// <summary>The texts for permission ids. Every key is written out so the localization test can see it.</summary>
public static class PluginPermissionText
{
    public static string Title(string id) => PluginPermissions.TryGetNetworkHost(id, out var host)
        ? Loc.Get("Plugins_Perm_network", host)
        : id switch
        {
            PluginPermissions.LyricsProvide => Loc.Get("Plugins_Perm_lyrics_provide"),
            PluginPermissions.CoverProvide => Loc.Get("Plugins_Perm_cover_provide"),
            PluginPermissions.MetadataProvide => Loc.Get("Plugins_Perm_metadata_provide"),
            PluginPermissions.PlaybackObserve => Loc.Get("Plugins_Perm_playback_observe"),
            PluginPermissions.PlaybackControl => Loc.Get("Plugins_Perm_playback_control"),
            PluginPermissions.QueueRead => Loc.Get("Plugins_Perm_queue_read"),
            PluginPermissions.QueueEdit => Loc.Get("Plugins_Perm_queue_edit"),
            PluginPermissions.Secrets => Loc.Get("Plugins_Perm_secrets"),
            PluginPermissions.Notifications => Loc.Get("Plugins_Perm_notifications"),
            PluginPermissions.AudioDsp => Loc.Get("Plugins_Perm_audio_dsp"),
            _ => id, // an id this version does not know: show it as it is
        };

    public static string Description(string id) => PluginPermissions.TryGetNetworkHost(id, out _)
        ? Loc.Get("Plugins_Perm_network_description")
        : id switch
        {
            PluginPermissions.LyricsProvide => Loc.Get("Plugins_Perm_lyrics_provide_description"),
            PluginPermissions.CoverProvide => Loc.Get("Plugins_Perm_cover_provide_description"),
            PluginPermissions.MetadataProvide => Loc.Get("Plugins_Perm_metadata_provide_description"),
            PluginPermissions.PlaybackObserve => Loc.Get("Plugins_Perm_playback_observe_description"),
            PluginPermissions.PlaybackControl => Loc.Get("Plugins_Perm_playback_control_description"),
            PluginPermissions.QueueRead => Loc.Get("Plugins_Perm_queue_read_description"),
            PluginPermissions.QueueEdit => Loc.Get("Plugins_Perm_queue_edit_description"),
            PluginPermissions.Secrets => Loc.Get("Plugins_Perm_secrets_description"),
            PluginPermissions.Notifications => Loc.Get("Plugins_Perm_notifications_description"),
            PluginPermissions.AudioDsp => Loc.Get("Plugins_Perm_audio_dsp_description"),
            _ => "",
        };
}

/// <summary>One permission with its switch.</summary>
public sealed partial class PermissionRowViewModel : ObservableObject
{
    private readonly Action<string, bool>? _changed;
    private bool _updating;

    internal PermissionRowViewModel(string id, bool allowed, bool pending, Action<string, bool>? changed)
    {
        Id = id;
        Title = PluginPermissionText.Title(id);
        Description = PluginPermissionText.Description(id);
        IsAllowed = allowed;
        IsPending = pending;
        _changed = changed;
    }

    public string Id { get; }

    public string Title { get; }

    public string Description { get; }

    /// <summary>Not answered yet; counts as denied until the user decides.</summary>
    [ObservableProperty] public partial bool IsPending { get; set; }

    [ObservableProperty] public partial bool IsAllowed { get; set; }

    partial void OnIsAllowedChanged(bool value)
    {
        if (!_updating) _changed?.Invoke(Id, value);
    }

    internal void Update(bool allowed, bool pending)
    {
        _updating = true;
        IsAllowed = allowed;
        IsPending = pending;
        _updating = false;
    }
}

/// <summary>"Allow this plugin to...": the permissions to answer, all off.</summary>
public sealed partial class PermissionPromptViewModel : ObservableObject
{
    private readonly Func<IReadOnlyDictionary<string, bool>, Task> _confirm;
    private readonly Action _cancel;

    internal PermissionPromptViewModel(PluginInfo info, bool enabling, Func<IReadOnlyDictionary<string, bool>, Task> confirm,
        Action cancel)
    {
        _confirm = confirm;
        _cancel = cancel;
        Title = Loc.Get("Plugins_PromptTitle", info.Name);
        ConfirmText = Loc.Get(enabling ? "Plugins_PromptEnable" : "Plugins_PromptSave");
        Rows = [.. info.PendingPermissions.Select(id => new PermissionRowViewModel(id, allowed: false, pending: false, changed: null))];
    }

    public string Title { get; }

    public string ConfirmText { get; }

    public IReadOnlyList<PermissionRowViewModel> Rows { get; }

    [RelayCommand]
    private Task ConfirmAsync() => _confirm(Rows.ToDictionary(row => row.Id, row => row.IsAllowed));

    [RelayCommand]
    private void Cancel() => _cancel();
}

/// <summary>One plugin on the page: switch, state, permissions, settings and actions.</summary>
public sealed partial class PluginCardViewModel : ObservableObject
{
    private readonly PluginsSettingsViewModel _page;
    private PluginInfo _info;

    internal PluginCardViewModel(PluginInfo info, PluginsSettingsViewModel page)
    {
        _page = page;
        _info = info;
        Update(info);
        // shortcut: never unsubscribed, fine while the page lives as long as the app
        Loc.Instance.LanguageChanged += (_, _) => _page.RunOnUiThread(() => Update(_info));
    }

    public string Id => _info.Id;

    public string Name => _info.Name;

    public string VersionText => _info.Manifest is { } manifest ? Loc.Get("Plugins_Version", manifest.Version) : "";

    public string AuthorsText => _info.Manifest is { } manifest ? Loc.Get("Plugins_By", string.Join(", ", manifest.Authors)) : "";

    public string? Description => _info.Manifest?.Description;

    public bool IsEnabled => _info.Enabled;

    public bool IsDeveloperFolder => _info.IsDeveloperFolder;

    public bool UpdatePending => _info.UpdatePending;

    public bool HasPending => _info.PendingPermissions.Count > 0 && _info.Enabled;

    public bool IsRunning => _info.Status == PluginStatus.Running;

    public bool CanReload => _info.Enabled && !_page.SafeMode;

    public string StatusText => (_page.SafeMode && _info.Enabled ? PluginStatus.Disabled : _info.Status) switch
    {
        PluginStatus.Disabled => Loc.Get("Plugins_Status_Disabled"),
        PluginStatus.Starting => Loc.Get("Plugins_Status_Starting"),
        PluginStatus.Running => Loc.Get("Plugins_Status_Running"),
        PluginStatus.Failed => Loc.Get("Plugins_Status_Failed"),
        _ => Loc.Get("Plugins_Status_RestartRequired"),
    };

    public string? ErrorText => _info is { Status: PluginStatus.Failed, NeedsFullAccess: true }
        ? Loc.Get("Plugins_NeedsFullAccess")
        : _info.Error;

    public bool HasError => _info.Error is not null;

    /// <summary>One of the plugin's sound effects threw and was switched off.</summary>
    public string? EffectProblemText => _info.EffectProblem;

    public bool HasEffectProblem => _info.EffectProblem is not null;

    public string? IsolationText => _info.Isolation switch
    {
        PluginIsolation.Sandboxed => Loc.Get("Plugins_Isolated"),
        PluginIsolation.Unsandboxed => Loc.Get("Plugins_NotIsolated"),
        PluginIsolation.InProcess => Loc.Get("Plugins_RunsInShirabe"),
        _ => null,
    };

    public bool IsIsolated => _info.Isolation == PluginIsolation.Sandboxed;

    public bool IsNotIsolated => _info.Isolation is PluginIsolation.Unsandboxed or PluginIsolation.InProcess;

    /// <summary>Why the plugin runs without a sandbox; when it did not start for want of one, the error says it already.</summary>
    public string? SandboxProblemText => IsNotIsolated ? _info.SandboxProblem : null;

    public bool CanAllowUnsandboxed => _info is { Enabled: true, SandboxProblem: not null, AllowsUnsandboxed: false } && !_page.SafeMode;

    public bool CanRequireSandbox => _info.AllowsUnsandboxed;

    [ObservableProperty] public partial bool IsConfirmingUnsandboxed { get; set; }

    [RelayCommand]
    private void AskUnsandboxed() => IsConfirmingUnsandboxed = true;

    [RelayCommand]
    private void CancelUnsandboxed() => IsConfirmingUnsandboxed = false;

    [RelayCommand]
    private Task ConfirmUnsandboxedAsync()
    {
        IsConfirmingUnsandboxed = false;
        return _page.RunAsync(() => _page.Manager.AllowUnsandboxedAsync(Id, true));
    }

    [RelayCommand]
    private Task RequireSandboxAsync() => _page.RunAsync(() => _page.Manager.AllowUnsandboxedAsync(Id, false));

    public bool CanAllowFullAccess => _info is { Enabled: true, NeedsFullAccess: true } && !_page.SafeMode;

    public bool CanWithdrawFullAccess => _info.AllowsFullAccess;

    [ObservableProperty] public partial bool IsConfirmingFullAccess { get; set; }

    [RelayCommand]
    private void AskFullAccess() => IsConfirmingFullAccess = true;

    [RelayCommand]
    private void CancelFullAccess() => IsConfirmingFullAccess = false;

    [RelayCommand]
    private Task ConfirmFullAccessAsync()
    {
        IsConfirmingFullAccess = false;
        return _page.RunAsync(() => _page.Manager.AllowFullAccessAsync(Id, true));
    }

    [RelayCommand]
    private Task WithdrawFullAccessAsync() => _page.RunAsync(() => _page.Manager.AllowFullAccessAsync(Id, false));

    public ObservableCollection<PermissionRowViewModel> Permissions { get; } = [];

    public ObservableCollection<SettingFieldViewModel> Fields { get; } = [];

    public bool HasFields => Fields.Count > 0;

    public bool HasPermissions => Permissions.Count > 0;

    public string LogText => string.Join(Environment.NewLine, _page.Services?.LogOf(Id) ?? []);

    [ObservableProperty] public partial bool CanMoveUp { get; set; }

    [ObservableProperty] public partial bool CanMoveDown { get; set; }

    [ObservableProperty] public partial bool IsConfirmingRemove { get; set; }

    [ObservableProperty] public partial bool DeleteData { get; set; }

    internal PluginInfo Info => _info;

    internal PluginsSettingsViewModel Page => _page;

    internal void Update(PluginInfo info)
    {
        _info = info;
        SyncPermissions(info);
        SyncFields(info);
        OnPropertyChanged(string.Empty); // every text and flag above is read from the info
    }

    /// <summary>Puts the switch back to what the plugin is (after a prompt was cancelled).</summary>
    internal void Refresh() => OnPropertyChanged(nameof(IsEnabled));

    internal void RefreshLog() => OnPropertyChanged(nameof(LogText));

    internal void SetPosition(int index, int count)
    {
        CanMoveUp = index > 0;
        CanMoveDown = index < count - 1;
    }

    [RelayCommand]
    private async Task ToggleAsync()
    {
        if (_info.Enabled) await _page.RunAsync(() => _page.Manager.DisableAsync(Id));
        else await _page.EnableAsync(this);
        Refresh();
    }

    [RelayCommand]
    private Task ReloadAsync() => _page.RunAsync(() => _page.Manager.ReloadAsync(Id));

    [RelayCommand]
    private void Review() => _page.Review(this);

    [RelayCommand]
    private void MoveUp() => _page.Manager.Move(Id, _page.Cards.IndexOf(this) - 1);

    [RelayCommand]
    private void MoveDown() => _page.Manager.Move(Id, _page.Cards.IndexOf(this) + 1);

    [RelayCommand]
    private void AskRemove()
    {
        DeleteData = false;
        IsConfirmingRemove = true;
    }

    [RelayCommand]
    private void CancelRemove() => IsConfirmingRemove = false;

    [RelayCommand]
    private Task ConfirmRemoveAsync()
    {
        IsConfirmingRemove = false;
        return _page.RunAsync(() => _page.Manager.RemoveAsync(Id, DeleteData));
    }

    private void SyncPermissions(PluginInfo info)
    {
        var ids = info.Requested;
        if (!Permissions.Select(row => row.Id).SequenceEqual(ids))
        {
            Permissions.Clear();
            foreach (var id in ids)
                Permissions.Add(new PermissionRowViewModel(id, Allowed(info, id), Pending(info, id),
                    (permission, allowed) => _page.Manager.SetPermission(Id, permission, allowed)));
            return;
        }

        foreach (var row in Permissions) row.Update(Allowed(info, row.Id), Pending(info, row.Id));
    }

    private static bool Allowed(PluginInfo info, string id) => info.Answers.TryGetValue(id, out var allowed) && allowed;

    private static bool Pending(PluginInfo info, string id) => info.PendingPermissions.Contains(id);

    // The same field objects stay while the declaration keeps its shape, so text the user is typing is not lost.
    private void SyncFields(PluginInfo info)
    {
        var same = Fields.Count == info.Fields.Count &&
                   Fields.Zip(info.Fields).All(pair => pair.First.Field == pair.Second);
        if (!same)
        {
            Fields.Clear();
            foreach (var field in info.Fields) Fields.Add(SettingFieldViewModel.Create(field, this));
        }

        foreach (var field in Fields) field.Update(info);
    }
}