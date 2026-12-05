using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;

using Shirabe.PluginHost.Ipc;
using Shirabe.Plugins;
using Shirabe.Plugins.Packaging;

namespace Shirabe.PluginHost;

/// <summary>
/// A plugin in a runner process of its own. The runner is treated as hostile: it enforces nothing, every call it makes goes
/// through the plugin's <see cref="PluginHostApi"/> (and so through the permission checks), and anything that breaks the
/// protocol ends it. The operating system does not restrict the process yet.
/// </summary>
internal sealed class RemotePlugin : IRunningPlugin
{
    /// <summary>How long a runner process may take to say hello; this is Shirabe's own code, not the plugin's.</summary>
    private static readonly TimeSpan HelloTimeout = TimeSpan.FromSeconds(15);

    private static readonly TimeSpan ExitTimeout = TimeSpan.FromSeconds(2);

    // How long a process whose pipe closed may take to be gone, so that its exit code can be told; a busy machine needs
    // more than a moment.
    private static readonly TimeSpan DeathTimeout = TimeSpan.FromSeconds(10);

    private const int MaxTextLength = 16 * 1024;

    // The runners' pipe ends are inheritable while a runner starts. Two starting at once would hand each other theirs,
    // and one plugin could then read and write another's channel.
    private static readonly Lock Spawning = new();

    private const int MaxProviders = 32;

    private readonly Action<string> _log;
    private readonly HttpBroker _web;
    private readonly TaskCompletionSource<HelloBody> _hello = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource<string> _died = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Lock _sync = new();
    private Task<string>? _endReason;
    private Process? _process;
    private RpcChannel? _channel;
    private string? _shadowFolder;
    private int _providers;
    private volatile bool _stopping;
    private Task<bool>? _stopped;

    private RemotePlugin(PluginManifest manifest, PluginHostApi host, Action<string> log)
    {
        Manifest = manifest;
        Host = host;
        _log = log;
        _web = new HttpBroker(host.Http);
    }

