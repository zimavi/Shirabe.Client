using Shirabe.PluginHost.Sandbox;
using Shirabe.Plugins;
using Shirabe.Plugins.Packaging;

namespace Shirabe.PluginHost;

public enum PluginStatus
{
    Disabled,
    Starting,
    Running,

    /// <summary>It could not be loaded or started; <see cref="PluginInfo.Error"/> says why.</summary>
    Failed,

    /// <summary>It was stopped but still sits in memory. It cannot be loaded again until Shirabe restarts.</summary>
    RestartRequired,
}

/// <summary>What stands between a running plugin and the rest of the user's account.</summary>
public enum PluginIsolation
{
    /// <summary>It is not running.</summary>
    None,

    /// <summary>A process the operating system keeps to its own folder, without network.</summary>
    Sandboxed,

    /// <summary>A process of its own with no restrictions.</summary>
    Unsandboxed,

    /// <summary>Inside Shirabe's process.</summary>
    InProcess,
}

/// <summary>One plugin as the settings page shows it.</summary>
/// <param name="Manifest">Null when <c>plugin.json</c> is missing or breaks a rule (see <paramref name="Error"/>).</param>
/// <param name="Answers">What the user answered, by permission id.</param>
/// <param name="PendingPermissions">Permissions the plugin asks for that the user has not answered yet (new in an update). They count as denied.</param>
/// <param name="Requested">Every permission the plugin asks for: the manifest's, and one network permission for each host of a server-address setting.</param>
/// <param name="UpdatePending">A newer version is installed than the one running; Reload applies it.</param>
/// <param name="Fields">The settings the running plugin declared; empty while it is not running.</param>
/// <param name="Values">What the user set for them (secret settings are not here, see <paramref name="SecretNames"/>).</param>
/// <param name="SecretNames">The secrets kept for the plugin; a secret setting with its key in this list has a value.</param>
/// <param name="ServerHosts">Server-address setting key → host of its value.</param>
/// <param name="PlainHttpHosts">Hosts the user accepted plain http for.</param>
/// <param name="Isolation">How the running plugin is kept apart.</param>
/// <param name="SandboxProblem">Why there was no sandbox at the last start: the plugin did not start, or runs without because the user allows it.</param>
/// <param name="AllowsUnsandboxed">The user lets it run without restrictions when there is no sandbox.</param>
/// <param name="AllowsFullAccess">The user lets it run inside Shirabe, as it asks.</param>
public sealed record PluginInfo(
    string Id,
    string Name,
    PluginManifest? Manifest,
    bool Enabled,
    PluginStatus Status,
    string? Error,
    IReadOnlyDictionary<string, bool> Answers,
    IReadOnlyList<string> PendingPermissions,
    bool IsDeveloperFolder,
    string Folder,
    bool UpdatePending,
    IReadOnlyList<string> Requested,
    IReadOnlyList<SettingField> Fields,
    IReadOnlyDictionary<string, string> Values,
    IReadOnlyList<string> SecretNames,
    IReadOnlyDictionary<string, string> ServerHosts,
    IReadOnlyList<string> PlainHttpHosts,
    PluginIsolation Isolation,
    string? SandboxProblem,
    bool AllowsUnsandboxed,
    bool AllowsFullAccess,
    string? EffectProblem)
{
    /// <summary>It asks to run inside Shirabe and the user has not accepted that, so it does not start.</summary>
    public bool NeedsFullAccess => Manifest?.Isolation == PluginManifest.InProcessIsolation && !AllowsFullAccess;
}

/// <summary>
/// Installs, enables, runs, reloads and removes plugins, and remembers what the user answered. All plugin code is started
/// and called off the calling thread. Folders under <c>root</c>: <c>plugins/&lt;id&gt;</c> (installed plugins),
/// <c>plugin-data/&lt;id&gt;</c> (what a plugin keeps), <c>plugin-cache</c> (copies that are loaded, and start markers); the
/// answers are in <c>plugins.json</c>.
/// </summary>
public sealed class PluginManager
{
    private sealed class Entry(PluginRecord record)
    {
        public PluginRecord Record { get; } = record;
        public PluginManifest? Manifest { get; set; }
        public string? Problem { get; set; }
        public string? EffectProblem { get; set; }
        public IRunningPlugin? Loaded { get; set; }
        public PluginSettings? Settings { get; set; }
        public PluginStatus Status { get; set; }
        public string? Error { get; set; }
        public string? SandboxProblem { get; set; }
        public SemaphoreSlim Lock { get; } = new(1, 1);
        public string Id => Record.Id;
    }

