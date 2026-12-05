using System.Net.Http.Headers;

namespace Shirabe.PluginHost.Ipc;

/// <summary>
/// Shirabe's side of a runner's web requests. They go through the plugin's own client, so the allowed hosts, https and
/// every redirect are checked as for any plugin; what the runner sends is not trusted. An answer is kept here until the
/// runner has read it to its end or closed it.
/// </summary>
internal sealed class HttpBroker(HttpClient client) : IDisposable
{
    private readonly Lock _sync = new();
    private readonly Dictionary<long, (HttpResponseMessage Response, Stream Body)> _open = [];
    private long _lastId;
    private int _taken; // answers kept, and requests that may become one
    private bool _disposed;

    public async Task<HttpResponseBody> SendAsync(HttpSendBody request, CancellationToken cancellationToken)
    {
        using var message = Build(request);
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_taken == Wire.MaxOpenResponses)
                throw new HttpRequestException($"Too many answers are open at once (at most {Wire.MaxOpenResponses}); read them to their end or dispose them.");

            _taken++;
        }

        HttpResponseMessage? response = null;
        try
        {
            response = await client.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            var body = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            var url = (response.RequestMessage ?? message).RequestUri!.AbsoluteUri; // where the redirects ended
            var answer = new HttpResponseBody(0, (int)response.StatusCode, response.ReasonPhrase, response.Version.ToString(), url,
                List(response.Headers), List(response.Content.Headers));
            lock (_sync)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                _open.Add(++_lastId, (response, body));
                return answer with { Response = _lastId };
            }
        }
        catch (Exception ex)
        {
            response?.Dispose();
            lock (_sync) _taken--;
            // The client's own time limit; the runner did not give up, so for it this is not a cancellation.
            if (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested)
                throw new HttpRequestException("The request took too long.");

            throw;
        }
    }

    /// <returns>The next piece of an answer's body; empty at its end, after which the answer is closed.</returns>
    public async Task<byte[]> ReadAsync(long id, CancellationToken cancellationToken)
    {
        Stream body;
        lock (_sync)
            body = _open.TryGetValue(id, out var open) ? open.Body : throw new HttpRequestException("The answer is closed.");

        var buffer = new byte[Wire.HttpChunk];
        int read;
        try
        {
            read = await body.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            Close(id);
            throw new HttpRequestException($"The answer broke off: {ex.Message}");
        }

        if (read == 0) Close(id);
        return read == buffer.Length ? buffer : buffer[..read];
    }

    public void Close(long id)
    {
        HttpResponseMessage response;
        lock (_sync)
        {
            if (!_open.Remove(id, out var open)) return;

            _taken--;
            response = open.Response;
        }

        response.Dispose();
    }

    public void Dispose()
    {
        HttpResponseMessage[] responses;
        lock (_sync)
        {
            _disposed = true;
            responses = [.. _open.Values.Select(open => open.Response)];
            _taken -= _open.Count;
            _open.Clear();
        }

        foreach (var response in responses) response.Dispose();
    }

    private static HttpRequestMessage Build(HttpSendBody request)
    {
        if (!Uri.TryCreate(request.Url, UriKind.Absolute, out var uri)) throw new HttpRequestException("The address is not complete.");

        if (request.Content?.Length > Wire.MaxRequestBody)
            throw new HttpRequestException($"A request may carry at most {Wire.MaxRequestBody / 1024} KiB.");

        HttpMethod method;
        try
        {
            method = new HttpMethod(request.Method);
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException)
        {
            throw new HttpRequestException("That is not a method of a web request.");
        }

        if (method == HttpMethod.Connect) throw new HttpRequestException("Tunnels are not offered to plugins.");

        var message = new HttpRequestMessage(method, uri);
        if (request.Content is { } content) message.Content = new ByteArrayContent(content);
        Add(message.Headers, request.Headers);
        if (message.Content is not null) Add(message.Content.Headers, request.ContentHeaders);
        return message;
    }

    private static void Add(HttpHeaders to, HttpHeader[] headers)
    {
        foreach (var (name, value) in headers)
        {
            if (name is null || value is null || name.AsSpan().ContainsAny('\r', '\n', '\0') || value.AsSpan().ContainsAny('\r', '\n', '\0'))
                throw new HttpRequestException("A header may not hold a line break.");

            if (!Forbidden(name)) to.TryAddWithoutValidation(name, value);
        }
    }

    // What decides where a request goes and where it ends is Shirabe's to say: a forged Host could reach another site on
    // a shared server, and a wrong length could smuggle a second request behind the first.
    private static bool Forbidden(string name) =>
        name.StartsWith("Proxy-", StringComparison.OrdinalIgnoreCase) ||
        name.ToLowerInvariant() is "host" or "connection" or "keep-alive" or "transfer-encoding" or "content-length" or "te" or "trailer" or "upgrade";

    // One entry per value: several cookies cannot be joined into one.
    internal static HttpHeader[] List(HttpHeaders headers) =>
        [.. headers.NonValidated.SelectMany(header => header.Value.Select(value => new HttpHeader(header.Key, value)))];
}