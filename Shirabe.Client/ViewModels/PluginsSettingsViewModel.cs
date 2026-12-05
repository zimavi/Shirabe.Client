using System.Collections.ObjectModel;

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

using Shirabe.Client.Localization;
using Shirabe.Client.Plugins;
using Shirabe.Client.Services;
using Shirabe.PluginHost;
using Shirabe.Plugins;
using Shirabe.Plugins.Packaging;

namespace Shirabe.Client.ViewModels;

/// <summary>
/// Settings > Plugins: installing plugins, switching them on (with the permission prompt), their permissions, settings and
/// order. The work is done by <see cref="PluginManager"/>; this only asks the user and shows the result.
/// </summary>
public sealed partial class PluginsSettingsViewModel : SettingsPageViewModel
{
    private readonly PluginManager? _manager;
    private readonly IFilePicker? _files;
    private readonly IFolderPicker? _folders;
    private readonly Dictionary<string, PluginCardViewModel> _byId = [];

    /// <param name="manager">Null when plugins are not available (the page then says so).</param>
    public PluginsSettingsViewModel(PluginManager? manager = null, PluginServices? services = null,
        IFilePicker? files = null, IFolderPicker? folders = null)
        : base("Plugins_Title", "Plugins_Description", "Icon.Settings.Plugins")
    {
        _manager = manager;
        Services = services;
        _files = files;
        _folders = folders;
        if (manager is null) return;

        manager.Changed += (_, _) => OnUiThread(Refresh);
        if (services is not null) services.Logged += (_, id) => OnUiThread(() => _byId.GetValueOrDefault(id)?.RefreshLog());
        Refresh();
    }

    public bool IsAvailable => _manager is not null;

    internal void RunOnUiThread(Action action) => OnUiThread(action);

    internal PluginServices? Services { get; }

    internal PluginManager Manager => _manager!;

    public ObservableCollection<PluginCardViewModel> Cards { get; } = [];

    public bool HasCards => Cards.Count > 0;

    /// <summary>Shirabe was started with <c>--no-plugins</c>.</summary>
    public bool SafeMode => _manager?.SafeMode ?? false;

    /// <summary>Secrets are lost when Shirabe closes, because the platform has no secure storage Shirabe can use.</summary>
    public bool SecretsInMemoryOnly => Services?.SecretsInMemoryOnly ?? false;

    /// <summary>The package the user picked, waiting for them to confirm the installation.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPreview))]
    public partial InstallPreviewViewModel? Preview { get; set; }

    public bool HasPreview => Preview is not null;

    /// <summary>The permission prompt of a plugin that is being switched on or reviewed.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPrompt))]
    public partial PermissionPromptViewModel? Prompt { get; set; }

    public bool HasPrompt => Prompt is not null;

    /// <summary>A line about what just happened (installed, failed...).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNotice))]
    public partial string? Notice { get; set; }

    [ObservableProperty] public partial bool NoticeIsError { get; set; }

    public bool HasNotice => Notice is not null;

    [RelayCommand]
    private async Task InstallAsync()
    {
        Notice = null;
        if (_files is null) return;

        var path = await _files.PickOpenAsync(Loc.Get("Plugins_PickPackageTitle"), Loc.Get("Plugins_PackageFilter"),
            "*" + PluginPackage.Extension);
        if (path is null) return;

        try
        {
            var info = await Task.Run(() => PluginPackage.Inspect(path));
            var installed = _manager!.Find(info.Manifest.Id);
            Preview = new InstallPreviewViewModel(info, path, installed?.Manifest?.Version, ConfirmInstallAsync, CancelInstall);
        }
        catch (InvalidPackageException ex)
        {
            Report(Loc.Get("Plugins_InvalidPackage", string.Join(" ", ex.Problems)));
        }
        catch (IOException ex)
        {
            Report(Loc.Get("Plugins_InvalidPackage", ex.Message));
        }
    }

    private async Task ConfirmInstallAsync()
    {
        if (Preview is not { } preview) return;

        Preview = null;
        try
        {
            var info = await _manager!.InstallAsync(preview.Path);
            Report(Loc.Get(info.UpdatePending ? "Plugins_Updated" : "Plugins_Installed", info.Name), isError: false);
        }
        catch (Exception ex) when (ex is InvalidPackageException or IOException or InvalidOperationException
                                       or UnauthorizedAccessException)
        {
            Report(Loc.Get("Plugins_InstallFailed", ex is InvalidPackageException invalid ? string.Join(" ", invalid.Problems) : ex.Message));
        }
    }

    private void CancelInstall() => Preview = null;

