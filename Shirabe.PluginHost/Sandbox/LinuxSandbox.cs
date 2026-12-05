using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Shirabe.PluginHost.Sandbox;

/// <summary>
/// bubblewrap: new user, process, network, IPC and host name namespaces and a file system built from nothing. The plugin
/// sees the system's programs and libraries, the runner's folder and its own copy of itself, all read-only, its data
/// folder, an empty <c>/tmp</c> and no environment of Shirabe's. It has no network and no session bus, and ends with
/// Shirabe. It can start programs, which stay inside with it; processor time and memory are not capped.
/// </summary>
[SupportedOSPlatform("linux")]
internal sealed class BubblewrapSandbox : IPluginSandbox
{
    private const string AppArmorHint =
        "Ubuntu 24.04 and later keep programs from making user namespaces unless an AppArmor profile lets them.";

    private static readonly string[] Locale = ["LANG", "LC_ALL", "LC_CTYPE", "LC_MESSAGES", "TZ"];

    private static volatile bool _works;

    public bool Restricts => true;

    public RunnerProcess Start(SandboxRequest request)
    {
        PluginSandbox.RefuseLink(request.DataFolder);
        try
        {
            var bwrap = LinuxRunner.Find("bwrap") ?? throw new SandboxUnavailableException(
                "Plugins run in a sandbox made by bubblewrap, which is not installed. Install the package \"bubblewrap\".");
            var runnerFolder = Path.GetDirectoryName(Path.GetFullPath(request.RunnerPath))!;
            if (PluginSandbox.IsSharedFolder(runnerFolder))
                throw new InvalidOperationException($"Shirabe lies directly in \"{runnerFolder}\". Move it into a folder of its own.");

            Probe(bwrap);
            var arguments = Arguments(request, runnerFolder);
            return LinuxRunner.Start(request.DataFolder, (read, write) =>
                new ProcessStartInfo(bwrap, [.. arguments, "--", request.RunnerPath, read, write]));
        }
        catch (Exception ex) when (ex is Win32Exception or UnauthorizedAccessException or IOException or InvalidOperationException)
        {
            throw new SandboxUnavailableException($"The sandbox could not be set up: {ex.Message}");
        }
    }

    public void Forget(string dataFolder) { }

    private static List<string> Arguments(SandboxRequest request, string runnerFolder)
    {
        List<string> arguments =
        [
            "--unshare-all", "--die-with-parent", "--new-session", "--clearenv",
            "--ro-bind", "/usr", "/usr",
        ];

        // Most systems have only links here, into /usr.
        foreach (var path in (string[])["/bin", "/sbin", "/lib", "/lib32", "/lib64"])
        {
            if (new DirectoryInfo(path).LinkTarget is { } target) arguments.AddRange(["--symlink", target, path]);
            else if (Directory.Exists(path)) arguments.AddRange(["--ro-bind", path, path]);
        }

        foreach (var path in (string[])["/etc/ld.so.cache", "/etc/localtime", "/etc/dotnet"])
            arguments.AddRange(["--ro-bind-try", path, path]);
        // The empty /tmp comes before the folders below, which may lie in it (an AppImage is mounted there).
        arguments.AddRange(["--proc", "/proc", "--dev", "/dev", "--tmpfs", "/tmp"]);

        // A build that does not bring its own .NET (a developer's) needs the installed one.
        if (DotnetRoot() is { } dotnet) arguments.AddRange(["--ro-bind", dotnet, dotnet, "--setenv", "DOTNET_ROOT", dotnet]);

        arguments.AddRange(
        [
            "--ro-bind", runnerFolder, runnerFolder,
            "--ro-bind", request.ShadowFolder, request.ShadowFolder,
            "--bind", request.DataFolder, request.DataFolder,
            "--remount-ro", "/",
            "--chdir", request.DataFolder,
            "--setenv", "DOTNET_EnableDiagnostics", "0",
        ]);
        foreach (var name in Locale)
            if (Environment.GetEnvironmentVariable(name) is { } value) arguments.AddRange(["--setenv", name, value]);

        return arguments;
    }

    private static string? DotnetRoot()
    {
        if (Environment.GetEnvironmentVariable("DOTNET_ROOT") is { Length: > 0 } set) return set;

        // <root>/shared/Microsoft.NETCore.App/<version>/; a self-contained app has the runtime in its own folder.
        var runtime = new DirectoryInfo(Path.TrimEndingDirectorySeparator(RuntimeEnvironment.GetRuntimeDirectory()));
        return runtime.Parent?.Parent is { Name: "shared", Parent: { } root } ? root.FullName : null;
    }

