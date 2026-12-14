using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Shirabe.PluginRunner;

/// <summary>What the runner does on Linux and macOS before it loads any plugin.</summary>
internal static class Unix
{
    private const int SetParentDeathSignal = 1; // PR_SET_PDEATHSIG
    private const int KillSignal = 9;
    private const int GetDescriptorFlags = 1; // F_GETFD
    private const int CloseOnExec = 1; // FD_CLOEXEC

    /// <summary>
    /// Becomes <paramref name="command"/> (a program and its arguments), which is then killed when the thread of Shirabe
    /// that started this process ends. For <c>flatpak-spawn</c>, which has no such option.
    /// </summary>
    /// <returns>Only when it failed.</returns>
    [SupportedOSPlatform("linux")]
    public static int Launch(string[] command)
    {
        if (prctl(SetParentDeathSignal, KillSignal, 0, 0, 0) == 0)
        {
            var arguments = new IntPtr[command.Length + 1]; // ends in a null
            for (var i = 0; i < command.Length; i++) arguments[i] = Marshal.StringToCoTaskMemUTF8(command[i]);
            execvp(command[0], arguments);
        }

        Console.Error.WriteLine($"{command[0]} could not be started (error {Marshal.GetLastPInvokeError()}).");
        return 71;
    }

    /// <summary>
    /// Closes what this process was handed besides its standard streams and <paramref name="keep"/>. Shirabe, or a native
    /// library in it, may hold a file or socket open without close-on-exec, and bubblewrap passes those on: a way out of
    /// the sandbox. The runtime opens its own with close-on-exec, which tells the two apart.
    /// </summary>
    [SupportedOSPlatform("linux")]
    [SupportedOSPlatform("macos")]
    public static void CloseInherited(params int[] keep)
    {
        var mac = OperatingSystem.IsMacOS();
        var folder = mac ? "/dev/fd" : "/proc/self/fd";
        var open = Directory.GetFileSystemEntries(folder).Select(path => int.Parse(Path.GetFileName(path))).ToList();
        foreach (var descriptor in open)
        {
            if (descriptor <= 2 || keep.Contains(descriptor)) continue;

            var flags = mac ? MacFcntl(descriptor, GetDescriptorFlags) : fcntl(descriptor, GetDescriptorFlags);
            if (flags < 0 || (flags & CloseOnExec) != 0) continue;

            _ = mac ? MacClose(descriptor) : close(descriptor);
        }
    }

    [DllImport("libc.so.6", SetLastError = true)]
    private static extern int prctl(int option, nuint arg2, nuint arg3, nuint arg4, nuint arg5);

    [DllImport("libc.so.6", SetLastError = true)]
    private static extern int execvp([MarshalAs(UnmanagedType.LPUTF8Str)] string file, IntPtr[] arguments);

    [DllImport("libc.so.6", SetLastError = true)]
    private static extern int fcntl(int descriptor, int command);

    [DllImport("libc.so.6", SetLastError = true)]
    private static extern int close(int descriptor);

    // F_GETFD takes no third argument, so the variadic fcntl can be declared like this on Apple silicon too.
    [DllImport("libSystem.B.dylib", EntryPoint = "fcntl", SetLastError = true)]
    private static extern int MacFcntl(int descriptor, int command);

    [DllImport("libSystem.B.dylib", EntryPoint = "close", SetLastError = true)]
    private static extern int MacClose(int descriptor);
}