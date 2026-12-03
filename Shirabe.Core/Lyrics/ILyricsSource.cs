using Shirabe.Core.Library;

namespace Shirabe.Core.Lyrics;

/// <summary>Finds the lyrics of a song: local files, or a plugin's provider.</summary>
public interface ILyricsSource
{
    /// <returns>The lyrics, or null when there are none. Problems with a file or a provider mean "none", never an exception.</returns>
    Task<SongLyrics?> FindAsync(TrackSummary track, CancellationToken cancellationToken = default);
}

/// <summary>Asks its sources one after the other, in order; the first that has lyrics wins.</summary>
public sealed class FirstLyricsSource(IReadOnlyList<ILyricsSource> sources) : ILyricsSource
{
    public async Task<SongLyrics?> FindAsync(TrackSummary track, CancellationToken cancellationToken = default)
    {
        foreach (var source in sources)
        {
            if (await source.FindAsync(track, cancellationToken) is { } lyrics) return lyrics;
        }

        return null;
    }
}