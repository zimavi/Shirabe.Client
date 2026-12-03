using System.Runtime.Loader;
using System.Text.Json;

using Shirabe.Metadata;
using Shirabe.Plugins;

namespace TestPluginFixture;

/// <summary>
/// Behaves as <c>behavior.txt</c> in its data folder says:
/// <c>start-throw</c>, <c>start-hang</c>, <c>leak</c> (keeps a reference from outside its own context, so it cannot be
/// unloaded), <c>lyrics-throw</c>, <c>lyrics-hang</c>, <c>cover:url</c> and <c>cover:url sha256</c> (what its cover
/// provider answers, which it otherwise does not), <c>metadata-throw</c>, <c>metadata-hang</c>; its two metadata providers offer what
/// <c>candidates.json</c> and <c>more.json</c> in the data folder list; anything else, or no file, is a plugin that works.
/// </summary>
public sealed class TestPlugin : IShirabePlugin
{
    private IPluginHost? _host;

    public async Task StartAsync(IPluginHost host, CancellationToken cancellationToken)
    {
        _host = host;
        var behavior = Behavior(host);
        if (behavior == "start-throw") throw new InvalidOperationException("The plugin refuses to start.");
        if (behavior == "start-hang") await Task.Delay(Timeout.Infinite).ConfigureAwait(false); // ignores the token
        if (behavior == "leak") AppDomain.CurrentDomain.SetData("shirabe.test.leak", this);

        host.Register(new Lyrics(host));
        host.Register(new Covers(host));
        host.Register(new Metadata(host, "candidates.json"));
        host.Register(new Metadata(host, "more.json"));
        host.Playback.Changed += (_, e) => Note(host, e.Reason.ToString());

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

            // Where this plugin's own copy of Shirabe.Metadata comes from, and where the shared contract comes from.
            var own = AssemblyLoadContext.GetLoadContext(typeof(MetadataDocument).Assembly)!.Name;
            var shared = AssemblyLoadContext.GetLoadContext(typeof(IShirabePlugin).Assembly)!.Name;
            var version = typeof(MetadataDocument).Assembly.GetName().Version;
            var greeting = await host.Settings.GetAsync("greeting", cancellationToken);
            return new LyricsText($"{track.Title}|{own}|{shared}|{version}|{greeting}");
        }
    }
}