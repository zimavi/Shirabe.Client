using System.Net;

namespace Shirabe.PluginHost.Ipc;

/// <summary>
/// The runner's side of a plugin's web requests: Shirabe sends them (see <see cref="HttpBroker"/>), and the body of an
/// answer is fetched piece by piece as the plugin reads it, so a plugin that reads slowly holds nothing up.
/// </summary>
internal sealed class PipeHttpHandler(RpcChannel channel) : HttpMessageHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        byte[]? content = null;
        if (request.Content is { } given)
        {
            // shortcut: the whole body goes in one message; send it in pieces when a plugin needs to upload more.
            content = await given.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
            if (content.Length > Wire.MaxRequestBody)
                throw new HttpRequestException($"A request may carry at most {Wire.MaxRequestBody / 1024} KiB.");
        }

        var send = new HttpSendBody(request.Method.Method, request.RequestUri!.AbsoluteUri, HttpBroker.List(request.Headers),
            request.Content is null ? [] : HttpBroker.List(request.Content.Headers), content);
        HttpResponseBody answer;
        try
        {
            answer = Wire.Read<HttpResponseBody>(await channel.CallAsync("http.send", send, cancellationToken,
                // Given up while the answer was on its way: Shirabe keeps it until told.
                abandoned: late => Close(Wire.Read<HttpResponseBody>(late).Response)).ConfigureAwait(false));
        }
        catch (Exception ex) when (ex is ChannelClosedException or FrameTooLargeException)
        {
            throw new HttpRequestException(ex.Message, ex);
        }

        request.RequestUri = new Uri(answer.Url); // as after redirects that the client followed itself
        var response = new HttpResponseMessage((HttpStatusCode)answer.Status)
        {
            ReasonPhrase = answer.Reason,
            Version = Version.Parse(answer.Version),
            RequestMessage = request,
            Content = new StreamContent(new Body(channel, answer.Response)),
        };
        foreach (var (name, value) in answer.Headers) response.Headers.TryAddWithoutValidation(name, value);
        foreach (var (name, value) in answer.ContentHeaders) response.Content.Headers.TryAddWithoutValidation(name, value);
        return response;
    }

    private void Close(long response) => channel.Send("http.close", new HttpIdBody(response));

    private sealed class Body(RpcChannel channel, long response) : Stream
    {
        private byte[] _piece = [];
        private int _used;
        private bool _ended; // Shirabe has closed the answer
        private bool _disposed;

        public override bool CanRead => !_disposed;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (buffer.Length == 0) return 0;

            if (_used == _piece.Length && !_ended)
            {
                try
                {
                    _piece = Wire.Read<byte[]>(await channel.CallAsync("http.read", new HttpIdBody(response), cancellationToken).ConfigureAwait(false));
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    Dispose(); // a piece may be on its way and would be missing, so there is no reading on
                    throw;
                }
                catch (Exception ex) when (ex is HttpRequestException or ChannelClosedException)
                {
                    throw new IOException(ex.Message, ex);
                }

                _used = 0;
                _ended = _piece.Length == 0;
            }

            var count = Math.Min(buffer.Length, _piece.Length - _used);
            _piece.AsMemory(_used, count).CopyTo(buffer);
            _used += count;
            return count;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        // Blocking is harmless here: the answer arrives on the channel's own reading thread.
        public override int Read(byte[] buffer, int offset, int count) => ReadAsync(buffer, offset, count, default).GetAwaiter().GetResult();

        public override void Flush() { }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing && !_disposed)
            {
                _disposed = true;
                if (!_ended) channel.Send("http.close", new HttpIdBody(response));
            }

            base.Dispose(disposing);
        }
    }
}