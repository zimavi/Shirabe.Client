using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;

using Shirabe.Plugins;
using Shirabe.Plugins.Packaging;

namespace Shirabe.PluginHost;

/// <summary>The plugin could not be started. <see cref="Freed"/> says whether what was loaded is gone from memory again.</summary>
internal sealed class PluginStartException(string message, bool freed) : Exception(message)
{
    public bool Freed { get; } = freed;

    /// <summary>It failed for want of a sandbox, before any of the plugin ran.</summary>
    public bool NoSandbox { get; init; }
}

/// <summary>
/// One plugin's own world: the plugin finds its dependencies in its own folder, so two plugins (or a plugin and Shirabe)
/// can use different versions of the same library. Only the contract (Shirabe.Plugins.Abstractions) comes from Shirabe, so the
/// plugin's types and Shirabe's are the same types.
/// </summary>
internal sealed class PluginLoadContext(string name, string entryPath) : AssemblyLoadContext(name, isCollectible: true)
{
    private static readonly string Shared = typeof(IShirabePlugin).Assembly.GetName().Name!;

    private readonly AssemblyDependencyResolver _resolver = new(entryPath);

    protected override Assembly? Load(AssemblyName assemblyName)
    {
        if (assemblyName.Name == Shared) return null; // the default context supplies it

        var path = _resolver.ResolveAssemblyToPath(assemblyName);
        // A plugin folder without a .deps.json still works when the library sits beside the plugin.
        path ??= Path.Combine(Path.GetDirectoryName(entryPath)!, assemblyName.Name + ".dll");
        return File.Exists(path) ? LoadFromAssemblyPath(path) : null;
    }

    protected override nint LoadUnmanagedDll(string unmanagedDllName)
    {
        var path = _resolver.ResolveUnmanagedDllToPath(unmanagedDllName);
        return path is null ? 0 : LoadUnmanagedDllFromPath(path);
    }
}

/// <summary>
/// A plugin loaded into Shirabe's own process: its context, its instance and the host object it was given. It has the
/// same access as Shirabe and can take it down.
/// </summary>
internal sealed class LoadedPlugin : IRunningPlugin
{
    private PluginLoadContext? _context;
    private IShirabePlugin? _plugin;
    private CancellationTokenSource? _starting;
    private string? _shadowFolder;

    private LoadedPlugin(PluginManifest manifest, PluginHostApi host, Action<string> log)
    {
        Manifest = manifest;
        Host = host;
        Log = log;
    }

    public PluginManifest Manifest { get; }

    public PluginHostApi Host { get; }

    public PluginIsolation Isolation => PluginIsolation.InProcess;

    /// <summary>Never: when this plugin's code takes the process down, Shirabe goes with it.</summary>
    public Task<string> Died { get; } = new TaskCompletionSource<string>().Task;

    private Action<string> Log { get; }

    /// <summary>
    /// Copies the plugin's folder (the files in the install folder stay free to be replaced while the plugin runs), loads it
    /// and starts it. Nothing of the plugin runs on the calling thread. On failure everything is stopped again.
    /// </summary>
    /// <exception cref="PluginStartException">The plugin could not be started.</exception>
    public static async Task<LoadedPlugin> StartAsync(PluginManifest manifest, string sourceFolder, string shadowRoot,
        PluginHostApi host, Action<string> log, TimeSpan timeout)
    {
        var loaded = new LoadedPlugin(manifest, host, log) { _starting = new CancellationTokenSource() };
        var failure = await loaded.TryStartAsync(sourceFolder, shadowRoot, timeout).ConfigureAwait(false);
        if (failure is null) return loaded;

        throw new PluginStartException(failure, await loaded.StopAsync(timeout).ConfigureAwait(false));
    }

