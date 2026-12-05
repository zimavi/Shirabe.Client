using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;

using Microsoft.Win32.SafeHandles;

using static Shirabe.PluginHost.Sandbox.WindowsNative;

namespace Shirabe.PluginHost.Sandbox;

/// <summary>
/// An AppContainer without a single capability, one per plugin, and a job object. The process can read what every
/// AppContainer can (Windows itself, Program Files, the runner's folder), read its own copy of the plugin, and write its
/// data folder and the temporary folder Windows gives the container. It has no network, cannot start a process, may use
/// 512 MiB and ends with Shirabe.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed class WindowsSandbox : IPluginSandbox
{
    private const long MemoryCap = 512L * 1024 * 1024;

    private static readonly SecurityIdentifier AllApplicationPackages = new("S-1-15-2-1");

    public bool Restricts => true;

    /// <summary>The same folder always gets the same container, and another data folder another one.</summary>
    internal static string ProfileName(string dataFolder) => "Shirabe.Plugin." +
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(dataFolder).ToUpperInvariant())))[..32];

    public RunnerProcess Start(SandboxRequest request)
    {
        RefuseLink(request.DataFolder);
        try
        {
            var runnerFolder = Path.GetDirectoryName(Path.GetFullPath(request.RunnerPath))!;
            using var sid = Profile(ProfileName(request.DataFolder));
            var package = new SecurityIdentifier(sid.DangerousGetHandle());

            LetContainersRead(runnerFolder, request.RunnerPath);
            Grant(request.ShadowFolder, package, FileSystemRights.ReadAndExecute);
            Grant(request.DataFolder, package, FileSystemRights.Modify);
            return SandboxedRunnerProcess.Start(request, sid, Variables(request.DataFolder));
        }
        catch (Exception ex) when (ex is Win32Exception or UnauthorizedAccessException or IOException or InvalidOperationException
                                       or NotSupportedException)
        {
            throw new SandboxUnavailableException($"The Windows sandbox could not be set up: {ex.Message}");
        }
    }

    public void Forget(string dataFolder) => DeleteAppContainerProfile(ProfileName(dataFolder));

    // A plugin can write its data folder. Were the folder turned into a link, giving the plugin rights on it would give
    // them on whatever the link points to.
    private static void RefuseLink(string dataFolder)
    {
        if (new DirectoryInfo(dataFolder).Attributes.HasFlag(FileAttributes.ReparsePoint))
            throw new InvalidOperationException("The plugin's data folder is a link to another folder, so the plugin is not started.");
    }

    private static SafeSid Profile(string name)
    {
        var result = CreateAppContainerProfile(name, name, "A Shirabe plugin", IntPtr.Zero, 0, out var sid);
        if (result == AlreadyExists) result = DeriveAppContainerSidFromAppContainerName(name, out sid);
        return result == 0 ? sid : throw new Win32Exception(result, $"No AppContainer could be made (0x{result:X8}).");
    }

    // The runner shares its folder, and the .NET runtime in it, with the app. A folder in Program Files lets every
    // AppContainer read it already; one under the user's profile does not, and an update brings a new one.
    private static void LetContainersRead(string folder, string runner)
    {
        if (Allows(new DirectoryInfo(folder).GetAccessControl(), AllApplicationPackages, FileSystemRights.ReadAndExecute) &&
            Allows(new FileInfo(runner).GetAccessControl(), AllApplicationPackages, FileSystemRights.ReadAndExecute))
            return;

        // The rights pass to everything inside, so never to a folder that holds more than a program.
        if (IsSharedFolder(folder))
            throw new InvalidOperationException($"Shirabe lies directly in \"{folder}\". Move it into a folder of its own.");

        Add(folder, AllApplicationPackages, FileSystemRights.ReadAndExecute);
    }

    internal static bool IsSharedFolder(string folder)
    {
        folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string[] shared =
        [
            profile, Path.Combine(profile, "Downloads"),
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        ];
        return folder.Length <= Path.GetPathRoot(folder)!.Length ||
               shared.Any(s => s.Length > 0 && string.Equals(folder, Path.TrimEndingDirectorySeparator(s), StringComparison.OrdinalIgnoreCase));
    }

    // Only when it is missing: setting it walks everything inside, which the plugin has had its hands on.
    private static void Grant(string folder, SecurityIdentifier to, FileSystemRights rights)
    {
        if (!Allows(new DirectoryInfo(folder).GetAccessControl(), to, rights)) Add(folder, to, rights);
    }

    private static bool Allows(FileSystemSecurity security, SecurityIdentifier who, FileSystemRights rights) =>
        security.GetAccessRules(includeExplicit: true, includeInherited: true, typeof(SecurityIdentifier))
            .Cast<FileSystemAccessRule>()
            .Any(rule => rule.AccessControlType == AccessControlType.Allow && rule.IdentityReference.Equals(who) &&
                         !rule.PropagationFlags.HasFlag(PropagationFlags.InheritOnly) && rule.FileSystemRights.HasFlag(rights));

    private static void Add(string folder, SecurityIdentifier to, FileSystemRights rights)
    {
        var directory = new DirectoryInfo(folder);
        var security = directory.GetAccessControl();
        security.AddAccessRule(new FileSystemAccessRule(to, rights, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
            PropagationFlags.None, AccessControlType.Allow));
        directory.SetAccessControl(security);
    }

    // The whole environment of the runner: nothing of Shirabe's is passed on. LOCALAPPDATA must be there, and Windows
    // points TEMP and TMP at a folder of the container whatever is said here.
    private static Dictionary<string, string> Variables(string temp)
    {
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var variables = new Dictionary<string, string>
        {
            ["SystemRoot"] = windows,
            ["windir"] = windows,
            ["SystemDrive"] = Path.GetPathRoot(windows)!.TrimEnd('\\'),
            ["LOCALAPPDATA"] = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            ["TEMP"] = temp,
            ["TMP"] = temp,
            ["DOTNET_EnableDiagnostics"] = "0",
        };

        // Where a build that does not carry its own .NET finds it (a developer's build; releases carry it).
        foreach (var name in new[] { "ProgramFiles", "DOTNET_ROOT", "DOTNET_ROOT_X64", "DOTNET_ROOT_ARM64" })
        {
            if (Environment.GetEnvironmentVariable(name) is { Length: > 0 } value) variables[name] = value;
        }

        return variables;
    }

    private sealed class SandboxedRunnerProcess : RunnerProcess
    {
        private readonly Process _process;
        private readonly SafeProcessHandle _handle;
        private readonly SafeFileHandle _job;

        private SandboxedRunnerProcess(Process process, SafeProcessHandle handle, SafeFileHandle job) =>
            (_process, _handle, _job) = (process, handle, job);

        public override int ExitCode => GetExitCodeProcess(_handle, out var code) ? unchecked((int)code) : -1;

        public override Task WaitForExitAsync(CancellationToken cancellationToken = default) => _process.WaitForExitAsync(cancellationToken);

        public override void Kill() => _process.Kill();

        public override void Dispose() => _job.Dispose(); // closing the job ends what is still in it

        // What .NET's Process cannot do: start in an AppContainer, in a job from the first instruction, with these handles
        // and no others.
        public static RunnerProcess Start(SandboxRequest request, SafeSid sid, Dictionary<string, string> variables)
        {
            lock (Spawning)
            {
                var toRunner = new AnonymousPipeServerStream(PipeDirection.Out, HandleInheritability.Inheritable);
                var fromRunner = new AnonymousPipeServerStream(PipeDirection.In, HandleInheritability.Inheritable);
                var output = new AnonymousPipeServerStream(PipeDirection.In, HandleInheritability.Inheritable);
                SafeFileHandle? job = null;
                try
                {
                    job = CreateLimitedJob();
                    var process = Launch(request, sid, job, variables, toRunner, fromRunner, output);
                    toRunner.DisposeLocalCopyOfClientHandle();
                    fromRunner.DisposeLocalCopyOfClientHandle();
                    output.DisposeLocalCopyOfClientHandle();
                    return new SandboxedRunnerProcess(process.Process, process.Handle, job)
                    {
                        ToRunner = toRunner,
                        FromRunner = fromRunner,
                        Output = [new StreamReader(output, Encoding.UTF8)],
                    };
                }
                catch
                {
                    job?.Dispose();
                    toRunner.Dispose();
                    fromRunner.Dispose();
                    output.Dispose();
                    throw;
                }
            }
        }

        private static (Process Process, SafeProcessHandle Handle) Launch(SandboxRequest request, SafeSid sid, SafeFileHandle job,
            Dictionary<string, string> variables, AnonymousPipeServerStream toRunner, AnonymousPipeServerStream fromRunner,
            AnonymousPipeServerStream output)
        {
            IntPtr[] handles = [.. new[] { toRunner, fromRunner, output }.Select(p => IntPtr.Parse(p.GetClientHandleAsString()))];
            var memory = new List<IntPtr>();
            var attributes = IntPtr.Zero;
            try
            {
                IntPtr Keep(int size)
                {
                    var pointer = Marshal.AllocHGlobal(size);
                    memory.Add(pointer);
                    return pointer;
                }

                IntPtr KeepHandles(params IntPtr[] values)
                {
                    var pointer = Keep(IntPtr.Size * values.Length);
                    Marshal.Copy(values, 0, pointer, values.Length);
                    return pointer;
                }

                var size = IntPtr.Zero;
                InitializeProcThreadAttributeList(IntPtr.Zero, 3, 0, ref size); // asks for the size
                var list = Keep((int)size);
                Check(InitializeProcThreadAttributeList(list, 3, 0, ref size));
                attributes = list;

                var capabilities = Keep(Marshal.SizeOf<SecurityCapabilities>());
                Marshal.StructureToPtr(new SecurityCapabilities { AppContainerSid = sid.DangerousGetHandle() }, capabilities, false);

                void Set(int attribute, IntPtr value, int length) =>
                    Check(UpdateProcThreadAttribute(attributes, 0, attribute, value, length, IntPtr.Zero, IntPtr.Zero));

                Set(AttributeSecurityCapabilities, capabilities, Marshal.SizeOf<SecurityCapabilities>());
                Set(AttributeHandleList, KeepHandles(handles), IntPtr.Size * handles.Length);
                Set(AttributeJobList, KeepHandles(job.DangerousGetHandle()), IntPtr.Size);

                var environment = Marshal.StringToHGlobalUni(string.Concat(
                    variables.OrderBy(v => v.Key, StringComparer.OrdinalIgnoreCase).Select(v => $"{v.Key}={v.Value}\0")) + "\0");
                memory.Add(environment);

                var startup = new StartupInfoEx { AttributeList = attributes };
                startup.Info.Size = Marshal.SizeOf<StartupInfoEx>();
                startup.Info.Flags = StartfUseStdHandles;
                startup.Info.StdOutput = handles[2];
                startup.Info.StdError = handles[2];

                // A path cannot hold a quote, and the handles are numbers.
                var line = new StringBuilder($"\"{request.RunnerPath}\" {handles[0]} {handles[1]}");
                Check(CreateProcess(request.RunnerPath, line, IntPtr.Zero, IntPtr.Zero, true,
                    CreateUnicodeEnvironment | CreateNoWindow | ExtendedStartupInfoPresent, environment, request.DataFolder,
                    ref startup, out var started));

                CloseHandle(started.Thread);
                var handle = new SafeProcessHandle(started.Process, ownsHandle: true);
                var process = Process.GetProcessById(started.ProcessId);
                _ = process.SafeHandle; // opened while the handle above keeps the number from being used again
                return (process, handle);
            }
            finally
            {
                if (attributes != IntPtr.Zero) DeleteProcThreadAttributeList(attributes);
                memory.ForEach(Marshal.FreeHGlobal);
            }
        }

        private static SafeFileHandle CreateLimitedJob()
        {
            var job = CreateJobObject(IntPtr.Zero, null);
            Check(!job.IsInvalid);
            var limits = new ExtendedLimits
            {
                Basic = { LimitFlags = KillOnJobClose | LimitActiveProcess | LimitProcessMemory, ActiveProcessLimit = 1 },
                ProcessMemoryLimit = (UIntPtr)MemoryCap,
            };
            if (SetInformationJobObject(job, ExtendedLimitInformation, ref limits, Marshal.SizeOf<ExtendedLimits>())) return job;

            var error = Marshal.GetLastPInvokeError();
            job.Dispose();
            throw new Win32Exception(error);
        }

        private static void Check(bool ok)
        {
            if (!ok) throw new Win32Exception(Marshal.GetLastPInvokeError());
        }
    }
}