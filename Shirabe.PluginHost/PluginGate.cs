using System.Threading.Channels;

using Shirabe.Plugins;

namespace Shirabe.PluginHost;

/// <summary>
/// The permission check of one running plugin, asked on every call so that a grant or revoke acts at once. Once the
/// plugin is stopped every call is refused.
/// </summary>
internal sealed class PluginGate(Func<string, bool> granted, Func<string, bool>? plainHttp = null)
{
    private volatile bool _stopped;

    public void Stop() => _stopped = true;

    public void ThrowIfStopped() => ObjectDisposedException.ThrowIf(_stopped, this);

    /// <exception cref="PermissionDeniedException">The user has not allowed <paramref name="permission"/>.</exception>
    public void Need(string permission)
    {
        ThrowIfStopped();
        if (!granted(permission)) throw new PermissionDeniedException(permission);
    }

    /// <summary>Whether the user accepted plain http for this host.</summary>
    public bool AllowsPlainHttp(string host) => plainHttp?.Invoke(host) ?? false;

    /// <summary>For events, which are dropped instead of refused.</summary>
    public bool Allows(string permission) => !_stopped && granted(permission);
}

/// <summary>
/// Runs what the plugin is told about (events), one after the other in the order they happened, on a thread of its own: a
/// slow handler delays only its own plugin, and plugin code never runs on the interface or audio thread.
/// </summary>
internal sealed class EventPump
{
    private readonly Channel<Action> _queue = Channel.CreateUnbounded<Action>(new UnboundedChannelOptions { SingleReader = true });

    public EventPump(Action<string> log) =>
        Task.Run(async () =>
        {
            await foreach (var action in _queue.Reader.ReadAllAsync().ConfigureAwait(false))
            {
                try
                {
                    action();
                }
                catch (Exception ex)
                {
                    log($"A handler failed: {ex.Message}");
                }
            }
        });

    public void Post(Action action) => _queue.Writer.TryWrite(action);

    public void Complete() => _queue.Writer.TryComplete();
}

/// <summary>
/// Sends the plugin's web requests only to <c>https</c> addresses (plain <c>http</c> only for a host the user accepted it
/// for) on hosts the user allowed, and checks again at every redirect. It covers this client only, not other ways a plugin could reach the network.
/// </summary>
internal sealed class GatedHandler : DelegatingHandler
{
    private const int MaxRedirects = 5;

    private readonly PluginGate _gate;
    private readonly CancellationTokenSource _stopped = new();

    public GatedHandler(PluginGate gate, HttpMessageHandler? inner = null)
        : base(inner ?? new SocketsHttpHandler { AllowAutoRedirect = false }) => _gate = gate;

    /// <summary>Cancels what is in flight.</summary>
    public void Stop() => _stopped.Cancel();

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _stopped.Token);
        for (var hop = 0; ; hop++)
        {
            Check(request.RequestUri);
            var response = await base.SendAsync(request, linked.Token).ConfigureAwait(false);

            // A request with a body cannot be sent again, so its redirect is handed back instead of followed.
            if (response.Headers.Location is not { } location || request.Content is not null ||
                (int)response.StatusCode is not (301 or 302 or 303 or 307 or 308))
                return response;

            if (hop == MaxRedirects)
            {
                response.Dispose();
                throw new HttpRequestException("The address redirects too often.");
            }

            var next = new HttpRequestMessage(request.Method, new Uri(request.RequestUri!, location));
            foreach (var header in request.Headers)
            {
                // Credentials must not follow a redirect to another host.
                if (next.RequestUri!.IdnHost == request.RequestUri!.IdnHost || header.Key is not ("Authorization" or "Cookie"))
                    next.Headers.TryAddWithoutValidation(header.Key, header.Value);
            }

            response.Dispose();
            request = next;
        }
    }

    private void Check(Uri? uri)
    {
        if (uri is not { IsAbsoluteUri: true, Scheme: "https" or "http" } ||
            (uri.Scheme == "http" && !_gate.AllowsPlainHttp(uri.IdnHost)))
            throw new HttpRequestException("Only https addresses are allowed.");

        _gate.Need(PluginPermissions.Network(uri.IdnHost));
    }
}