    // Returns the reason as text only: an exception thrown by the plugin refers to its types and would keep it in memory,
    // so nothing that holds one may outlive this method.
    private async Task<string?> TryStartAsync(string sourceFolder, string shadowRoot, TimeSpan timeout)
    {
        try
        {
            await Task.Run(async () =>
            {
                var shadow = _shadowFolder = PluginFolders.NewShadow(shadowRoot, Manifest.Id);
                PluginFolders.Copy(sourceFolder, shadow);

                var entryPath = Path.Combine(shadow, Manifest.Entry);
                var context = _context = new PluginLoadContext(Manifest.Id, entryPath);
                var type = FindEntryType(context.LoadFromAssemblyPath(entryPath));
                var plugin = _plugin = (IShirabePlugin)Activator.CreateInstance(type)!;
                await plugin.StartAsync(Host, _starting!.Token).ConfigureAwait(false);
            }).WaitAsync(timeout).ConfigureAwait(false);
            return null;
        }
        catch (Exception ex)
        {
            Log($"Starting failed: {ex}");
            return ex is TimeoutException ? $"It did not finish starting within {timeout.TotalSeconds:0} seconds." : ex.Message;
        }
    }

    /// <summary>
    /// Asks the plugin to stop, cuts it off from Shirabe and unloads it, as far as .NET allows: a plugin that kept a thread,
    /// a timer or a static reference alive cannot be removed from memory.
    /// </summary>
    /// <returns>Whether the plugin is gone from memory. If not, only a restart of Shirabe frees it.</returns>
    public async Task<bool> StopAsync(TimeSpan timeout)
    {
        _starting?.Cancel();
        await DisposePluginAsync(this, timeout).ConfigureAwait(false);
        Host.Stop();

        var shadow = _shadowFolder;
        var gone = Release();
        for (var attempt = 0; gone.IsAlive && attempt < 20; attempt++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            if (gone.IsAlive) await Task.Delay(50).ConfigureAwait(false);
        }

        if (gone.IsAlive) return false;

        if (shadow is not null) PluginFolders.DeleteQuietly(shadow);
        return true;
    }

    private static async Task DisposePluginAsync(LoadedPlugin loaded, TimeSpan timeout)
    {
        if (loaded._plugin is not { } plugin) return;

        try
        {
            // On a pool thread: the caller may be the interface thread, and at exit that one is blocked waiting for this.
            await Task.Run(() => plugin.DisposeAsync().AsTask()).WaitAsync(timeout).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            loaded.Log($"Stopping failed: {ex.Message}");
        }
    }

    // Its own method, so that no local of the caller still points at the context when the caller checks the reference.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private WeakReference Release()
    {
        var context = _context;
        _context = null;
        _plugin = null;
        _starting?.Dispose();
        _starting = null;
        var gone = new WeakReference(context, trackResurrection: true);
        context?.Unload();
        return gone;
    }

    internal static Type FindEntryType(Assembly assembly)
    {
        var types = assembly.GetExportedTypes()
            .Where(t => t is { IsClass: true, IsAbstract: false } && typeof(IShirabePlugin).IsAssignableFrom(t) &&
                        t.GetConstructor(Type.EmptyTypes) is not null)
            .ToList();

        return types.Count == 1
            ? types[0]
            : throw new InvalidOperationException(types.Count == 0
                ? $"{assembly.GetName().Name}.dll has no public class that implements IShirabePlugin with a public parameterless constructor."
                : $"{assembly.GetName().Name}.dll has {types.Count} classes that implement IShirabePlugin; it must have one.");
    }
}

/// <summary>The copy a plugin is loaded from, so that the installed files stay free to be replaced while it runs.</summary>
internal static class PluginFolders
{
    public static string NewShadow(string root, string id) => Path.Combine(root, $"{id}-{Guid.NewGuid().ToString("N")[..8]}");

    public static void Copy(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (var file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
        {
            var target = Path.Combine(to, Path.GetRelativePath(from, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target);
        }
    }

    public static void DeleteQuietly(string folder)
    {
        try
        {
            Directory.Delete(folder, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Temporary: the next start removes what is left.
        }
    }
}