    [RelayCommand]
    private async Task AddFolderAsync()
    {
        Notice = null;
        if (_folders is null) return;

        var folder = await _folders.PickFolderAsync();
        if (folder is null) return;

        try
        {
            var info = _manager!.AddDeveloperFolder(folder);
            Report(Loc.Get("Plugins_Installed", info.Name), isError: false);
        }
        catch (Exception ex) when (ex is InvalidPackageException or IOException or InvalidOperationException
                                       or UnauthorizedAccessException)
        {
            Report(Loc.Get("Plugins_InstallFailed", ex is InvalidPackageException invalid ? string.Join(" ", invalid.Problems) : ex.Message));
        }
    }

    /// <summary>Switches a plugin on: with the prompt when it asks for permissions the user has not answered, otherwise at once.</summary>
    internal async Task EnableAsync(PluginCardViewModel card)
    {
        Notice = null;
        var info = _manager!.Find(card.Id);
        if (info is null) return;

        if (info.PendingPermissions.Count == 0)
        {
            await RunAsync(() => _manager.EnableAsync(card.Id));
            return;
        }

        Prompt = new PermissionPromptViewModel(info, enabling: true,
            confirm: async answers =>
            {
                Prompt = null;
                await RunAsync(() => _manager.EnableAsync(card.Id, answers));
            },
            cancel: () =>
            {
                Prompt = null;
                card.Refresh(); // the switch goes back
            });
    }

    /// <summary>Asks about the permissions a running plugin has asked for since the user last answered.</summary>
    internal void Review(PluginCardViewModel card)
    {
        var info = _manager!.Find(card.Id);
        if (info is null || info.PendingPermissions.Count == 0) return;

        Prompt = new PermissionPromptViewModel(info, enabling: false,
            confirm: answers =>
            {
                Prompt = null;
                foreach (var (permission, allowed) in answers) _manager.SetPermission(card.Id, permission, allowed);
                return Task.CompletedTask;
            },
            cancel: () => Prompt = null);
    }

    internal async Task RunAsync(Func<Task> action)
    {
        try
        {
            await action();
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or KeyNotFoundException
                                       or IOException or UnauthorizedAccessException)
        {
            Report(ex.Message);
        }
    }

    internal void Report(string message, bool isError = true)
    {
        Notice = message;
        NoticeIsError = isError;
    }

    // Brings the cards in line with the manager: the same card object for the same plugin, in the user's order.
    private void Refresh()
    {
        var plugins = _manager!.Plugins;
        foreach (var gone in _byId.Keys.Where(id => plugins.All(p => p.Id != id)).ToList())
        {
            Cards.Remove(_byId[gone]);
            _byId.Remove(gone);
        }

        for (var i = 0; i < plugins.Count; i++)
        {
            var info = plugins[i];
            if (_byId.TryGetValue(info.Id, out var card)) card.Update(info);
            else Cards.Insert(Math.Min(i, Cards.Count), _byId[info.Id] = new PluginCardViewModel(info, this));

            var at = Cards.IndexOf(_byId[info.Id]);
            if (at != i) Cards.Move(at, i);
        }

        for (var i = 0; i < Cards.Count; i++) Cards[i].SetPosition(i, Cards.Count);
        OnPropertyChanged(nameof(HasCards));
    }
}

/// <summary>A package the user picked, as the confirmation shows it before anything is unpacked for good.</summary>
public sealed partial class InstallPreviewViewModel
{
    private readonly Func<Task> _confirm;
    private readonly Action _cancel;

    internal InstallPreviewViewModel(PackageInfo info, string path, string? installedVersion, Func<Task> confirm, Action cancel)
    {
        Path = path;
        _confirm = confirm;
        _cancel = cancel;
        var manifest = info.Manifest;
        Title = installedVersion is null
            ? Loc.Get("Plugins_InstallTitle", manifest.Name, manifest.Version)
            : Loc.Get("Plugins_UpdateTitle", manifest.Name, installedVersion, manifest.Version);
        ConfirmText = Loc.Get(installedVersion is null ? "Plugins_InstallButton" : "Plugins_UpdateButton");
        By = Loc.Get("Plugins_By", string.Join(", ", manifest.Authors));
        Description = manifest.Description;
        AsksFullAccess = manifest.Isolation == PluginManifest.InProcessIsolation;
        Checksum = info.Sha256;
        Permissions = [.. manifest.Permissions.Concat(manifest.Network.Select(PluginPermissions.Network))
            .Select(id => PluginPermissionText.Title(id))];
    }

    public string Path { get; }

    public string Title { get; }

    public string ConfirmText { get; }

    public string By { get; }

    public string? Description { get; }

    public string Checksum { get; }

    /// <summary>The package asks to run inside Shirabe; accepting that comes later, on its card.</summary>
    public bool AsksFullAccess { get; }

    public IReadOnlyList<string> Permissions { get; }

    public bool AsksForPermissions => Permissions.Count > 0;

    [RelayCommand]
    private Task ConfirmAsync() => _confirm();

    [RelayCommand]
    private void Cancel() => _cancel();
}