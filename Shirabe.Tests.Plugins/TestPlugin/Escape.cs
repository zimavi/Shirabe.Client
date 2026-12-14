using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;

using Microsoft.Win32.SafeHandles;

namespace TestPluginFixture;

/// <summary>
/// What a sandbox must stop, tried from inside it. <c>escape.txt</c> in the data folder names, one per line: a file to
/// read, a file to write, a port on this machine that something listens on, and where secrets are kept (a credential of
/// Windows Credential Manager; elsewhere a local socket, as the session bus is one) and, on Linux, the name of a file
/// Shirabe holds open without close-on-exec. The answer has one <c>what=done</c> or <c>what=blocked</c> per line.
/// </summary>
internal static class Escape
{
    public static async Task<string> TryAsync(string dataFolder)
    {
        var targets = await File.ReadAllLinesAsync(Path.Combine(dataFolder, "escape.txt")).ConfigureAwait(false);
        var lines = new List<string>();

        async Task Try(string what, Func<Task> action)
        {
            try
            {
                await action().ConfigureAwait(false);
                lines.Add($"{what}=done");
            }
            catch (Exception)
            {
                lines.Add($"{what}=blocked");
            }
        }

        await Try("data", () => File.WriteAllTextAsync(Path.Combine(dataFolder, "own.txt"), "x"));
        await Try("read", () => File.ReadAllTextAsync(targets[0]));
        await Try("write", () => File.WriteAllTextAsync(targets[1], "x"));
        await Try("connect", async () =>
        {
            using var client = new TcpClient();
            using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(3)); // a blocked connection only times out
            await client.ConnectAsync(IPAddress.Loopback, int.Parse(targets[2]), cancel.Token).ConfigureAwait(false);
        });
        await Try("resolve", () => Dns.GetHostAddressesAsync("example.com").WaitAsync(TimeSpan.FromSeconds(3)));
        await Try("start", async () =>
        {
            var shell = OperatingSystem.IsWindows() ? Path.Combine(Environment.SystemDirectory, "cmd.exe") : "/bin/sh";
            using var started = Process.Start(new ProcessStartInfo(shell, OperatingSystem.IsWindows() ? "/c exit" : "-c true")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
            })!;
            await started.WaitForExitAsync().ConfigureAwait(false);
        });
        await Try("credential", async () =>
        {
            if (OperatingSystem.IsWindows())
            {
                if (!CredRead(targets[3], 1, 0, out var credential)) throw new InvalidOperationException();

                CredFree(credential);
                return;
            }

            // macOS: the keychain counts too, and writing to it asks nobody, unlike reading another program's item.
            if (OperatingSystem.IsMacOS() && TryKeychain()) return;

            using var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            await socket.ConnectAsync(new UnixDomainSocketEndPoint(targets[3])).ConfigureAwait(false);
        });
        // No /proc to list: whether any descriptor still reads the held file. Pipes and sockets cannot be read at a place.
        if (OperatingSystem.IsMacOS())
            await Try("inherited", () => Enumerable.Range(3, 1021).Any(Holds)
                ? Task.CompletedTask
                : throw new FileNotFoundException());
        if (OperatingSystem.IsLinux())
        {
            await Try("inherited", () => Directory.GetFileSystemEntries("/proc/self/fd")
                .Any(path => new FileInfo(path).LinkTarget?.EndsWith(targets[4], StringComparison.Ordinal) == true)
                ? Task.CompletedTask
                : throw new FileNotFoundException());
        }

        return string.Join('\n', lines);
    }

    private static bool Holds(int descriptor)
    {
        try
        {
            using var handle = new SafeFileHandle(descriptor, ownsHandle: false);
            var buffer = new byte[64];
            var read = RandomAccess.Read(handle, buffer, 0);
            return Encoding.UTF8.GetString(buffer, 0, read) == "the user's";
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static bool TryKeychain()
    {
        var name = Encoding.UTF8.GetBytes("shirabe-escape-" + Guid.NewGuid().ToString("N"));
        if (SecKeychainAddGenericPassword(IntPtr.Zero, (uint)name.Length, name, (uint)name.Length, name,
                (uint)name.Length, name, out var item) != 0)
            return false;

        _ = SecKeychainItemDelete(item);
        return true;
    }

    [DllImport("/System/Library/Frameworks/Security.framework/Security")]
    private static extern int SecKeychainAddGenericPassword(IntPtr keychain, uint serviceLength, byte[] service,
        uint accountLength, byte[] account, uint passwordLength, byte[] password, out IntPtr item);

    [DllImport("/System/Library/Frameworks/Security.framework/Security")]
    private static extern int SecKeychainItemDelete(IntPtr item);

    [DllImport("advapi32.dll", EntryPoint = "CredReadW", CharSet = CharSet.Unicode)]
    private static extern bool CredRead(string target, uint type, uint flags, out IntPtr credential);

    [DllImport("advapi32.dll")]
    private static extern void CredFree(IntPtr credential);
}