    // Whether bubblewrap can make namespaces here at all, asked until it once could: its own message is the useful one.
    private static void Probe(string bwrap)
    {
        if (_works) return;

        using var probe = Process.Start(new ProcessStartInfo(bwrap, ["--unshare-all", "--ro-bind", "/", "/", "--", "/usr/bin/env", "true"])
        {
            UseShellExecute = false,
            RedirectStandardError = true,
        })!;
        var said = probe.StandardError.ReadToEndAsync();
        if (!probe.WaitForExit(TimeSpan.FromSeconds(10)))
        {
            probe.Kill(entireProcessTree: true);
            throw new InvalidOperationException("bubblewrap did not answer.");
        }

        if (probe.ExitCode != 0)
            throw new InvalidOperationException($"bubblewrap cannot make a sandbox on this system: {said.Result.Trim()} {AppArmorHint}");

        _works = true;
    }
}

/// <summary>
/// Inside a Flatpak, where bubblewrap cannot be used: Flatpak's own sub-sandbox, without network. <c>flatpak-spawn</c>
/// is started through the runner's <c>--launch</c> mode, which ties it to Shirabe's life; without that a runner outlives
/// a Shirabe that crashed.
/// </summary>
// shortcut: when flatpak-spawn is killed, Flatpak sends the sandbox only SIGINT, so a plugin that ignores it and never lets
// its process end keeps running, still confined, after it is disabled or Shirabe is gone. Ending it for certain means
// asking the Flatpak portal over D-Bus instead of using flatpak-spawn.
[SupportedOSPlatform("linux")]
internal sealed class FlatpakSandbox : IPluginSandbox
{
    public bool Restricts => true;

    public RunnerProcess Start(SandboxRequest request)
    {
        PluginSandbox.RefuseLink(request.DataFolder);
        try
        {
            var spawn = LinuxRunner.Find("flatpak-spawn") ??
                        throw new SandboxUnavailableException("The Flatpak runtime has no flatpak-spawn, which makes the sandbox.");
            return LinuxRunner.Start(request.DataFolder, (read, write) =>
                new ProcessStartInfo(request.RunnerPath, ["--launch", spawn, .. Arguments(request, read, write)]));
        }
        catch (Exception ex) when (ex is Win32Exception or UnauthorizedAccessException or IOException or InvalidOperationException)
        {
            throw new SandboxUnavailableException($"The sandbox could not be set up: {ex.Message}");
        }
    }

    public void Forget(string dataFolder) { }

    internal static string[] Arguments(SandboxRequest request, string read, string write) =>
    [
        "--sandbox", "--no-network", "--watch-bus",
        $"--forward-fd={read}", $"--forward-fd={write}",
        $"--sandbox-expose-path={request.DataFolder}",
        $"--sandbox-expose-path-ro={request.ShadowFolder}",
        "--env=DOTNET_EnableDiagnostics=0",
        request.RunnerPath, read, write,
    ];
}

/// <summary>Starts the Linux sandboxes' processes.</summary>
[SupportedOSPlatform("linux")]
internal static class LinuxRunner
{
    // The kernel ties "end with the parent" to the thread that started a process, and .NET ends idle pool threads: a
    // runner started from one is killed when that thread goes. So one thread, which stays, starts them all.
    private static readonly BlockingCollection<Action> Work = Begin();

    /// <summary>The program of that name on the <c>PATH</c>, never one in the current folder.</summary>
    public static string? Find(string program) => (Environment.GetEnvironmentVariable("PATH") ?? "")
        .Split(':', StringSplitOptions.RemoveEmptyEntries)
        .Where(Path.IsPathRooted)
        .Select(folder => Path.Combine(folder, program))
        .FirstOrDefault(File.Exists);

    public static RunnerProcess Start(string workingDirectory, Func<string, string, ProcessStartInfo> command)
    {
        var started = new TaskCompletionSource<RunnerProcess>();
        Work.Add(() =>
        {
            try
            {
                started.SetResult(PlainRunnerProcess.Start(workingDirectory, command));
            }
            catch (Exception ex)
            {
                started.SetException(ex);
            }
        });
        return started.Task.GetAwaiter().GetResult();
    }

    private static BlockingCollection<Action> Begin()
    {
        var work = new BlockingCollection<Action>();
        new Thread(() =>
        {
            foreach (var start in work.GetConsumingEnumerable()) start();
        })
        { IsBackground = true, Name = "Plugin runner starts" }.Start();
        return work;
    }
}