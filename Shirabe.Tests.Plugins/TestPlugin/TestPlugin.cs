using System.Runtime.Loader;
using System.Security.Cryptography;
using System.Text.Json;

using Shirabe.Metadata;
using Shirabe.Plugins;

namespace TestPluginFixture;

/// <summary>
/// Behaves as <c>behavior.txt</c> in its data folder says:
/// <c>start-throw</c>, <c>start-hang</c>, <c>leak</c> (keeps a reference from outside its own context, so it cannot be
/// unloaded), <c>lyrics-throw</c>, <c>lyrics-hang</c>, <c>cover:url</c> and <c>cover:url sha256</c> (what its cover
/// provider answers, which it otherwise does not), <c>metadata-throw</c>, <c>metadata-hang</c>; its two metadata providers offer what
/// <c>candidates.json</c> and <c>more.json</c> in the data folder list; <c>start-crash</c> and <c>lyrics-crash</c> end the
/// process with exit code 42, <c>lyrics-host</c> answers with what the host's members gave, <c>lyrics-escape</c> tries what a sandbox must stop
/// (see <c>Escape</c>), <c>lyrics-fetch</c> posts to the
/// server of the settings and answers <c>status|length|sha256</c> of what came back, <c>lyrics-flood</c> writes to
/// the console; anything else, or no file, is a plugin that works. <c>pid.txt</c> says which process it runs in.
/// </summary>
public sealed class TestPlugin : IShirabePlugin
{
    private IPluginHost? _host;

    public async Task StartAsync(IPluginHost host, CancellationToken cancellationToken)
    {
        _host = host;
        var behavior = Behavior(host);
        File.WriteAllText(Path.Combine(host.DataFolder, "pid.txt"), Environment.ProcessId.ToString());
        if (behavior == "start-throw") throw new InvalidOperationException("The plugin refuses to start.");
        if (behavior == "start-hang") await Task.Delay(Timeout.Infinite).ConfigureAwait(false); // ignores the token
        if (behavior == "leak") AppDomain.CurrentDomain.SetData("shirabe.test.leak", this);
        if (behavior == "start-crash") Environment.Exit(42);

        host.Register(new Lyrics(host));
        host.Register(new Covers(host));
        host.Register(new Metadata(host, "candidates.json"));
        host.Register(new Metadata(host, "more.json"));
        if (behavior.StartsWith("dsp-", StringComparison.Ordinal)) host.Register(new Effect(behavior == "dsp-unmarked"));
        host.Playback.Changed += (_, e) => Note(host, e.Reason.ToString());
        host.Queue.Changed += (_, e) => Note(host, "queue:" + e.Entries.Count);
        host.Permissions.Changed += (_, _) => Note(host, "permissions:queue.edit=" + host.Permissions.IsGranted(PluginPermissions.QueueEdit));
        host.LanguageChanged += (_, _) => Note(host, "language:" + host.Language);

        await host.Settings.DeclareAsync(
        [
            new SettingField("greeting", SettingKind.Text, "Greeting", Default: "hi"),
            new SettingField("loud", SettingKind.Bool, "Loud", Default: "false"),
            new SettingField("volume", SettingKind.Number, "Volume", Default: "0.5"),
            new SettingField("mode", SettingKind.Choice, "Mode", Default: "a", Choices: [new("a", "A"), new("b", "B")]),
            new SettingField("token", SettingKind.Secret, "Token"),
            new SettingField("server", SettingKind.ServerAddress, "Server"),
            new SettingField("ping", SettingKind.Button, "Ping"),
        ], cancellationToken);
        host.Settings.Changed += (_, e) => Note(host, "changed:" + e.Key);
        host.Settings.ButtonClicked += async (_, e) =>
        {
            Note(host, "button:" + e.Key);
            await host.Secrets.SetAsync("pinged", "1");
        };
    }

    private static void Note(IPluginHost host, string line) =>
        File.AppendAllText(Path.Combine(host.DataFolder, "events.txt"), line + "\n");

    public async ValueTask DisposeAsync()
    {
        if (_host is not { } host) return;

        // Without ConfigureAwait(false), as a plugin author may well write it.
        await Task.Delay(20);
        Note(host, "stopped");
    }

    internal static string Behavior(IPluginHost host)
    {
        var path = Path.Combine(host.DataFolder, "behavior.txt");
        return File.Exists(path) ? File.ReadAllText(path).Trim() : "";
    }

    private sealed class Effect(bool unmarked) : IDspProcessorFactory
    {
        public string Name => "Halve";

        public DspStage Stage => DspStage.Character;

        public IDspProcessor Create() => unmarked ? new Unmarked() : new Marked();
    }

    private sealed class Marked : IDspProcessor
    {
        public void Prepare(DspFormat format, int maxFrames) { }

        [RealTimeSafe]
        public void Process(Span<float> interleaved)
        {
            for (var i = 0; i < interleaved.Length; i++) interleaved[i] *= 0.5f;
        }

        [RealTimeSafe]
        public void Reset() { }

        public void Dispose() { }
    }

    private sealed class Unmarked : IDspProcessor
    {
        public void Prepare(DspFormat format, int maxFrames) { }

        public void Process(Span<float> interleaved) { }

        [RealTimeSafe]
        public void Reset() { }

        public void Dispose() { }
    }

    private sealed class Covers(IPluginHost host) : ICoverProvider
    {
        public Task<CoverLink?> FindAsync(TrackInfo track, CancellationToken cancellationToken)
        {
            Note(host, "cover:" + track.Title);
            var behavior = Behavior(host);
            if (!behavior.StartsWith("cover:", StringComparison.Ordinal)) return Task.FromResult<CoverLink?>(null);

            var parts = behavior["cover:".Length..].Split(' ', 2);
            return Task.FromResult<CoverLink?>(new CoverLink(parts[0], parts.Length > 1 ? parts[1] : null));
        }
    }