    public static string DefaultRunnerPath { get; } =
        Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "Shirabe.PluginRunner.exe" : "Shirabe.PluginRunner");

    public PluginManifest Manifest { get; }

    public PluginHostApi Host { get; }

    public Task<string> Died => _died.Task;

    /// <summary>
    /// Copies the plugin's folder, starts a runner and has it load and start the plugin. On failure the process is gone
    /// again.
    /// </summary>
    /// <param name="granted">The permissions the user allows right now.</param>
    /// <exception cref="PluginStartException">The plugin could not be started.</exception>
    public static async Task<RemotePlugin> StartAsync(PluginManifest manifest, string sourceFolder, string shadowRoot,
        PluginHostApi host, Func<string[]> granted, string runnerPath, Action<string> log, TimeSpan timeout)
    {
        var plugin = new RemotePlugin(manifest, host, log);
        try
        {
            await Task.Run(() => plugin.Launch(sourceFolder, shadowRoot, runnerPath)).ConfigureAwait(false);
            await plugin.GreetAsync().ConfigureAwait(false);
            await plugin.StartPluginAsync(granted, timeout).ConfigureAwait(false);
            return plugin;
        }
        catch (Exception ex)
        {
            var reason = ex switch
            {
                TimeoutException => $"It did not finish starting within {timeout.TotalSeconds:0} seconds.",
                ChannelClosedException => await plugin.EndReasonAsync().ConfigureAwait(false),
                _ => ex.Message,
            };
            log($"Starting failed: {reason}");
            plugin._stopping = true;
            plugin._channel?.Dispose();
            plugin.Kill(); // a plugin that did not start is not asked to stop: it may never answer
            await plugin.StopAsync(timeout).ConfigureAwait(false);
            throw new PluginStartException(reason, freed: true);
        }
    }

    public Task<bool> StopAsync(TimeSpan timeout)
    {
        lock (_sync) return _stopped ??= StopOnceAsync(timeout);
    }

    private async Task<bool> StopOnceAsync(TimeSpan timeout)
    {
        _stopping = true;
        if (_channel is { Closed.IsCompleted: false } channel)
        {
            try
            {
                // The plugin may still use its host while it stops.
                await channel.CallAsync("stop", null).WaitAsync(timeout).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _log($"Stopping failed: {(ex is TimeoutException ? "it took too long." : ex.Message)}");
            }
        }

        Host.Stop();
        _web.Dispose();
        _channel?.Dispose();
        if (_process is { } process)
        {
            if (!await ExitsAsync(process, ExitTimeout).ConfigureAwait(false))
            {
                Kill();
                await ExitsAsync(process, ExitTimeout).ConfigureAwait(false);
            }
        }

        if (_shadowFolder is not null) PluginFolders.DeleteQuietly(_shadowFolder);
        return true;
    }

    private void Launch(string sourceFolder, string shadowRoot, string runnerPath)
    {
        if (!File.Exists(runnerPath))
            throw new FileNotFoundException($"The plugin runner is missing ({Path.GetFileName(runnerPath)}); install Shirabe again.");

        var shadow = _shadowFolder = PluginFolders.NewShadow(shadowRoot, Manifest.Id);
        PluginFolders.Copy(sourceFolder, shadow);

        lock (Spawning)
        {
            var toRunner = new AnonymousPipeServerStream(PipeDirection.Out, HandleInheritability.Inheritable);
            var fromRunner = new AnonymousPipeServerStream(PipeDirection.In, HandleInheritability.Inheritable);
            try
            {
                var info = new ProcessStartInfo(runnerPath)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    StandardOutputEncoding = Encoding.UTF8,
                    StandardErrorEncoding = Encoding.UTF8,
                    WorkingDirectory = Host.DataFolder,
                };
                info.ArgumentList.Add(toRunner.GetClientHandleAsString());
                info.ArgumentList.Add(fromRunner.GetClientHandleAsString());
                _process = Process.Start(info) ?? throw new InvalidOperationException("The plugin runner did not start.");
                toRunner.DisposeLocalCopyOfClientHandle();
                fromRunner.DisposeLocalCopyOfClientHandle();
            }
            catch (Exception ex)
            {
                toRunner.Dispose();
                fromRunner.Dispose();
                if (ex is Win32Exception) throw new InvalidOperationException($"The plugin runner could not be started: {ex.Message}");
                throw;
            }

            _channel = new RpcChannel(fromRunner, toRunner, RpcLimits.Host);
        }

        // What native code or a crash writes goes to the plugin's log.
        _ = Task.Run(() => LogOutputAsync(_process.StandardOutput));
        _ = Task.Run(() => LogOutputAsync(_process.StandardError));
        _channel.Start(AnswerAsync, OnEvent);
        _ = WatchExitAsync(_process, _channel);
        _ = WatchChannelAsync(_channel);
    }

    private async Task GreetAsync()
    {
        var closed = _channel!.Closed;
        try
        {
            await Task.WhenAny(_hello.Task, closed).WaitAsync(HelloTimeout).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            throw new InvalidOperationException("The plugin runner did not answer.");
        }

        if (!_hello.Task.IsCompleted) throw new ChannelClosedException();

        var hello = await _hello.Task.ConfigureAwait(false);
        if (hello.Protocol != Wire.Version) throw new InvalidOperationException("The plugin runner is of another version of Shirabe.");
    }

    private async Task StartPluginAsync(Func<string[]> granted, TimeSpan timeout)
    {
        var channel = _channel!;
        Forward(channel, granted);
        channel.Send("init", new InitBody(Manifest.Id, Host.DataFolder, granted(), Host.Language));

        using var give = new CancellationTokenSource();
        try
        {
            await channel.CallAsync("start", new StartBody(Path.Combine(_shadowFolder!, Manifest.Entry)), give.Token)
                .WaitAsync(timeout).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            await give.CancelAsync().ConfigureAwait(false);
            throw;
        }
    }

    // Passes on what the plugin is told, in the order of the host's event pump. The host drops what the user did not allow.
    private void Forward(RpcChannel channel, Func<string[]> granted)
    {
        void Tell(string method, Func<object> body)
        {
            try
            {
                channel.Send(method, body());
            }
            catch (FrameTooLargeException ex)
            {
                _log($"The plugin was not told \"{method}\": {ex.Message}");
            }
        }

        Host.Playback.Changed += (_, e) => Tell("playback", () => e);
        Host.Queue.Changed += (_, e) => Tell("queue", () => e);
        Host.Settings.Changed += (_, e) => Tell("setting", () => new KeyBody(e.Key));
        Host.Settings.ButtonClicked += (_, e) => Tell("button", () => new KeyBody(e.Key));
        Host.Permissions.Changed += (_, _) => Tell("permissions", () => new GrantedBody(granted()));
        Host.LanguageChanged += (_, _) => Tell("language", () => new TextBody(Host.Language));
    }

    private void OnEvent(string method, JsonElement body)
    {
        try
        {
            switch (method)
            {
                case "hello":
                    _hello.TrySetResult(Wire.Read<HelloBody>(body));
                    break;
                case "log":
                    Host.Log(Text(body));
                    break;
                case "notify":
                    Host.Notify(Text(body));
                    break;
                case "register":
                    Register(Wire.Read<RegisterBody>(body));
                    break;
                case "http.close":
                    _web.Close(Wire.Read<HttpIdBody>(body).Response);
                    break;
                default:
                    throw new ProtocolException($"An unknown event \"{method}\".");
            }
        }
        catch (ObjectDisposedException)
        {
            // Said while the plugin was being stopped.
        }
    }

    // The runner shortens what a plugin says, but the runner is not trusted to.
    private static string Text(JsonElement body)
    {
        var text = Wire.Read<TextBody>(body).Text;
        return text.Length <= MaxTextLength ? text : text[..MaxTextLength];
    }

    private void Register(RegisterBody provider)
    {
        if (++_providers > MaxProviders) throw new ProtocolException("Too many providers.");

        switch (provider.Kind)
        {
            case "lyrics":
                Host.Register(new Lyrics(this, provider.Index));
                break;
            case "cover":
                Host.Register(new Cover(this, provider.Index));
                break;
            case "metadata":
                Host.Register(new Metadata(this, provider.Index));
                break;
            default:
                throw new ProtocolException($"An unknown provider \"{provider.Kind}\".");
        }
    }

    // A call of the plugin. The host's members check the permissions.
    private async Task<object?> AnswerAsync(string method, JsonElement body, CancellationToken ct)
    {
        switch (method)
        {
            case "playback.snapshot":
                return await Host.Playback.GetSnapshotAsync(ct).ConfigureAwait(false);
            case "playback.playPause":
                await Host.Playback.PlayPauseAsync(ct).ConfigureAwait(false);
                return null;
            case "playback.next":
                await Host.Playback.NextAsync(ct).ConfigureAwait(false);
                return null;
            case "playback.previous":
                await Host.Playback.PreviousAsync(ct).ConfigureAwait(false);
                return null;
            case "playback.seek":
                await Host.Playback.SeekAsync(Wire.Read<SeekBody>(body).Position, ct).ConfigureAwait(false);
                return null;
            case "playback.volume":
                await Host.Playback.SetVolumeAsync(Wire.Read<VolumeBody>(body).Volume, ct).ConfigureAwait(false);
                return null;
            case "queue.get":
                return await Host.Queue.GetAsync(ct).ConfigureAwait(false);
            case "queue.jump":
                return await Host.Queue.JumpAsync(Wire.Read<EntryBody>(body).EntryId, ct).ConfigureAwait(false);
            case "queue.remove":
                return await Host.Queue.RemoveAsync(Wire.Read<EntryBody>(body).EntryId, ct).ConfigureAwait(false);
            case "queue.move":
                var move = Wire.Read<EntryBody>(body);
                return await Host.Queue.MoveAsync(move.EntryId, move.Index, ct).ConfigureAwait(false);
            case "queue.clearUpcoming":
                await Host.Queue.ClearUpcomingAsync(ct).ConfigureAwait(false);
                return null;
            case "settings.declare":
                await Host.Settings.DeclareAsync(Wire.Read<DeclareBody>(body).Fields, ct).ConfigureAwait(false);
                return null;
            case "settings.get":
                return await Host.Settings.GetAsync(Wire.Read<KeyBody>(body).Key, ct).ConfigureAwait(false);
            case "secrets.get":
                return await Host.Secrets.GetAsync(Wire.Read<SecretBody>(body).Name, ct).ConfigureAwait(false);
            case "secrets.set":
                var secret = Wire.Read<SecretBody>(body);
                await Host.Secrets.SetAsync(secret.Name, secret.Secret ?? throw new ProtocolException("No secret."), ct).ConfigureAwait(false);
                return null;
            case "secrets.delete":
                await Host.Secrets.DeleteAsync(Wire.Read<SecretBody>(body).Name, ct).ConfigureAwait(false);
                return null;
            case "http.send":
                return await _web.SendAsync(Wire.Read<HttpSendBody>(body), ct).ConfigureAwait(false);
            case "http.read":
                return await _web.ReadAsync(Wire.Read<HttpIdBody>(body).Response, ct).ConfigureAwait(false);
            default:
                throw new ProtocolException($"An unknown call \"{method}\".");
        }
    }

    private async Task<T?> AskAsync<T>(string method, int provider, TrackInfo track, CancellationToken cancellationToken)
    {
        var channel = _channel!;
        var answer = await channel.CallAsync(method, new FindBody(provider, track), cancellationToken).ConfigureAwait(false);
        try
        {
            return Wire.ReadOptional<T>(answer);
        }
        catch (ProtocolException ex)
        {
            _log($"Its answer was not understood, so it is stopped: {ex.Message}");
            Kill();
            throw;
        }
    }

    // The runner can end while another process it was started beside holds its pipes open, and no end of stream comes.
    private static async Task WatchExitAsync(Process process, RpcChannel channel)
    {
        try
        {
            await process.WaitForExitAsync().ConfigureAwait(false);
        }
        catch (InvalidOperationException)
        {
            return; // disposed
        }

        await Task.WhenAny(channel.Closed, Task.Delay(ExitTimeout)).ConfigureAwait(false); // what it still sent arrives first
        channel.Dispose();
    }

    private async Task WatchChannelAsync(RpcChannel channel)
    {
        await channel.Closed.ConfigureAwait(false);
        if (_stopping) return;

        var reason = await EndReasonAsync().ConfigureAwait(false);
        if (!_stopping) _died.TrySetResult(reason);
    }

    // Why the channel closed by itself; the process is gone afterwards.
    private Task<string> EndReasonAsync()
    {
        lock (_sync) return _endReason ??= FindEndReasonAsync();
    }

    private async Task<string> FindEndReasonAsync()
    {
        var violation = _channel is { Closed.IsCompleted: true } channel ? await channel.Closed.ConfigureAwait(false) : null;
        var exited = violation is null && _process is { } running && await ExitsAsync(running, DeathTimeout).ConfigureAwait(false);
        if (!exited)
        {
            Kill();
            if (_process is { } process) await ExitsAsync(process, ExitTimeout).ConfigureAwait(false);
        }

        if (violation is not null) return $"It was stopped because it broke the protocol: {violation.Message}";

        return exited ? $"Its process ended unexpectedly (exit code {_process!.ExitCode})." : "It closed its connection to Shirabe, so it was stopped.";
    }

    private void Kill()
    {
        try
        {
            _process?.Kill(entireProcessTree: true);
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or NotSupportedException or AggregateException)
        {
            // It has ended already.
        }
    }

    private static async Task<bool> ExitsAsync(Process process, TimeSpan timeout)
    {
        using var cancel = new CancellationTokenSource(timeout);
        try
        {
            await process.WaitForExitAsync(cancel.Token).ConfigureAwait(false);
            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }

    // Read in pieces of a bounded size: a plugin that writes without line breaks must not fill Shirabe's memory.
    private async Task LogOutputAsync(TextReader reader)
    {
        const int maxLine = 2000;
        const int maxLines = 1000;
        var buffer = new char[1024];
        var line = new StringBuilder();
        var lines = 0;

        void Flush()
        {
            if (line.Length == 0) return;

            if (lines++ < maxLines) _log($"[output] {line}");
            line.Clear();
        }

        try
        {
            int read;
            while ((read = await reader.ReadAsync(buffer).ConfigureAwait(false)) > 0)
            {
                foreach (var c in buffer.AsSpan(0, read))
                {
                    if (c == '\n') Flush();
                    else if (c != '\r') line.Append(c);
                    if (line.Length >= maxLine) Flush();
                }
            }

            Flush();
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            // The runner is gone.
        }
    }

    private sealed class Lyrics(RemotePlugin plugin, int index) : ILyricsProvider
    {
        public Task<LyricsText?> FindAsync(TrackInfo track, CancellationToken cancellationToken) =>
            plugin.AskAsync<LyricsText>("lyrics.find", index, track, cancellationToken);
    }

    private sealed class Cover(RemotePlugin plugin, int index) : ICoverProvider
    {
        public Task<CoverLink?> FindAsync(TrackInfo track, CancellationToken cancellationToken) =>
            plugin.AskAsync<CoverLink>("cover.find", index, track, cancellationToken);
    }

    private sealed class Metadata(RemotePlugin plugin, int index) : IMetadataProvider
    {
        public async Task<IReadOnlyList<MetadataCandidate>> FindAsync(TrackInfo track, CancellationToken cancellationToken) =>
            await plugin.AskAsync<MetadataCandidate[]>("metadata.find", index, track, cancellationToken).ConfigureAwait(false) ?? [];
    }
}