using System.IO.Pipes;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;

using Shirabe.PluginHost;
using Shirabe.PluginHost.Ipc;
using Shirabe.Plugins;

using Xunit;

namespace Shirabe.Tests;

/// <summary>A runner's web requests: both ends of the pipe in this process, with a fake web behind the permission check.</summary>
public sealed class PluginHttpBrokerTests : IDisposable
{
    private const string Page = "https://api.example.com/page";

    private readonly List<IDisposable> _open = [];
    private readonly HashSet<string> _granted = [PluginPermissions.Network("api.example.com"), PluginPermissions.Network("cdn.example.com")];
    private Func<HttpRequestMessage, Task<HttpResponseMessage>> _web = _ => Task.FromResult(new HttpResponseMessage());
    private HttpBroker _broker = null!;
    private RpcChannel _runner = null!;
    private int _reads;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        foreach (var item in Enumerable.Reverse(_open)) item.Dispose();
    }

    // What the plugin holds in the runner.
    private HttpClient Plugin()
    {
        var web = new HttpClient(new GatedHandler(new PluginGate(_granted.Contains), new Web(request => _web(request))));
        _broker = new HttpBroker(web);
        var up = Pipe();
        var down = Pipe();
        var host = new RpcChannel(up.Read, down.Write, RpcLimits.Host);
        host.Start(async (method, body, ct) =>
        {
            if (method == "http.send") return await _broker.SendAsync(Wire.Read<HttpSendBody>(body), ct);

            Interlocked.Increment(ref _reads);
            return await _broker.ReadAsync(Wire.Read<HttpIdBody>(body).Response, ct);
        }, (_, body) => _broker.Close(Wire.Read<HttpIdBody>(body).Response));
        _runner = new RpcChannel(down.Read, up.Write, RpcLimits.Runner);
        _runner.Start((_, _, _) => Task.FromResult<object?>(null), (_, _) => { });
        var plugin = new HttpClient(new PipeHttpHandler(_runner));
        _open.AddRange([web, _broker, host, _runner, plugin]);
        return plugin;
    }

    private (Stream Write, Stream Read) Pipe()
    {
        var write = new AnonymousPipeServerStream(PipeDirection.Out);
        var read = new AnonymousPipeClientStream(PipeDirection.In, write.ClientSafePipeHandle);
        _open.Add(write);
        return (write, read);
    }

    // A request as a hostile runner could write it, past what its own client would send.
    private Task<JsonElement> Raw(string method = "GET", string url = Page, HttpHeader[]? headers = null, byte[]? content = null,
        HttpHeader[]? contentHeaders = null) =>
        _runner.CallAsync("http.send", new HttpSendBody(method, url, headers ?? [], contentHeaders ?? [], content), Ct);

    private static async Task Eventually(Func<bool> condition, string what)
    {
        for (var i = 0; !condition(); i++)
        {
            Assert.True(i < 500, what);
            await Task.Delay(10, Ct);
        }
    }

    [Fact]
    public async Task A_request_and_its_answer_cross_whole()
    {
        var plugin = Plugin();
        var page = RandomNumberGenerator.GetBytes(200 * 1024);
        string? sent = null;
        _web = async request =>
        {
            sent = $"{request.Method} {request.RequestUri} {request.Headers.UserAgent} {request.Content!.Headers.ContentType} " +
                   await request.Content.ReadAsStringAsync(Ct);
            var response = new HttpResponseMessage(HttpStatusCode.Created) { Content = new ByteArrayContent(page) };
            response.Headers.Add("Set-Cookie", ["a=1; expires=Wed, 09 Jun 2027 10:18:14 GMT", "b=2"]);
            return response;
        };
        using var message = new HttpRequestMessage(HttpMethod.Put, Page) { Content = new StringContent("hello") };
        message.Headers.UserAgent.ParseAdd("Sample/1.0 (test)");

        using var answer = await plugin.SendAsync(message, Ct);

        Assert.Equal($"PUT {Page} Sample/1.0 (test) text/plain; charset=utf-8 hello", sent);
        Assert.Equal(HttpStatusCode.Created, answer.StatusCode);
        Assert.Equal(2, answer.Headers.GetValues("Set-Cookie").Count());
        Assert.Equal(page, await answer.Content.ReadAsByteArrayAsync(Ct));
        Assert.True(_reads >= 5, "the body should come in pieces"); // four of 64 KiB at most, and the end
    }

    [Fact]
    public async Task What_decides_where_a_request_goes_is_not_taken_from_the_runner()
    {
        Plugin();
        var seen = new List<string>();
        _web = request =>
        {
            seen.AddRange(request.Headers.Select(h => h.Key));
            seen.AddRange(request.Content!.Headers.NonValidated.Select(h => $"{h.Key}={h.Value}"));
            return Task.FromResult(new HttpResponseMessage());
        };

        await Raw("POST", headers:
            [
                new("Host", "evil.example.net"), new("host", "evil.example.net"), new("Proxy-Authorization", "x"),
                new("Connection", "upgrade"), new("Transfer-Encoding", "chunked"), new("Upgrade", "h2c"), new("TE", "x"),
                new("X-Kept", "yes"),
            ], content: [1, 2, 3], contentHeaders: [new("Content-Length", "999")]);

        Assert.Equal("X-Kept", Assert.Single(seen, header => !header.StartsWith("Content-Length", StringComparison.Ordinal)));
        Assert.DoesNotContain("Content-Length=999", seen);
        await Assert.ThrowsAsync<HttpRequestException>(() => Raw(headers: [new("X-A", "1\r\nHost: evil.example.net")]));
        await Assert.ThrowsAsync<HttpRequestException>(() => Raw("CONNECT"));
        await Assert.ThrowsAsync<HttpRequestException>(() => Raw("GE T"));
        await Assert.ThrowsAsync<HttpRequestException>(() => Raw(url: "/relative"));
        await Assert.ThrowsAsync<HttpRequestException>(() => Raw(url: "file:///etc/passwd"));
    }

    [Fact]
    public async Task Redirects_are_checked_in_shirabe()
    {
        var plugin = Plugin();
        _web = request => Task.FromResult(request.RequestUri!.AbsolutePath switch
        {
            "/to-cdn" => Redirect("https://cdn.example.com/file"),
            "/to-evil" => Redirect("https://evil.example.net/file"),
            _ => new HttpResponseMessage(),
        });

        using var followed = await plugin.GetAsync("https://api.example.com/to-cdn", Ct);
        var refused = await Assert.ThrowsAsync<PermissionDeniedException>(() => plugin.GetAsync("https://api.example.com/to-evil", Ct));

        Assert.Equal(new Uri("https://cdn.example.com/file"), followed.RequestMessage!.RequestUri);
        Assert.Equal("network:evil.example.net", refused.Permission);

        static HttpResponseMessage Redirect(string to) => new(HttpStatusCode.Found) { Headers = { Location = new Uri(to) } };
    }

    [Fact]
    public async Task A_request_body_is_limited_on_both_sides()
    {
        var plugin = Plugin();
        var large = new byte[Wire.MaxRequestBody + 1];

        await Assert.ThrowsAsync<HttpRequestException>(() => plugin.PostAsync(Page, new ByteArrayContent(large), Ct));
        await Assert.ThrowsAsync<HttpRequestException>(() => Raw("POST", content: large));
        using var fits = await plugin.PostAsync(Page, new ByteArrayContent(large[1..]), Ct);
        Assert.True(fits.IsSuccessStatusCode);
    }

    [Fact]
    public async Task Only_so_many_answers_are_open_at_once_and_one_read_to_its_end_is_not()
    {
        var plugin = Plugin();
        _web = _ => Task.FromResult(new HttpResponseMessage { Content = new StringContent("page") });
        Task<HttpResponseMessage> Open() => plugin.GetAsync(Page, HttpCompletionOption.ResponseHeadersRead, Ct);
        var open = new List<HttpResponseMessage>();
        for (var i = 0; i < Wire.MaxOpenResponses; i++) open.Add(await Open());

        await Assert.ThrowsAsync<HttpRequestException>(Open);

        open[0].Dispose();
        open.Add(await Open());
        Assert.Equal("page", await open[1].Content.ReadAsStringAsync(Ct)); // to its end, and not disposed
        open.Add(await Open());
        await Assert.ThrowsAsync<HttpRequestException>(Open);
        open.ForEach(response => response.Dispose());

        // Requests that are read whole at once never add up, disposed or not.
        for (var i = 0; i < 2 * Wire.MaxOpenResponses; i++) Assert.Equal("page", await plugin.GetStringAsync(Page, Ct));
    }

    [Fact]
    public async Task An_answer_that_arrives_after_the_plugin_gave_up_is_let_go()
    {
        var plugin = Plugin();
        var body = new Watched();
        var asked = new TaskCompletionSource();
        var release = new TaskCompletionSource();
        _web = async _ =>
        {
            asked.SetResult();
            await release.Task; // whatever the token says
            return new HttpResponseMessage { Content = new StreamContent(body) };
        };
        using var cancel = new CancellationTokenSource();
        var request = plugin.GetAsync(Page, cancel.Token);
        await asked.Task.WaitAsync(TimeSpan.FromSeconds(5), Ct);

        await cancel.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => request);
        release.SetResult();

        await Eventually(() => body.Closed, "Shirabe still keeps the answer");
    }

    [Fact]
    public async Task Stopping_closes_what_is_open()
    {
        var plugin = Plugin();
        var body = new Watched();
        _web = _ => Task.FromResult(new HttpResponseMessage { Content = new StreamContent(body) });
        using var answer = await plugin.GetAsync(Page, HttpCompletionOption.ResponseHeadersRead, Ct);

        _broker.Dispose();

        Assert.True(body.Closed);
        var stream = await answer.Content.ReadAsStreamAsync(Ct);
        await Assert.ThrowsAsync<IOException>(() => stream.ReadAsync(new byte[10], Ct).AsTask());
    }

    private sealed class Watched() : MemoryStream(new byte[100])
    {
        public volatile bool Closed;

        protected override void Dispose(bool disposing)
        {
            Closed = true;
            base.Dispose(disposing);
        }
    }

    private sealed class Web(Func<HttpRequestMessage, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var response = await respond(request);
            response.RequestMessage = request; // as the handler that really sends does
            return response;
        }
    }
}