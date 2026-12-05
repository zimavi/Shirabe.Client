using System.Text.Json;

using Shirabe.PluginHost;
using Shirabe.PluginHost.Ipc;
using Shirabe.Plugins;

namespace Shirabe.PluginRunner;

/// <summary>Loads one plugin and does what Shirabe says, until Shirabe closes the connection.</summary>
internal sealed class Runner(Stream input, Stream output)
{
    private const int MaxCandidates = 1000;

    private readonly RpcChannel _channel = new(input, output, RpcLimits.Runner);
    private readonly CancellationTokenSource _starting = new();
    private RemoteHost? _host;
    private IShirabePlugin? _plugin;

    public async Task RunAsync()
    {
        _channel.Start(AnswerAsync, OnEvent);
        _channel.Send("hello", new HelloBody(Wire.Version));
        if (await _channel.Closed.ConfigureAwait(false) is { } violation) Console.Error.WriteLine(violation.Message);
    }

    // On the reading thread, so that "init" is done before anything that follows it.
    private void OnEvent(string method, JsonElement body)
    {
        if (method == "init") _host = new RemoteHost(_channel, Wire.Read<InitBody>(body));
        else _host?.OnEvent(method, body);
    }

    private async Task<object?> AnswerAsync(string method, JsonElement body, CancellationToken cancellationToken)
    {
        var host = _host ?? throw new ProtocolException("A call before \"init\".");
        switch (method)
        {
            case "start":
                await StartAsync(host, Wire.Read<StartBody>(body).EntryPath, cancellationToken).ConfigureAwait(false);
                return null;
            case "stop":
                await _starting.CancelAsync().ConfigureAwait(false);
                if (_plugin is { } plugin) await plugin.DisposeAsync().ConfigureAwait(false);
                return null;
            case "lyrics.find":
                var lyrics = Wire.Read<FindBody>(body);
                return await host.Provider<ILyricsProvider>(lyrics.Provider).FindAsync(lyrics.Track, cancellationToken).ConfigureAwait(false);
            case "cover.find":
                var cover = Wire.Read<FindBody>(body);
                return await host.Provider<ICoverProvider>(cover.Provider).FindAsync(cover.Track, cancellationToken).ConfigureAwait(false);
            case "metadata.find":
                var search = Wire.Read<FindBody>(body);
                var found = await host.Provider<IMetadataProvider>(search.Provider).FindAsync(search.Track, cancellationToken).ConfigureAwait(false);
                var fit = Wire.Fit(found?.Take(MaxCandidates) ?? [], out var leftOut);
                if (leftOut > 0) host.Log($"{leftOut} result(s) were refused: the answer of a search may be 1 MiB in all.");
                return fit;
            default:
                throw new ProtocolException($"An unknown call \"{method}\".");
        }
    }

    private async Task StartAsync(RemoteHost host, string entryPath, CancellationToken cancellationToken)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(_starting.Token, cancellationToken);
        try
        {
            var context = new PluginLoadContext(host.PluginId, entryPath);
            var type = LoadedPlugin.FindEntryType(context.LoadFromAssemblyPath(entryPath));
            var plugin = _plugin = (IShirabePlugin)Activator.CreateInstance(type)!;
            await plugin.StartAsync(host, linked.Token).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex); // the whole of it, for the plugin's log
            throw;
        }
    }
}