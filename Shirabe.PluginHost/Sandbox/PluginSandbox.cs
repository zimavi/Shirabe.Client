using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;

namespace Shirabe.PluginHost.Sandbox;

/// <param name="RunnerPath">The program to start.</param>
/// <param name="DataFolder">The folder the plugin keeps its files in; the only one it may write.</param>
/// <param name="ShadowFolder">The copy the plugin is loaded from.</param>
internal sealed record SandboxRequest(string RunnerPath, string DataFolder, string ShadowFolder);

/// <summary>The sandbox could not be set up, so no plugin code has run.</summary>
internal sealed class SandboxUnavailableException(string message) : Exception(message);

/// <summary>Starts the process a plugin runs in.</summary>
internal interface IPluginSandbox
{
    /// <summary>Whether the process is cut off from the user's files and the network.</summary>
    bool Restricts { get; }

    /// <summary>
    /// Starts the runner with the handles of the two pipes it talks over as its arguments: the one it reads from, then the
    /// one it writes to.
    /// </summary>
    /// <exception cref="SandboxUnavailableException">This system offers no sandbox, or it cannot be set up.</exception>
    RunnerProcess Start(SandboxRequest request);

    /// <summary>Lets go of what the system keeps for the plugin with this data folder; for when the plugin is removed.</summary>
    void Forget(string dataFolder);
}

internal static class PluginSandbox
{
    public static IPluginSandbox ForThisSystem()
    {
        if (OperatingSystem.IsWindows()) return new WindowsSandbox();
        if (OperatingSystem.IsLinux()) return File.Exists("/.flatpak-info") ? new FlatpakSandbox() : new BubblewrapSandbox();
        if (OperatingSystem.IsMacOS()) return new MacSandbox();
        return new MissingSandbox();
    }

    /// <summary>Where the installed .NET is, or null for an app that brings its own.</summary>
    internal static string? DotnetRoot()
    {
        if (Environment.GetEnvironmentVariable("DOTNET_ROOT") is { Length: > 0 } set) return set;

        // <root>/shared/Microsoft.NETCore.App/<version>/; a self-contained app has the runtime in its own folder.
        var runtime = new DirectoryInfo(Path.TrimEndingDirectorySeparator(RuntimeEnvironment.GetRuntimeDirectory()));
        return runtime.Parent?.Parent is { Name: "shared", Parent: { } root } ? root.FullName : null;
    }

    /// <summary>No restrictions at all: what the user may choose for a plugin when there is no sandbox.</summary>
    public static IPluginSandbox None { get; } = new Unrestricted();

    // A plugin can write its data folder. Were the folder turned into a link, giving the plugin the folder would give it
    // whatever the link points to.
    internal static void RefuseLink(string dataFolder)
    {
        if (new DirectoryInfo(dataFolder).Attributes.HasFlag(FileAttributes.ReparsePoint))
            throw new InvalidOperationException("The plugin's data folder is a link to another folder, so the plugin is not started.");
    }

    /// <summary>
    /// Whether the folder holds more than a program would: a root, the user's folder or one above it, or one of the places
    /// things collect in. A sandbox lets a plugin read the whole folder Shirabe is in, so it must be none of these.
    /// </summary>
    internal static bool IsSharedFolder(string folder)
    {
        folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        var profile = Path.TrimEndingDirectorySeparator(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        string[] shared =
        [
            profile, Path.Combine(profile, "Downloads"),
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        ];
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return folder.Length <= Path.GetPathRoot(folder)!.Length ||
               profile.StartsWith(folder + Path.DirectorySeparatorChar, comparison) ||
               shared.Any(s => s.Length > 0 && string.Equals(folder, Path.TrimEndingDirectorySeparator(s), comparison));
    }

    private sealed class Unrestricted : IPluginSandbox
    {
        public bool Restricts => false;

        public RunnerProcess Start(SandboxRequest request) => PlainRunnerProcess.Start(request);

        public void Forget(string dataFolder) { }
    }

    private sealed class MissingSandbox : IPluginSandbox
    {
        public bool Restricts => true;

        public RunnerProcess Start(SandboxRequest request) =>
            throw new SandboxUnavailableException("This version of Shirabe has no sandbox for this system yet.");

        public void Forget(string dataFolder) { }
    }
}

/// <summary>A started runner: its pipes, its output and its end.</summary>
internal abstract class RunnerProcess : IDisposable
{
    /// <summary>
    /// Held while a runner starts. The runners' pipe ends are inheritable during that time, and two starting at once
    /// could hand each other theirs, so that one plugin could read and write another's channel.
    /// </summary>
    protected static readonly Lock Spawning = new();

    public required Stream ToRunner { get; init; }

    public required Stream FromRunner { get; init; }

    /// <summary>What the process writes to its standard output and error.</summary>
    public required IReadOnlyList<TextReader> Output { get; init; }

    public abstract int ExitCode { get; }

    public abstract Task WaitForExitAsync(CancellationToken cancellationToken = default);

    /// <exception cref="InvalidOperationException">It has ended already.</exception>
    public abstract void Kill();

    /// <summary>Ends the process if it still runs and releases what holds it; the pipes are the channel's.</summary>
    public virtual void Dispose() { }
}

internal sealed class PlainRunnerProcess : RunnerProcess
{
    private readonly Process _process;

    private PlainRunnerProcess(Process process) => _process = process;

    public override int ExitCode => _process.ExitCode;

    public override Task WaitForExitAsync(CancellationToken cancellationToken = default) => _process.WaitForExitAsync(cancellationToken);

    public override void Kill() => _process.Kill(entireProcessTree: true);

    public static RunnerProcess Start(SandboxRequest request) =>
        Start(request.DataFolder, (read, write) => new ProcessStartInfo(request.RunnerPath, [read, write]));

    /// <summary>Starts a command that hands its two arguments, the pipes' handles, to a runner.</summary>
    public static RunnerProcess Start(string workingDirectory, Func<string, string, ProcessStartInfo> command)
    {
        lock (Spawning)
        {
            var toRunner = new AnonymousPipeServerStream(PipeDirection.Out, HandleInheritability.Inheritable);
            var fromRunner = new AnonymousPipeServerStream(PipeDirection.In, HandleInheritability.Inheritable);
            try
            {
                var info = command(toRunner.GetClientHandleAsString(), fromRunner.GetClientHandleAsString());
                info.UseShellExecute = false;
                info.CreateNoWindow = true;
                info.RedirectStandardOutput = true;
                info.RedirectStandardError = true;
                info.StandardOutputEncoding = Encoding.UTF8;
                info.StandardErrorEncoding = Encoding.UTF8;
                info.WorkingDirectory = workingDirectory;
                var process = Process.Start(info) ?? throw new InvalidOperationException("The plugin runner did not start.");
                toRunner.DisposeLocalCopyOfClientHandle();
                fromRunner.DisposeLocalCopyOfClientHandle();
                return new PlainRunnerProcess(process)
                {
                    ToRunner = toRunner,
                    FromRunner = fromRunner,
                    Output = [process.StandardOutput, process.StandardError],
                };
            }
            catch
            {
                toRunner.Dispose();
                fromRunner.Dispose();
                throw;
            }
        }
    }
}