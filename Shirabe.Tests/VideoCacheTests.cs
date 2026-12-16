using System.Net;
using System.Security.Cryptography;

using Shirabe.Library;

using Xunit;

namespace Shirabe.Tests;

/// <summary>Linked videos: downloaded with checks, and kept while there is room.</summary>
public sealed class VideoCacheTests : IDisposable
{
    private const string Url = "https://example.com/video.webm";

    private static readonly byte[] Bytes = [1, 2, 3, 4, 5, 6, 7, 8];
    private static readonly string Hash = Convert.ToHexString(SHA256.HashData(Bytes)).ToLowerInvariant();

    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"shirabe-video-{Guid.NewGuid():N}");
    private readonly FakeWeb _web = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        if (Directory.Exists(_folder)) Directory.Delete(_folder, recursive: true);
    }

    private sealed class FakeWeb : HttpMessageHandler
    {
        public int Requests { get; private set; }

        public Func<HttpResponseMessage> Respond { get; set; } = () =>
            new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Bytes) };

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Requests++;
            return Task.FromResult(Respond());
        }
    }

    private sealed class Reports : IProgress<double>
    {
        public List<double> Values { get; } = [];

        public void Report(double value) => Values.Add(value);
    }

    private VideoCache Cache(long maxFile = 100, long maxTotal = 1000) => new(_folder, _web, maxFile, maxTotal);

    private string[] Files() => Directory.Exists(_folder) ? Directory.GetFiles(_folder) : [];

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_video_is_downloaded_once_and_found_afterwards(bool withHash)
    {
        var cache = Cache();
        var sha = withHash ? Hash : null;
        var progress = new Reports();
        Assert.Null(cache.Find(Url, sha));

        var path = await cache.FetchAsync(Url, sha, progress, Ct);

        Assert.Equal(Bytes, await File.ReadAllBytesAsync(path!, Ct));
        Assert.Equal(1, progress.Values[^1]);
        Assert.Equal(path, cache.Find(Url, sha));
        Assert.Equal(path, await cache.FetchAsync(Url, sha, cancellationToken: Ct));
        Assert.Equal(1, _web.Requests);
        Assert.Single(Files());
    }

    [Theory]
    [InlineData("http://example.com/video.webm")]
    [InlineData("https://user:secret@example.com/video.webm")]
    [InlineData("file:///C:/video.webm")]
    public async Task Only_https_without_a_password_is_asked(string url)
    {
        Assert.Null(await Cache().FetchAsync(url, null, cancellationToken: Ct));
        Assert.Equal(0, _web.Requests);
    }

    [Fact]
    public async Task A_bad_download_leaves_nothing_behind()
    {
        Assert.Null(await Cache().FetchAsync(Url, new string('0', 64), cancellationToken: Ct)); // not the promised one
        Assert.Null(await Cache(maxFile: 7).FetchAsync(Url, null, cancellationToken: Ct)); // says it is too large

        _web.Respond = () => new HttpResponseMessage(HttpStatusCode.OK) { Content = new UnsizedContent(Bytes) };
        Assert.Null(await Cache(maxFile: 7).FetchAsync(Url, null, cancellationToken: Ct)); // turns out too large

        _web.Respond = () => new HttpResponseMessage(HttpStatusCode.NotFound);
        Assert.Null(await Cache().FetchAsync(Url, null, cancellationToken: Ct));

        Assert.Empty(Files());
    }

    [Fact]
    public async Task A_cancelled_download_leaves_nothing_behind()
    {
        using var cancel = new CancellationTokenSource();
        _web.Respond = () => new HttpResponseMessage(HttpStatusCode.OK) { Content = new EndlessContent(cancel) };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            Cache().FetchAsync(Url, null, cancellationToken: cancel.Token));

        Assert.Empty(Files());
    }

    [Fact]
    public async Task The_videos_watched_longest_ago_make_room()
    {
        var cache = Cache(maxTotal: 20); // two of 8 bytes
        var first = await cache.FetchAsync(Url + "?1", null, cancellationToken: Ct);
        var second = await cache.FetchAsync(Url + "?2", null, cancellationToken: Ct);
        File.SetLastWriteTimeUtc(first!, DateTime.UtcNow.AddHours(-2));
        File.SetLastWriteTimeUtc(second!, DateTime.UtcNow.AddHours(-1));
        cache.Find(Url + "?1", null); // watched again, so the second is now the oldest

        var third = await cache.FetchAsync(Url + "?3", null, cancellationToken: Ct);

        Assert.Equal([first, third], new[] { first, second, third }.Where(File.Exists));
    }

    private sealed class UnsizedContent(byte[] bytes) : HttpContent
    {
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
            stream.WriteAsync(bytes).AsTask();

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }

    // A download during which the song is changed: the first read cancels.
    private sealed class EndlessContent(CancellationTokenSource cancel) : HttpContent
    {
        protected override Task<Stream> CreateContentReadStreamAsync() => Task.FromResult<Stream>(new Cancelling(cancel));

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
            throw new NotSupportedException();

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }

        private sealed class Cancelling(CancellationTokenSource cancel) : MemoryStream
        {
            public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
            {
                cancel.Cancel();
                cancellationToken.ThrowIfCancellationRequested();
                return ValueTask.FromResult(1);
            }
        }
    }
}