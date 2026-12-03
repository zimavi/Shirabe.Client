using Shirabe.Core.Library;
using Shirabe.Core.Lyrics;
using Shirabe.PluginHost;

namespace Shirabe.Client.Plugins;

/// <summary>
/// Lyrics from the plugins' lyrics providers: asked in the user's order, the first answer with lyrics wins. Never stored: a
/// plugin is asked again the next time the panel needs lyrics the song does not have itself.
/// </summary>
public sealed class PluginLyricsSource(PluginManager plugins) : ILyricsSource
{
    /// <summary>The same limit as for lyrics in files.</summary>
    private const int MaxLength = 1024 * 1024;

    public async Task<SongLyrics?> FindAsync(TrackSummary track, CancellationToken cancellationToken = default)
    {
        var info = PluginTracks.From(track);
        foreach (var provider in plugins.LyricsProviders)
        {
            var answer = await provider.CallAsync((p, ct) => p.FindAsync(info, ct), cancellationToken);
            if (answer is null || answer.Text.Length > MaxLength) continue;

            var source = string.IsNullOrWhiteSpace(answer.Attribution)
                ? $"from {provider.PluginName}"
                : $"from {provider.PluginName} ({answer.Attribution.Trim()})";
            if (SongLyrics.FromText(answer.Text, source) is { } lyrics) return lyrics;
        }

        return null;
    }
}