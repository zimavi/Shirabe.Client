using System.Data.Common;

using Shirabe.Core.Library;
using Shirabe.Rooms;

namespace Shirabe.Client.Services;

/// <summary>Finds this library's copy of a song known only by its tags and length.</summary>
public sealed class SongIndex(Func<Task<IReadOnlyList<TrackSummary>>> load, TimeProvider? time = null)
{
    private static readonly TimeSpan KeptFor = TimeSpan.FromSeconds(30);

    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private Task<ILookup<string, TrackSummary>>? _songs;
    private DateTimeOffset _read;

    public static RoomTrack Tags(TrackSummary track) => new(track.Title, track.Artist, track.Album,
        (long)(track.Duration?.TotalMilliseconds ?? 0));

    public async Task<TrackSummary?> FindAsync(RoomTrack wanted)
    {
        if (_songs is null || _songs.IsFaulted || _time.GetUtcNow() - _read > KeptFor)
        {
            _read = _time.GetUtcNow();
            _songs = ReadAsync();
        }

        var songs = await _songs;
        return songs[Key(wanted.Title)].FirstOrDefault(mine => SongMatch.Same(Tags(mine), wanted));
    }

    private async Task<ILookup<string, TrackSummary>> ReadAsync()
    {
        IReadOnlyList<TrackSummary> songs;
        try
        {
            songs = await Task.Run(load);
        }
        catch (DbException)
        {
            songs = []; // nothing is found for now; the next read is tried again
        }

        return songs.ToLookup(track => Key(track.Title));
    }

    private static string Key(string title) => title.Trim().ToUpperInvariant();
}