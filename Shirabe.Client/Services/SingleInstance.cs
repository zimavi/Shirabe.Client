using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;

namespace Shirabe.Client.Services;

/// <summary>
/// One running Shirabe per data folder. A second start hands its arguments (a song, a document, an invite link) to
/// the first and ends.
/// </summary>
public sealed class SingleInstance : IDisposable
{
    private const int MaxMessage = 64 * 1024;

    private readonly CancellationTokenSource _stop = new();
    private readonly Channel<string[]> _launches = Channel.CreateUnbounded<string[]>();
    private readonly FileStream? _lock;

    private SingleInstance(FileStream? held, string pipe)
    {
        _lock = held;
        if (held is not null) _ = Task.Run(() => ServeAsync(pipe));
    }

    /// <summary>
    /// Null when another instance took the arguments, and this one should end. If that other one does not answer, this
    /// one starts all the same.
    /// </summary>
    public static SingleInstance? Claim(string dataFolder, IReadOnlyList<string> args)
    {
        var pipe = PipeName(dataFolder);
        try
        {
            Directory.CreateDirectory(dataFolder);
            return new SingleInstance(new FileStream(Path.Combine(dataFolder, "instance.lock"), FileMode.OpenOrCreate,
                FileAccess.ReadWrite, FileShare.None), pipe);
        }
        catch (IOException) // held by the first instance
        {
            return Send(pipe, args) ? null : new SingleInstance(null, pipe);
        }
        catch (UnauthorizedAccessException)
        {
            return new SingleInstance(null, pipe);
        }
    }

    /// <summary>Calls <paramref name="handle"/> with the arguments of each later start, also those made before now.</summary>
    public async void Listen(Action<string[]> handle)
    {
        await foreach (var args in _launches.Reader.ReadAllAsync().ConfigureAwait(false)) handle(args);
    }

    /// <summary>File names made whole, since the other instance runs in another folder.</summary>
    public static string[] Absolute(IEnumerable<string> args) => args.Select(arg =>
        arg.StartsWith('-') || arg.StartsWith("shirabe:", StringComparison.OrdinalIgnoreCase) ? arg
        : Uri.TryCreate(arg, UriKind.Absolute, out var uri) && uri.IsFile ? uri.LocalPath
        : Path.GetFullPath(arg)).ToArray();

    private static bool Send(string pipe, IReadOnlyList<string> args)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", pipe, PipeDirection.Out, PipeOptions.CurrentUserOnly);
            client.Connect(5000);
            // Windows lets only the program in front bring another to the front; this one passes that right on.
            if (OperatingSystem.IsWindows()) AllowSetForegroundWindow(-1);
            client.Write(JsonSerializer.SerializeToUtf8Bytes(Absolute(args)));
            return true;
        }
        catch (Exception e) when (e is IOException or TimeoutException or UnauthorizedAccessException
                                      or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }

    private async Task ServeAsync(string pipe)
    {
        var buffer = new byte[MaxMessage];
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                await using var server = new NamedPipeServerStream(pipe, PipeDirection.In, 1,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await server.WaitForConnectionAsync(_stop.Token);
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
                timeout.CancelAfter(TimeSpan.FromSeconds(5));
                var read = await server.ReadAtLeastAsync(buffer, buffer.Length, false, timeout.Token);
                if (JsonSerializer.Deserialize<string[]>(buffer.AsSpan(0, read)) is { } args)
                    _launches.Writer.TryWrite(args.OfType<string>().ToArray());
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
            {
                await Task.Delay(500); // not a spin, if the pipe cannot be made at all
            }
        }
    }

    private static string PipeName(string dataFolder)
    {
        var name = "shirabe-" +
                   Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(dataFolder))))[..16];
        if (!OperatingSystem.IsLinux() || Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR") is not { Length: > 0 } run)
            return name;

        // Each Flatpak instance has a /tmp of its own; this folder they share.
        if (Environment.GetEnvironmentVariable("FLATPAK_ID") is { Length: > 0 } app) run = Path.Combine(run, "app", app);
        return Path.Combine(run, name);
    }

    public void Dispose()
    {
        _stop.Cancel();
        _launches.Writer.TryComplete();
        _lock?.Dispose();
    }

    [DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(int processId);
}