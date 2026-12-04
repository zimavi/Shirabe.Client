namespace Shirabe.PluginHost;

/// <summary>
/// A provider of a running plugin. A call is made only while the user allows it (checked at that moment), runs off the
/// calling thread, is cut off after the call timeout (ten seconds), and counts as "nothing to offer" when the plugin throws.
/// </summary>
public sealed class GuardedProvider<T> where T : class
{
    private readonly T _provider;
    private readonly string _permission;
    private readonly Func<string, bool> _granted;
    private readonly TimeSpan _timeout;
    private readonly Action<string> _log;

    internal GuardedProvider(string pluginId, string pluginName, T provider, string permission, Func<string, bool> granted,
        TimeSpan timeout, Action<string> log)
    {
        PluginId = pluginId;
        PluginName = pluginName;
        (_provider, _permission, _granted, _timeout, _log) = (provider, permission, granted, timeout, log);
    }

    public string PluginId { get; }

    /// <summary>For the source line, such as "Lyrics from ExampleLyrics".</summary>
    public string PluginName { get; }

    /// <summary>Adds a line to the plugin's log, such as why an answer of it was not used.</summary>
    public void Log(string message) => _log(message);

    /// <returns>What the provider answered, or default when it may not be asked, failed, or took too long.</returns>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    public async Task<TResult?> CallAsync<TResult>(Func<T, CancellationToken, Task<TResult?>> call, CancellationToken cancellationToken)
    {
        if (!_granted(_permission)) return default;

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(_timeout);
        try
        {
            // WaitAsync lets go of a plugin that ignores its token.
            return await Task.Run(() => call(_provider, timeout.Token), CancellationToken.None)
                .WaitAsync(_timeout, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            // A call that heeds its token ends as cancelled, one that ignores it as a TimeoutException: both took too long.
            var late = ex is TimeoutException || timeout.IsCancellationRequested;
            _log($"{PluginName} gave no answer: {(late ? "it took too long." : ex.Message)}");
            return default;
        }
    }
}