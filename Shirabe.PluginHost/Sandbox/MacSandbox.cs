using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Shirabe.PluginHost.Sandbox;

/// <summary>
/// <c>sandbox-exec</c> with a profile that allows nothing but what a runner needs: the system's programs and libraries,
/// the runner's folder and the plugin's copy of itself to read, its data folder to write. No network, no keychain, no
/// other user files and no environment of Shirabe's. It needs no signing. A plugin can start programs, which stay
/// inside with it; processor time and memory are not capped.
/// </summary>
// shortcut: Apple calls sandbox-exec deprecated; App Sandbox entitlements replace it but need a signed app.
// shortcut: nothing ties the runner's life to Shirabe's: it leaves when its pipe closes, unless a plugin blocks that.
// shortcut: any path can be asked whether it exists and how large it is, as resolving paths needs that.
[SupportedOSPlatform("macos")]
internal sealed class MacSandbox : IPluginSandbox
{
    private const string Launcher = "/usr/bin/sandbox-exec";

    // Paths come in as parameters, so that no folder name can add a rule. system.sb is what Apple's own profiles start
    // from: the dynamic linker, logging and the like.
    private const string Profile = """
        (version 1)
        (deny default)
        (import "system.sb")

        (allow process-fork)
        (allow process-exec (subpath (param "RUNNER")) (subpath "/bin") (subpath "/usr/bin"))
        (allow signal (target self) (target children))
        (allow process-info* (target self) (target children))
        (allow sysctl-read)
        (allow dynamic-code-generation)

        (allow file-read-metadata)
        (allow file-read*
            (literal "/") (literal "/dev/random") (literal "/dev/urandom")
            (subpath "/bin") (subpath "/usr/bin") (subpath "/usr/lib") (subpath "/usr/share") (subpath "/System")
            (subpath "/private/var/select") (subpath "/private/var/db/timezone")
            (subpath (param "RUNNER")) (subpath (param "SHADOW")) (subpath (param "DATA")) (subpath (param "DOTNET")))
        (allow file-write* (literal "/dev/null") (subpath (param "DATA")))
        """;

    private static readonly string[] Locale = ["LANG", "LC_ALL", "LC_CTYPE", "LC_MESSAGES", "TZ"];

    private static volatile bool _works;

    public bool Restricts => true;

    public RunnerProcess Start(SandboxRequest request)
    {
        PluginSandbox.RefuseLink(request.DataFolder);
        try
        {
            if (!File.Exists(Launcher))
                throw new SandboxUnavailableException($"This system has no {Launcher}, which makes the sandbox.");

            var runner = RealPath(request.RunnerPath);
            var runnerFolder = Path.GetDirectoryName(runner)!;
            if (PluginSandbox.IsSharedFolder(runnerFolder))
                throw new InvalidOperationException($"Shirabe lies directly in \"{runnerFolder}\". Move it into a folder of its own.");

            // A build that does not bring its own .NET (a developer's) needs the installed one.
            var dotnet = PluginSandbox.DotnetRoot();
            var data = RealPath(request.DataFolder);
            string[] profile =
            [
                "-D", $"RUNNER={runnerFolder}",
                "-D", $"SHADOW={RealPath(request.ShadowFolder)}",
                "-D", $"DATA={data}",
                "-D", $"DOTNET={(dotnet is null ? "/var/empty" : RealPath(dotnet))}",
                "-p", Profile,
            ];

            Probe(profile);
            return PlainRunnerProcess.Start(request.DataFolder, (read, write) =>
            {
                var start = new ProcessStartInfo(Launcher, [.. profile, runner, read, write]);
                start.Environment.Clear();
                foreach (var name in Locale)
                    if (Environment.GetEnvironmentVariable(name) is { } value) start.Environment[name] = value;
                start.Environment["HOME"] = data;
                start.Environment["TMPDIR"] = data;
                start.Environment["DOTNET_EnableDiagnostics"] = "0";
                if (dotnet is not null) start.Environment["DOTNET_ROOT"] = dotnet;
                return start;
            });
        }
        catch (Exception ex) when (ex is Win32Exception or UnauthorizedAccessException or IOException or InvalidOperationException)
        {
            throw new SandboxUnavailableException($"The sandbox could not be set up: {ex.Message}");
        }
    }

    public void Forget(string dataFolder) { }

    // Whether this macOS still takes the profile, asked until it once did: its own message is the useful one.
    private static void Probe(string[] profile)
    {
        if (_works) return;

        using var probe = Process.Start(new ProcessStartInfo(Launcher, [.. profile, "/usr/bin/true"])
        {
            UseShellExecute = false,
            RedirectStandardError = true,
        })!;
        var said = probe.StandardError.ReadToEndAsync();
        if (!probe.WaitForExit(TimeSpan.FromSeconds(10)))
        {
            probe.Kill(entireProcessTree: true);
            throw new InvalidOperationException("sandbox-exec did not answer.");
        }

        if (probe.ExitCode != 0)
            throw new InvalidOperationException($"sandbox-exec refused the profile: {said.Result.Trim()}");

        _works = true;
    }

    // The sandbox compares the paths files really have: /var, where temporary folders are, is a link to /private/var.
    private static string RealPath(string path)
    {
        var resolved = realpath(path, IntPtr.Zero);
        if (resolved == IntPtr.Zero)
            throw new IOException($"\"{path}\" cannot be resolved (error {Marshal.GetLastPInvokeError()}).");

        try
        {
            return Marshal.PtrToStringUTF8(resolved)!;
        }
        finally
        {
            free(resolved);
        }
    }

    [DllImport("libSystem.B.dylib", SetLastError = true)]
    private static extern IntPtr realpath([MarshalAs(UnmanagedType.LPUTF8Str)] string path, IntPtr buffer);

    [DllImport("libSystem.B.dylib")]
    private static extern void free(IntPtr pointer);
}