    private readonly string _root;
    private readonly IPluginServices _services;
    private readonly string _hostApi;
    private readonly PluginStateFile _state;
    private readonly Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);
    private readonly HashSet<string> _stuck = new(StringComparer.Ordinal);
    private readonly object _sync = new();

    public PluginManager(string root, IPluginServices services, string hostApi = PluginApi.Version)
    {
        _root = root;
        _services = services;
        _hostApi = hostApi;
        _state = new PluginStateFile(Path.Combine(root, "plugins.json"));
        _state.Load();

        // A plugin folder with no line in plugins.json (a lost or damaged file) is still an installed plugin.
        if (Directory.Exists(PluginsFolder))
        {
            foreach (var folder in Directory.GetDirectories(PluginsFolder).Select(Path.GetFileName))
            {
                if (folder is not null && !folder.StartsWith('.') && _state.Plugins.All(r => r.Id != folder))
                    _state.Plugins.Add(new PluginRecord { Id = folder });
            }
        }

        foreach (var record in _state.Plugins)
        {
            var entry = new Entry(record);
            Refresh(entry);
            _entries[record.Id] = entry;
        }
    }

    /// <summary>How long a start, a stop or a provider call may take (ten seconds).</summary>
    public TimeSpan CallTimeout { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>Safe mode (<c>--no-plugins</c>): nothing is loaded, and nothing can be enabled or reloaded.</summary>
    public bool SafeMode { get; init; }

    /// <summary>The program each plugin runs in, a process of its own per plugin.</summary>
    internal string RunnerPath { get; init; } = RemotePlugin.DefaultRunnerPath;

    /// <summary>What keeps a runner apart from the rest of the user's account.</summary>
    internal IPluginSandbox Sandbox { get; init; } = PluginSandbox.ForThisSystem();

    /// <summary>Raised from any thread when a plugin's state changed.</summary>
    public event EventHandler? Changed;

    /// <summary>The plugins in the order the user keeps them.</summary>
    public IReadOnlyList<PluginInfo> Plugins
    {
        get
        {
            lock (_sync) return _state.Plugins.Select(r => Describe(_entries[r.Id])).ToList();
        }
    }

    private string PluginsFolder => Path.Combine(_root, "plugins");

    private string CacheFolder => Path.Combine(_root, "plugin-cache");

    private string DataFolderOf(string id) => Path.Combine(_root, "plugin-data", id);

    private string FolderOf(PluginRecord record) => record.DeveloperFolder ?? Path.Combine(PluginsFolder, record.Id);

    /// <summary>
    /// Call once when the app has started: disables a plugin that stopped Shirabe while it was starting last time, clears
    /// copies left over from earlier runs, and loads the enabled plugins. A plugin that asks for a permission the user has not
    /// answered yet loads with the answers it has; the page marks it.
    /// </summary>
    public async Task LoadEnabledAsync()
    {
        DisableCrashedPlugins();
        ClearCache();
        if (SafeMode) return;

        List<Entry> enabled;
        lock (_sync) enabled = _state.Plugins.Where(r => r.Enabled).Select(r => _entries[r.Id]).ToList();
        await Task.WhenAll(enabled.Select(async entry =>
        {
            await entry.Lock.WaitAsync().ConfigureAwait(false);
            try
            {
                await LoadAsync(entry).ConfigureAwait(false);
                RaiseChanged(); // the page shows "Starting..." until it hears the result
            }
            finally
            {
                entry.Lock.Release();
            }
        })).ConfigureAwait(false);
    }

    /// <summary>
    /// Installs a package, or updates the plugin if it is installed. A plugin that is running keeps running its old copy until
    /// it is reloaded; the answers to the permission prompts stay, but running without a sandbox or inside Shirabe has to be
    /// allowed again. Check the package with <see cref="PluginPackage.Inspect"/> first to show the user what they install.
    /// </summary>
    /// <exception cref="InvalidPackageException">The package breaks a rule, or is built for another plugin API.</exception>
    /// <exception cref="InvalidOperationException">A developer plugin has this id.</exception>
    public async Task<PluginInfo> InstallAsync(string packagePath)
    {
        var temp = Path.Combine(PluginsFolder, ".install-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(PluginsFolder);
        try
        {
            var manifest = (await Task.Run(() => PluginPackage.Extract(packagePath, temp)).ConfigureAwait(false)).Manifest;
            CheckApi(manifest);

            Entry entry;
            lock (_sync)
            {
                if (!_entries.TryGetValue(manifest.Id, out entry!))
                {
                    entry = new Entry(new PluginRecord { Id = manifest.Id });
                }
                else if (entry.Record.DeveloperFolder is not null)
                {
                    throw new InvalidOperationException($"\"{manifest.Id}\" is a developer plugin. Remove it first to install a package.");
                }
            }

            await entry.Lock.WaitAsync().ConfigureAwait(false);
            try
            {
                // What lets a plugin run unrestricted was allowed to the files then installed, and packages are unsigned: new ones
                // are asked about again. Saved before the swap, so stopping half way never leaves the answers with the new files.
                lock (_sync)
                {
                    entry.Record.AllowUnsandboxed = false;
                    entry.Record.AllowFullAccess = false;
                    _state.Save();
                }

                var target = FolderOf(entry.Record);
                var old = temp + ".old";
                if (Directory.Exists(target)) await MoveFolderAsync(target, old).ConfigureAwait(false);
                try
                {
                    await MoveFolderAsync(temp, target).ConfigureAwait(false);
                }
                catch
                {
                    if (Directory.Exists(old)) await MoveFolderAsync(old, target).ConfigureAwait(false); // the plugin that was installed stays
                    throw;
                }

                DeleteQuietly(old);
                lock (_sync)
                {
                    if (_entries.TryAdd(entry.Id, entry)) _state.Plugins.Add(entry.Record);
                    Refresh(entry);
                    _state.Save();
                }
            }
            finally
            {
                entry.Lock.Release();
            }

            RaiseChanged();
            return Find(entry.Id)!;
        }
        finally
        {
            DeleteQuietly(temp);
        }
    }

    /// <summary>
    /// Adds a plugin that is loaded straight from its build folder (a folder with <c>plugin.json</c> and the plugin's files),
    /// so a developer need not pack it again after every build. Nothing is copied, and removing it never deletes the folder.
    /// </summary>
    /// <exception cref="InvalidPackageException">The folder is not a valid plugin.</exception>
    /// <exception cref="InvalidOperationException">A plugin with this id exists.</exception>
    public PluginInfo AddDeveloperFolder(string folder)
    {
        folder = Path.GetFullPath(folder);
        var record = new PluginRecord { DeveloperFolder = folder };
        var manifestPath = Path.Combine(folder, PluginPackage.ManifestFileName);
        if (!File.Exists(manifestPath)) throw new InvalidPackageException(["plugin.json is missing."]);
        if (!PluginManifest.TryParse(File.ReadAllText(manifestPath), out var manifest, out var error))
            throw new InvalidPackageException([error]);

        record.Id = manifest.Id;
        var entry = new Entry(record);
        Refresh(entry);
        if (entry.Manifest is null) throw new InvalidPackageException([entry.Problem!]);
        CheckApi(entry.Manifest);

        lock (_sync)
        {
            if (_entries.ContainsKey(record.Id)) throw new InvalidOperationException($"A plugin with the id \"{record.Id}\" exists already.");

            _entries[record.Id] = entry;
            _state.Plugins.Add(record);
            _state.Save();
        }

        RaiseChanged();
        return Find(record.Id)!;
    }

    /// <summary>
    /// Records the answers of the permission prompt, switches the plugin on and starts it. A permission the plugin asks for that
    /// is not in <paramref name="answers"/> and was not answered before counts as denied.
    /// </summary>
    public Task EnableAsync(string id, IReadOnlyDictionary<string, bool>? answers = null) =>
        WithEntryAsync(id, async entry =>
        {
            if (SafeMode) throw new InvalidOperationException("Plugins are switched off for this run (safe mode).");
            if (entry.Manifest is null) throw new InvalidOperationException(entry.Problem);

            lock (_sync)
            {
                foreach (var (permission, granted) in answers ?? new Dictionary<string, bool>())
                {
                    if (PluginPermissions.IsKnown(permission)) entry.Record.Answers[permission] = granted;
                }

                foreach (var permission in Requested(entry))
                    entry.Record.Answers.TryAdd(permission, false);

                entry.Record.Enabled = true;
                _state.Save();
            }

            await LoadAsync(entry).ConfigureAwait(false);
        });

    /// <summary>Switches the plugin off and unloads it.</summary>
    public Task DisableAsync(string id) =>
        WithEntryAsync(id, async entry =>
        {
            lock (_sync)
            {
                entry.Record.Enabled = false;
                _state.Save();
            }

            await UnloadAsync(entry).ConfigureAwait(false);
            if (entry.Status == PluginStatus.RestartRequired) return;

            entry.Status = PluginStatus.Disabled;
            entry.Error = null;
        });

    /// <summary>Unloads the plugin and loads it again, from the installed files.</summary>
    public Task ReloadAsync(string id) =>
        WithEntryAsync(id, async entry =>
        {
            if (SafeMode) throw new InvalidOperationException("Plugins are switched off for this run (safe mode).");

            await UnloadAsync(entry).ConfigureAwait(false);
            Refresh(entry);
            if (entry.Record.Enabled) await LoadAsync(entry).ConfigureAwait(false);
        });

    /// <summary>
    /// Whether the plugin may run without restrictions when there is no sandbox for it (the user read a warning). Where
    /// there is one, it is used all the same. Installing a package asks again. A plugin that is on is loaded again at once.
    /// </summary>
    public Task AllowUnsandboxedAsync(string id, bool allow) =>
        WithEntryAsync(id, async entry =>
        {
            lock (_sync)
            {
                entry.Record.AllowUnsandboxed = allow;
                _state.Save();
            }

            await UnloadAsync(entry).ConfigureAwait(false);
            if (entry.Record.Enabled && !SafeMode) await LoadAsync(entry).ConfigureAwait(false);
        });

    /// <summary>
    /// Whether a plugin that asks to run inside Shirabe may (the user read a warning): it can then do all Shirabe can.
    /// Installing a package asks again; a developer folder keeps the answer while it goes on asking. A plugin that is on is
    /// loaded again at once, or stopped.
    /// </summary>
    /// <exception cref="InvalidOperationException">The plugin does not ask for it.</exception>
    public Task AllowFullAccessAsync(string id, bool allow) =>
        WithEntryAsync(id, async entry =>
        {
            // Never ahead of the question: an answer kept for a plugin that does not ask would let a later update in.
            if (allow && entry.Manifest?.Isolation != PluginManifest.InProcessIsolation)
                throw new InvalidOperationException("This plugin does not ask to run inside Shirabe.");

            lock (_sync)
            {
                entry.Record.AllowFullAccess = allow;
                _state.Save();
            }

            await UnloadAsync(entry).ConfigureAwait(false);
            if (entry.Record.Enabled && !SafeMode) await LoadAsync(entry).ConfigureAwait(false);
        });

    /// <summary>
    /// Whether Shirabe may fetch a picture a plugin points to: only from a host the user lets it reach, or a sandboxed
    /// plugin could send out what it likes inside such an address. A refusal goes to the plugin's log.
    /// </summary>
    public bool AllowsCoverLink(string id, Uri link)
    {
        var permission = PluginPermissions.Network(link.IdnHost);
        if (IsGranted(id, permission)) return true;

        _services.Log(id, $"A cover it pointed to was not fetched: {link.IdnHost} is not a server you allow it to reach.");
        return false;
    }

    /// <summary>Allows or denies one permission of a plugin, at once, also while it runs.</summary>
    /// <exception cref="ArgumentException"><paramref name="permission"/> is not a permission of this plugin API.</exception>
    public void SetPermission(string id, string permission, bool granted)
    {
        if (!PluginPermissions.IsKnown(permission)) throw new ArgumentException($"\"{permission}\" is not a permission.", nameof(permission));

        Entry entry;
        lock (_sync)
        {
            entry = _entries[id];
            entry.Record.Answers[permission] = granted;
            _state.Save();
        }

        entry.Loaded?.Host.PermissionsChanged();
        RaiseChanged();
    }

    /// <summary>Stops the plugin and removes it. A developer plugin's folder is left alone.</summary>
    /// <param name="deleteData">Also delete the files the plugin kept (<c>plugin-data/&lt;id&gt;</c>).</param>
    public Task RemoveAsync(string id, bool deleteData) =>
        WithEntryAsync(id, async entry =>
        {
            await UnloadAsync(entry).ConfigureAwait(false);
            lock (_sync)
            {
                _entries.Remove(entry.Id);
                _state.Plugins.Remove(entry.Record);
                _state.Save();
            }

            if (entry.Record.DeveloperFolder is null) DeleteQuietly(FolderOf(entry.Record));
            Sandbox.Forget(DataFolderOf(entry.Id));
            if (!deleteData) return;

            DeleteQuietly(DataFolderOf(entry.Id));
            try
            {
                await _services.DeleteDataAsync(entry.Id).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _services.Log(entry.Id, $"Some of its data could not be deleted: {ex.Message}");
            }

            foreach (var name in entry.Record.SecretNames)
            {
                try
                {
                    await _services.Secrets.DeleteAsync(SecretKey(entry.Id, name)).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    _services.Log(entry.Id, $"A secret could not be deleted: {ex.Message}");
                }
            }
        });

    /// <summary>Moves a plugin to <paramref name="newIndex"/> in the user's order, which is the order its providers are asked in.</summary>
    public void Move(string id, int newIndex)
    {
        lock (_sync)
        {
            var record = _entries[id].Record;
            var index = Math.Clamp(newIndex, 0, _state.Plugins.Count - 1);
            _state.Plugins.Remove(record);
            _state.Plugins.Insert(index, record);
            _state.Save();
        }

        RaiseChanged();
    }

    /// <summary>
    /// Sets a setting the running plugin declared. A secret setting goes to secure storage (an empty value deletes it); null puts
    /// a setting's default back. The plugin is told.
    /// </summary>
    /// <exception cref="ArgumentException">The setting does not exist, or the value does not fit it.</exception>
    /// <exception cref="InvalidOperationException">The plugin is not running, so it has declared nothing.</exception>
    public async Task SetSettingAsync(string id, string key, string? value)
    {
        PluginSettings settings;
        PluginRecord record;
        SettingField? field;
        lock (_sync)
        {
            var entry = _entries[id];
            record = entry.Record;
            settings = entry.Settings ?? throw new InvalidOperationException("The plugin is not running.");
            field = settings.Fields.FirstOrDefault(f => f.Key == key);
        }

        if (field is not { Kind: SettingKind.Secret })
        {
            settings.Set(key, value);
            return;
        }

        if (string.IsNullOrEmpty(value))
        {
            await _services.Secrets.DeleteAsync(SecretKey(id, key)).ConfigureAwait(false);
            RememberSecret(record, key, false);
        }
        else
        {
            await _services.Secrets.SetAsync(SecretKey(id, key), value).ConfigureAwait(false);
            RememberSecret(record, key, true);
        }

        settings.NotifyChanged(key);
    }

    /// <summary>The user pressed the button of a declared setting; the plugin is told.</summary>
    /// <exception cref="InvalidOperationException">The plugin is not running.</exception>
    public void PressButton(string id, string key)
    {
        PluginSettings settings;
        lock (_sync) settings = _entries[id].Settings ?? throw new InvalidOperationException("The plugin is not running.");

        settings.Press(key);
    }

    /// <summary>
    /// The user read the warning and accepts plain http for this host (an address typed into a server-address setting). It still
    /// needs the host's network permission, and it ends when no address is a plain http address to the host any more.
    /// </summary>
    /// <exception cref="ArgumentException">No server-address setting of the plugin has this host.</exception>
    public void AllowPlainHttp(string id, string host)
    {
        lock (_sync)
        {
            var record = _entries[id].Record;
            host = host.ToLowerInvariant();
            if (!PluginSettings.PlainHttpAddressHosts(record).Contains(host))
                throw new ArgumentException($"No server address of the plugin is a plain http address to \"{host}\".", nameof(host));

            if (!record.PlainHttpHosts.Contains(host)) record.PlainHttpHosts.Add(host);
            _state.Save();
        }

        RaiseChanged();
    }

    /// <summary>Stops every running plugin; call when the app closes.</summary>
    public async Task StopAllAsync()
    {
        List<Entry> running;
        lock (_sync) running = _entries.Values.Where(e => e.Loaded is not null).ToList();
        await Task.WhenAll(running.Select(async entry =>
        {
            await entry.Lock.WaitAsync().ConfigureAwait(false);
            try
            {
                await UnloadAsync(entry).ConfigureAwait(false);
            }
            finally
            {
                entry.Lock.Release();
            }
        })).ConfigureAwait(false);
    }

    public PluginInfo? Find(string id)
    {
        lock (_sync) return _entries.TryGetValue(id, out var entry) ? Describe(entry) : null;
    }

    /// <summary>The lyrics providers the user allows, in the user's order.</summary>
    public IReadOnlyList<GuardedProvider<ILyricsProvider>> LyricsProviders => Providers<ILyricsProvider>(PluginPermissions.LyricsProvide);

    /// <summary>The cover providers the user allows, in the user's order.</summary>
    public IReadOnlyList<GuardedProvider<ICoverProvider>> CoverProviders => Providers<ICoverProvider>(PluginPermissions.CoverProvide);

    /// <summary>The metadata providers the user allows, in the user's order.</summary>
    public IReadOnlyList<GuardedProvider<IMetadataProvider>> MetadataProviders => Providers<IMetadataProvider>(PluginPermissions.MetadataProvide);

    /// <summary>The sound effects the user allows, in the user's plugin order. Only a plugin running inside Shirabe can offer one.</summary>
    public IReadOnlyList<PluginDspFactory> DspFactories
    {
        get
        {
            var found = new List<(string Id, string Name, IDspProcessorFactory Factory)>();
            lock (_sync)
            {
                foreach (var record in _state.Plugins)
                {
                    var entry = _entries[record.Id];
                    if (entry.Status != PluginStatus.Running || entry.Loaded is not { Isolation: PluginIsolation.InProcess } loaded) continue;

                    found.AddRange(loaded.Host.Providers<IDspProcessorFactory>().Select(f => (record.Id, loaded.Manifest.Name, f)));
                }
            }

            var result = new List<PluginDspFactory>();
            foreach (var (id, name, factory) in found.Where(f => IsGranted(f.Id, PluginPermissions.AudioDsp)))
            {
                try
                {
                    result.Add(new PluginDspFactory(id, name, factory, message => _services.Log(id, message)));
                }
                catch (Exception ex)
                {
                    _services.Log(id, "A sound effect was left out: " + ex.Message);
                }
            }

            return result;
        }
    }

    /// <summary>Tells the plugin's card that one of its sound effects does not work (null: clears it). The plugin's unloading clears it too.</summary>
    public void SetEffectProblem(string id, string? problem)
    {
        lock (_sync)
        {
            if (!_entries.TryGetValue(id, out var entry) || entry.Loaded is null) return;

            entry.EffectProblem = problem;
        }

        RaiseChanged();
    }

    private List<GuardedProvider<T>> Providers<T>(string permission) where T : class
    {
        var result = new List<GuardedProvider<T>>();
        lock (_sync)
        {
            foreach (var record in _state.Plugins)
            {
                var entry = _entries[record.Id];
                if (entry.Status != PluginStatus.Running || entry.Loaded is not { } loaded) continue;

                var id = record.Id;
                foreach (var provider in loaded.Host.Providers<T>())
                {
                    result.Add(new GuardedProvider<T>(id, loaded.Manifest.Name, provider, permission, p => IsGranted(id, p),
                        CallTimeout, message => _services.Log(id, message)));
                }
            }
        }

        return result.Where(p => IsGranted(p.PluginId, permission)).ToList();
    }

    private bool IsPlainHttpAllowed(string id, string host)
    {
        lock (_sync) return _entries.TryGetValue(id, out var entry) && entry.Record.PlainHttpHosts.Contains(host.ToLowerInvariant());
    }

    // The name a plugin's secret has in secure storage; the host adds the same prefix when the plugin asks.
    private static string SecretKey(string id, string name) => id + ":" + name;

    private void RememberSecret(PluginRecord record, string name, bool saved)
    {
        lock (_sync)
        {
            if (saved && !record.SecretNames.Contains(name)) record.SecretNames.Add(name);
            else if (!saved) record.SecretNames.Remove(name);
            _state.Save();
        }
    }

    private void SaveState()
    {
        lock (_sync) _state.Save();
    }

    private string[] Granted(string id)
    {
        lock (_sync) return _entries.TryGetValue(id, out var entry) ? entry.Record.Answers.Where(a => a.Value).Select(a => a.Key).ToArray() : [];
    }

    private bool IsGranted(string id, string permission)
    {
        lock (_sync) return _entries.TryGetValue(id, out var entry) && entry.Record.Answers.TryGetValue(permission, out var granted) && granted;
    }

    private async Task WithEntryAsync(string id, Func<Entry, Task> action)
    {
        Entry entry;
        lock (_sync) entry = _entries.TryGetValue(id, out var found) ? found : throw new KeyNotFoundException($"No plugin \"{id}\".");

        await entry.Lock.WaitAsync().ConfigureAwait(false);
        try
        {
            await action(entry).ConfigureAwait(false);
        }
        finally
        {
            entry.Lock.Release();
        }

        RaiseChanged();
    }

    // The caller holds the entry's lock.
    private async Task LoadAsync(Entry entry)
    {
        if (entry.Loaded is not null) return;

        entry.SandboxProblem = null;
        bool stuck;
        lock (_sync) stuck = _stuck.Contains(entry.Id);
        if (stuck)
        {
            Fail(entry, PluginStatus.RestartRequired, "It could not be removed from memory. Restart Shirabe to load it again.");
            return;
        }

        if (entry.Manifest is not { } manifest)
        {
            Fail(entry, PluginStatus.Failed, entry.Problem ?? "plugin.json is not valid.");
            return;
        }

        if (!ApiCompatibility.IsSupported(manifest.Api, _hostApi))
        {
            Fail(entry, PluginStatus.Failed, $"It is built for plugin API {manifest.Api}; this Shirabe offers {_hostApi}.");
            return;
        }

        if (manifest.Isolation == PluginManifest.InProcessIsolation && !entry.Record.AllowFullAccess)
        {
            Fail(entry, PluginStatus.Failed, "It asks to run inside Shirabe, with full access. It starts when you allow that.");
            return;
        }

        entry.Status = PluginStatus.Starting;
        entry.Error = null;
        RaiseChanged();

        // If Shirabe dies while the plugin starts, the marker is still there at the next start.
        Directory.CreateDirectory(CacheFolder);
        var marker = Path.Combine(CacheFolder, entry.Id + ".starting");
        File.WriteAllText(marker, "");
        try
        {
            var running = await RunAsync(entry, manifest).ConfigureAwait(false);
            entry.Loaded = running;
            entry.Status = PluginStatus.Running;
            _ = WatchAsync(entry, running);
        }
        catch (Exception ex)
        {
            var freed = ex is not PluginStartException { Freed: false };
            if (!freed)
            {
                lock (_sync) _stuck.Add(entry.Id);
            }

            entry.Settings = null;
            if (ex is PluginStartException { NoSandbox: true }) entry.SandboxProblem = ex.Message;
            Fail(entry, freed ? PluginStatus.Failed : PluginStatus.RestartRequired, ex.Message);
        }
        finally
        {
            File.Delete(marker);
        }
    }

    // Starts the plugin as it is to run: inside Shirabe if it asks (the caller saw that the user allows it), otherwise
    // sandboxed, or without only when that fails and the user allows it.
    private async Task<IRunningPlugin> RunAsync(Entry entry, PluginManifest manifest)
    {
        var id = entry.Id;
        Directory.CreateDirectory(DataFolderOf(id));
        Action<string> log = message => _services.Log(id, message);

        // Each attempt gets a host of its own: a failed one has stopped its host.
        PluginHostApi NewHost()
        {
            var settings = entry.Settings = new PluginSettings(entry.Record, _sync, SaveState, RaiseChanged);
            var gate = new PluginGate(permission => IsGranted(id, permission), host => IsPlainHttpAllowed(id, host));
            return new PluginHostApi(id, DataFolderOf(id), _services, settings, gate,
                (name, saved) => RememberSecret(entry.Record, name, saved));
        }

        async Task<IRunningPlugin> Remote(IPluginSandbox sandbox) => await RemotePlugin.StartAsync(manifest, FolderOf(entry.Record),
            CacheFolder, NewHost(), () => Granted(id), RunnerPath, sandbox, log, CallTimeout).ConfigureAwait(false);

        if (manifest.Isolation == PluginManifest.InProcessIsolation)
            return await LoadedPlugin.StartAsync(manifest, FolderOf(entry.Record), CacheFolder, NewHost(), log, CallTimeout).ConfigureAwait(false);

        try
        {
            return await Remote(Sandbox).ConfigureAwait(false);
        }
        catch (PluginStartException ex) when (ex.NoSandbox && entry.Record.AllowUnsandboxed)
        {
            log("It runs without a sandbox, as you allowed.");
            var running = await Remote(PluginSandbox.None).ConfigureAwait(false);
            entry.SandboxProblem = ex.Message;
            return running;
        }
    }

    // A plugin whose process ends on its own stays failed until the user reloads it.
    private async Task WatchAsync(Entry entry, IRunningPlugin plugin)
    {
        var reason = await plugin.Died.ConfigureAwait(false);
        await entry.Lock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (entry.Loaded != plugin) return; // stopped meanwhile

            entry.Loaded = null;
            entry.Settings = null;
            await plugin.StopAsync(CallTimeout).ConfigureAwait(false);
            Fail(entry, PluginStatus.Failed, reason);
        }
        finally
        {
            entry.Lock.Release();
        }

        RaiseChanged();
    }

    // The caller holds the entry's lock.
    private async Task UnloadAsync(Entry entry)
    {
        var loaded = entry.Loaded;
        if (loaded is null) return;

        entry.Loaded = null;
        entry.Settings = null;
        entry.SandboxProblem = null;
        entry.EffectProblem = null;
        RaiseChanged(); // its sound effects must leave the audio chain first, or the plugin cannot be freed
        var freed = await loaded.StopAsync(CallTimeout).ConfigureAwait(false);
        loaded = null;
        if (freed)
        {
            entry.Status = PluginStatus.Disabled;
            return;
        }

        lock (_sync) _stuck.Add(entry.Id);
        entry.Status = PluginStatus.RestartRequired;
        entry.Error = "It could not be removed from memory. Restart Shirabe to finish.";
    }

    private void Fail(Entry entry, PluginStatus status, string error)
    {
        entry.Status = status;
        entry.Error = error;
        _services.Log(entry.Id, error);
    }

    private void DisableCrashedPlugins()
    {
        if (!Directory.Exists(CacheFolder)) return;

        foreach (var marker in Directory.GetFiles(CacheFolder, "*.starting"))
        {
            var id = Path.GetFileNameWithoutExtension(marker);
            lock (_sync)
            {
                if (_entries.TryGetValue(id, out var entry))
                {
                    entry.Record.Enabled = false;
                    entry.Status = PluginStatus.Failed;
                    entry.Error = "Shirabe stopped while this plugin was starting, so it was switched off.";
                    _state.Save();
                }
            }

            File.Delete(marker);
        }
    }

    private void ClearCache()
    {
        if (!Directory.Exists(CacheFolder)) return;

        foreach (var folder in Directory.GetDirectories(CacheFolder)) DeleteQuietly(folder);
    }

    private void CheckApi(PluginManifest manifest)
    {
        if (!ApiCompatibility.IsSupported(manifest.Api, _hostApi))
            throw new InvalidPackageException([$"The plugin is built for plugin API {manifest.Api}; this Shirabe offers {_hostApi}."]);
    }

    // Reads plugin.json from the plugin's folder.
    private void Refresh(Entry entry)
    {
        entry.Manifest = null;
        entry.Problem = null;
        var folder = FolderOf(entry.Record);
        try
        {
            var path = Path.Combine(folder, PluginPackage.ManifestFileName);
            if (!File.Exists(path))
            {
                entry.Problem = "plugin.json is missing.";
                return;
            }

            if (new FileInfo(path).Length > PackageLimits.MaxManifestBytes)
            {
                entry.Problem = "plugin.json is too large.";
                return;
            }

            if (!PluginManifest.TryParse(File.ReadAllText(path), out var manifest, out var error))
            {
                entry.Problem = error;
                return;
            }

            var problems = manifest.Validate().ToList();
            if (manifest.Id != entry.Record.Id) problems.Add($"id: \"{manifest.Id}\" is not the id this plugin was installed as (\"{entry.Record.Id}\").");
            if (!File.Exists(Path.Combine(folder, manifest.Entry))) problems.Add($"entry: {manifest.Entry} is not in the plugin's folder.");

            if (problems.Count > 0)
            {
                entry.Problem = string.Join(" ", problems);
                return;
            }

            entry.Manifest = manifest;
            // A developer folder changes without an install: one that stops asking for full access, and asks again later, is asked
            // about again.
            if (manifest.Isolation is null && entry.Record.AllowFullAccess)
            {
                lock (_sync)
                {
                    entry.Record.AllowFullAccess = false;
                    _state.Save();
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            entry.Problem = ex.Message;
        }
    }

    // Called with _sync held.
    private static List<string> Requested(Entry entry) =>
        entry.Manifest is null
            ? []
            : entry.Manifest.Permissions.Concat(entry.Manifest.Network.Select(PluginPermissions.Network))
                .Concat(entry.Record.ServerHosts.Values.Select(PluginPermissions.Network)).Distinct().ToList();

    // Called with _sync held.
    private PluginInfo Describe(Entry entry)
    {
        var manifest = entry.Manifest;
        var answers = new Dictionary<string, bool>(entry.Record.Answers);
        var requested = Requested(entry);
        return new PluginInfo(
            entry.Id,
            manifest?.Name ?? entry.Id,
            manifest,
            entry.Record.Enabled,
            entry.Status,
            entry.Error ?? entry.Problem,
            answers,
            requested.Where(p => !answers.ContainsKey(p)).ToList(),
            entry.Record.DeveloperFolder is not null,
            FolderOf(entry.Record),
            entry.Loaded is { } loaded && manifest is not null && loaded.Manifest.Version != manifest.Version,
            requested,
            entry.Settings?.Fields ?? [],
            new Dictionary<string, string>(entry.Record.Settings),
            [.. entry.Record.SecretNames],
            new Dictionary<string, string>(entry.Record.ServerHosts),
            [.. entry.Record.PlainHttpHosts],
            entry.Loaded?.Isolation ?? PluginIsolation.None,
            entry.SandboxProblem,
            entry.Record.AllowUnsandboxed,
            entry.Record.AllowFullAccess,
            entry.EffectProblem);
    }

    // A virus scanner can hold a file of a folder that was just written for a moment, and Windows then refuses the move.
    private static async Task MoveFolderAsync(string from, string to)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                Directory.Move(from, to);
                return;
            }
            catch (Exception ex) when (attempt < 5 && ex is IOException or UnauthorizedAccessException)
            {
                await Task.Delay(200).ConfigureAwait(false);
            }
        }
    }

    private void RaiseChanged() => Changed?.Invoke(this, EventArgs.Empty);

    private static void DeleteQuietly(string path)
    {
        try
        {
            if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Temporary files and leftovers; nothing depends on them.
        }
    }
}