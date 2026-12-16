using System.Security.Cryptography;
using System.Text;

using Shirabe.Core.Library;

namespace Shirabe.Library;

/// <summary>Linked videos (metadata standard, section 7), downloaded into a folder and kept while there is room.</summary>
/// <param name="downloads">How they are fetched; tests pass a fake, the app the default.</param>
public sealed class VideoCache(
    string folder,
    HttpMessageHandler? downloads = null,
    long maxFile = 500L * 1024 * 1024,
    long maxTotal = 2L * 1024 * 1024 * 1024) : IVideoLinks
{
    // How long the server may send nothing. A video has no limit on the whole download.
    private static readonly TimeSpan Stall = TimeSpan.FromSeconds(30);

    // At most 3 redirects, and .NET never follows one from https to http.
    private readonly HttpClient _http =
        new(downloads ?? new HttpClientHandler { MaxAutomaticRedirections = 3 }) { Timeout = Timeout.InfiniteTimeSpan };

    public string? Find(string url, string? sha256)
    {
        var path = PathFor(url, sha256);
        if (!File.Exists(path)) return null;

        try
        {
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow); // watched now, so among the last to go
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Only its place in the queue for removal is at stake.
        }

        return path;
    }

    public async Task<string?> FetchAsync(string url, string? sha256, IProgress<double>? progress = null,
        CancellationToken cancellationToken = default)
    {
        if (Find(url, sha256) is { } cached) return cached;

        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps ||
            uri.UserInfo.Length > 0) return null;

        var path = PathFor(url, sha256);
        var partial = Path.Combine(folder, $"{Guid.NewGuid():N}.part");
        using var stall = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        try
        {
            Directory.CreateDirectory(folder);
            stall.CancelAfter(Stall);
            // Some hosts, Wikimedia among them, refuse a request that does not say what is asking.
            using var request = new HttpRequestMessage(HttpMethod.Get, uri) { Headers = { { "User-Agent", "Shirabe" } } };
            using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, stall.Token)
                .ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            var length = response.Content.Headers.ContentLength;
            if (length > maxFile) return null;

            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var from = await response.Content.ReadAsStreamAsync(stall.Token).ConfigureAwait(false);
            await using (from.ConfigureAwait(false))
            {
                var to = File.Create(partial);
                await using (to.ConfigureAwait(false))
                {
                    var buffer = new byte[81920];
                    long total = 0;
                    while (true)
                    {
                        stall.CancelAfter(Stall);
                        var read = await from.ReadAsync(buffer, stall.Token).ConfigureAwait(false);
                        if (read == 0) break;
                        if ((total += read) > maxFile) return null; // a server that did not say, or said less

                        hash.AppendData(buffer, 0, read);
                        await to.WriteAsync(buffer.AsMemory(0, read), stall.Token).ConfigureAwait(false);
                        if (length > 0) progress?.Report((double)total / length.Value);
                    }
                }
            }

            // Not the video the document promised: thrown away (section 7.1).
            if (sha256 is not null && Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant() != sha256)
                return null;

            File.Move(partial, path, overwrite: true);
            Trim(path);
            return path;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or UnauthorizedAccessException
                                       or OperationCanceledException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            // shortcut: a failed download is not remembered, so it is tried again the next time the video is wanted
            return null;
        }
        finally
        {
            TryDelete(partial);
        }
    }

    // The name is the promised hash, or else a hash of the address. Never text from the document as it stands.
    private string PathFor(string url, string? sha256) => Path.Combine(folder,
        sha256 is { Length: 64 } && sha256.All(char.IsAsciiHexDigitLower)
            ? sha256
            : "url-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(url))).ToLowerInvariant());

    // Those watched longest ago go first. A file that is in use cannot be removed on Windows, and stays.
    private void Trim(string keep)
    {
        var total = new FileInfo(keep).Length;
        foreach (var file in new DirectoryInfo(folder).GetFiles().OrderByDescending(f => f.LastWriteTimeUtc))
        {
            if (file.Name == Path.GetFileName(keep)) continue;

            if (file.Extension == ".part")
            {
                if (file.LastWriteTimeUtc < DateTime.UtcNow.AddDays(-1)) TryDelete(file.FullName); // left by a crash
            }
            else if ((total += file.Length) > maxTotal)
            {
                TryDelete(file.FullName);
            }
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // It is removed by a later download.
        }
    }
}