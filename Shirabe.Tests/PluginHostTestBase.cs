using Shirabe.PluginHost;
using Shirabe.PluginHost.Sandbox;
using Shirabe.Plugins;
using Shirabe.Plugins.Packaging;

using Xunit;

namespace Shirabe.Tests;

/// <summary>Setup shared by the tests that load a real plugin (Shirabe.Tests.Plugins/TestPlugin) from disk.</summary>
public abstract class PluginHostTestBase : IAsyncLifetime
{
    protected const string Id = "test.shirabe.plugin";

    protected static readonly string Fixture = Path.Combine(AppContext.BaseDirectory, "PluginFixtures", "TestPlugin");

    protected readonly string _work = Path.Combine(Path.GetTempPath(), "shirabe-plugin-tests-" + Guid.NewGuid().ToString("N"));
    protected readonly string _root;
    protected readonly FakeServices _services = new();
    private readonly List<PluginManager> _managers = [];

    protected PluginHostTestBase()
    {
        _root = Path.Combine(_work, "data");
    }

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public async ValueTask DisposeAsync()
    {
        foreach (var manager in _managers)
        {
            await manager.StopAllAsync();
            // What the system keeps for a plugin that was run; the folders are new with every test.
            foreach (var plugin in manager.Plugins) manager.Sandbox.Forget(Path.Combine(_root, "plugin-data", plugin.Id));
        }

        try
        {
            if (Directory.Exists(_work)) Directory.Delete(_work, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A copy that could not be unloaded is still locked; it is in the temp folder.
        }
    }

    private protected PluginManager NewManager(TimeSpan? timeout = null, bool safeMode = false, IPluginSandbox? sandbox = null)
    {
        var manager = new PluginManager(_root, _services)
        {
            CallTimeout = timeout ?? TimeSpan.FromSeconds(10),
            SafeMode = safeMode,
            // Where Shirabe has no sandbox yet, the tests run their plugins without one.
            Sandbox = sandbox ?? (OperatingSystem.IsMacOS() ? PluginSandbox.None : PluginSandbox.ForThisSystem()),
        };
        _managers.Add(manager);
        return manager;
    }

    protected string Pack(Func<PluginManifest, PluginManifest>? change = null)
    {
        var folder = Path.Combine(_work, "package-" + Guid.NewGuid().ToString("N"));
        CopyFolder(Fixture, folder);
        if (change is not null)
        {
            var manifest = PluginManifest.TryParse(File.ReadAllText(Path.Combine(folder, "plugin.json")), out var m, out _) ? m : throw new InvalidOperationException();
            File.WriteAllText(Path.Combine(folder, "plugin.json"), change(manifest).ToJson());
        }

        var package = folder + PluginPackage.Extension;
        PluginPackage.Pack(folder, package);
        return package;
    }

    protected static PluginManifest Copy(PluginManifest m, string? version = null, string? api = null, IReadOnlyList<string>? permissions = null,
        IReadOnlyList<string>? network = null, string? isolation = null) => new()
        {
            Id = m.Id,
            Name = m.Name,
            Version = version ?? m.Version,
            Api = api ?? m.Api,
            Entry = m.Entry,
            Authors = m.Authors,
            Description = m.Description,
            License = m.License,
            Permissions = permissions ?? m.Permissions,
            Network = network ?? m.Network,
            Isolation = isolation ?? m.Isolation,
        };

    protected static void CopyFolder(string from, string to)
    {
        foreach (var file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
        {
            var target = Path.Combine(to, Path.GetRelativePath(from, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target);
        }
    }

    /// <summary>What the plugin noted it was told, read in a way that lets it go on writing, also on Windows.</summary>
    protected string[] EventLines()
    {
        var path = Path.Combine(_root, "plugin-data", Id, "events.txt");
        if (!File.Exists(path)) return [];

        using var reader = new StreamReader(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite));
        return reader.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries);
    }

    protected void Behave(string behavior)
    {
        var folder = Path.Combine(_root, "plugin-data", Id);
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "behavior.txt"), behavior);
    }

    protected static Dictionary<string, bool> AllAllowed(PluginInfo info) =>
        info.Manifest!.Permissions.Concat(info.Manifest.Network.Select(PluginPermissions.Network)).ToDictionary(p => p, _ => true);

    /// <summary>The fixture as a plugin that asks to run inside the app.</summary>
    protected string PackInProcess() => Pack(m => Copy(m, isolation: PluginManifest.InProcessIsolation));

    protected async Task<PluginManager> InstalledAndRunning(bool inProcess = false)
    {
        var manager = NewManager();
        var info = await manager.InstallAsync(inProcess ? PackInProcess() : Pack());
        await manager.EnableAsync(Id, AllAllowed(info));
        if (inProcess) await manager.AllowFullAccessAsync(Id, true);
        return manager;
    }

    protected static Task<LyricsText?> Ask(GuardedProvider<ILyricsProvider> provider) =>
        provider.CallAsync<LyricsText>((p, ct) => p.FindAsync(new TrackInfo("Song", ["Artist"]), ct), TestContext.Current.CancellationToken);
}