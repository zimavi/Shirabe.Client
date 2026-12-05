using System.Runtime.CompilerServices;

using Shirabe.Core.Library;
using Shirabe.PluginHost;
using Shirabe.Plugins;

namespace Shirabe.Client.Plugins;

/// <summary>A picture a plugin points to as a song's cover.</summary>
/// <param name="Url">An https address without credentials.</param>
/// <param name="Sha256">64 lowercase hex digits, or null.</param>
public sealed record CoverOffer(string PluginId, string Url, string? Sha256);

/// <summary>Covers from the plugins' cover providers, asked in the user's order.</summary>
public sealed class PluginCoverSource(PluginManager plugins)
{
    /// <summary>The plugins that would be asked now. When this changes, a song that got no cover is worth asking about again.</summary>
    public string Asking => string.Join(' ', plugins.CoverProviders.Select(p => p.PluginId));

    /// <summary>What the plugins offer; the next one is asked only when the caller wants another offer.</summary>
    public async IAsyncEnumerable<CoverOffer> OffersAsync(TrackSummary track,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var info = PluginTracks.From(track);
        foreach (var provider in plugins.CoverProviders)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var link = await provider.CallAsync((p, ct) => p.FindAsync(info, ct), cancellationToken);
            if (link is not null && Check(provider.PluginId, link) is { } offer) yield return offer;
        }
    }

    // Checked like anything from outside: the hash names a file in the cache, and Discord is handed the address as it is.
    private CoverOffer? Check(string pluginId, CoverLink link)
    {
        if (!Uri.TryCreate(link.Url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps ||
            uri.UserInfo.Length > 0) return null;

        var sha = link.Sha256?.ToLowerInvariant();
        if (sha is not null && (sha.Length != 64 || !sha.All(char.IsAsciiHexDigitLower))) return null;
        if (!plugins.AllowsCoverLink(pluginId, uri)) return null;

        return new CoverOffer(pluginId, uri.AbsoluteUri, sha);
    }
}