    private sealed class Metadata(IPluginHost host, string file) : IMetadataProvider
    {
        public async Task<IReadOnlyList<MetadataCandidate>> FindAsync(TrackInfo track, CancellationToken cancellationToken)
        {
            if (Behavior(host) == "metadata-throw") throw new InvalidOperationException("The source is down.");
            if (Behavior(host) == "metadata-hang") await Task.Delay(Timeout.Infinite).ConfigureAwait(false);

            var path = Path.Combine(host.DataFolder, file);
            if (!File.Exists(path)) return [];

            // Lazily, as a plugin may well answer.
            var listed = JsonSerializer.Deserialize<string?[][]>(await File.ReadAllTextAsync(path, cancellationToken))!;
            return listed.Select(c => new MetadataCandidate(c[0]!, c[1], c[2]!)).ToList();
        }
    }

    private sealed class Lyrics(IPluginHost host) : ILyricsProvider
    {
        public async Task<LyricsText?> FindAsync(TrackInfo track, CancellationToken cancellationToken)
        {
            var behavior = Behavior(host);
            if (behavior == "lyrics-throw") throw new InvalidOperationException("No lyrics today.");
            if (behavior == "lyrics-hang") await Task.Delay(Timeout.Infinite).ConfigureAwait(false);
            if (behavior == "lyrics-crash") Environment.Exit(42);
            if (behavior == "lyrics-escape") return new LyricsText(await Escape.TryAsync(host.DataFolder).ConfigureAwait(false));
            if (behavior == "lyrics-fetch") return new LyricsText(await Fetch(cancellationToken).ConfigureAwait(false));
            if (behavior == "lyrics-host") return new LyricsText(await UseHost(cancellationToken).ConfigureAwait(false));
            if (behavior == "lyrics-flood") Console.WriteLine("written to the console " + new string('x', 5000));

            // Where this plugin's own copy of Shirabe.Metadata comes from, and where the shared contract comes from.
            var own = AssemblyLoadContext.GetLoadContext(typeof(MetadataDocument).Assembly)!.Name;
            var shared = AssemblyLoadContext.GetLoadContext(typeof(IShirabePlugin).Assembly)!.Name;
            var version = typeof(MetadataDocument).Assembly.GetName().Version;
            var greeting = await host.Settings.GetAsync("greeting", cancellationToken);
            return new LyricsText($"{track.Title}|{own}|{shared}|{version}|{greeting}");
        }

        // Posts to the server of the settings and says what came back.
        private async Task<string> Fetch(CancellationToken cancellationToken)
        {
            var server = await host.Settings.GetAsync("server", cancellationToken).ConfigureAwait(false);
            using var response = await host.Http.PostAsync(server, new StringContent("ping"), cancellationToken).ConfigureAwait(false);
            var body = await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
            return $"{(int)response.StatusCode}|{body.Length}|{Convert.ToHexString(SHA256.HashData(body))}";
        }

        // One line per member of the host, so that a test sees what arrives on the plugin's side.
        private async Task<string> UseHost(CancellationToken cancellationToken)
        {
            var lines = new List<string>();

            async Task Try(string what, Func<Task<object?>> call)
            {
                try
                {
                    lines.Add($"{what}={await call().ConfigureAwait(false)}");
                }
                catch (PermissionDeniedException ex)
                {
                    lines.Add($"{what}=denied:{ex.Permission}");
                }
                catch (Exception ex)
                {
                    lines.Add($"{what}={ex.GetType().Name}");
                }
            }

            async Task<object?> Done(Task call)
            {
                await call.ConfigureAwait(false);
                return "done";
            }

            await Try("snapshot", async () => (await host.Playback.GetSnapshotAsync(cancellationToken)).State);
            await Try("playPause", () => Done(host.Playback.PlayPauseAsync(cancellationToken)));
            await Try("next", () => Done(host.Playback.NextAsync(cancellationToken)));
            await Try("previous", () => Done(host.Playback.PreviousAsync(cancellationToken)));
            await Try("seek", () => Done(host.Playback.SeekAsync(TimeSpan.FromSeconds(7), cancellationToken)));
            await Try("volume", () => Done(host.Playback.SetVolumeAsync(0.25, cancellationToken)));
            await Try("queue", async () => (await host.Queue.GetAsync(cancellationToken)).Count);
            await Try("jump", async () => await host.Queue.JumpAsync("a", cancellationToken));
            await Try("remove", async () => await host.Queue.RemoveAsync("a", cancellationToken));
            await Try("move", async () => await host.Queue.MoveAsync("a", 1, cancellationToken));
            await Try("clear", () => Done(host.Queue.ClearUpcomingAsync(cancellationToken)));
            await Try("save", () => Done(host.Secrets.SetAsync("key", "value", cancellationToken)));
            await Try("secret", async () => await host.Secrets.GetAsync("key", cancellationToken));
            await Try("forget", () => Done(host.Secrets.DeleteAsync("key", cancellationToken)));
            await Try("gone", async () => await host.Secrets.GetAsync("key", cancellationToken) ?? "null");
            await Try("unnamed", async () => await host.Secrets.GetAsync(" ", cancellationToken));
            await Try("http", async () => (await host.Http.GetAsync("https://unlisted.invalid/", cancellationToken)).StatusCode);
            await Try("language", () => Task.FromResult<object?>(host.Language));
            await Try("granted", () => Task.FromResult<object?>(host.Permissions.IsGranted(PluginPermissions.QueueEdit)));
            host.Log("a line from the plugin");
            host.Notify("a message from the plugin");
            return string.Join('\n', lines);
        }
    }
}