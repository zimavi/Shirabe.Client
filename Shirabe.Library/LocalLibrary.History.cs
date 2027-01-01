using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

using Shirabe.Core.Library;
using Shirabe.Library.Model;

namespace Shirabe.Library;

public sealed partial class LocalLibrary : IPlayHistory
{
    public async Task AddAsync(Play play, CancellationToken cancellationToken = default)
    {
        await using var db = new LibraryDbContext(_options);
        if (play.RecordingId is { } id &&
            !await db.Recordings.AnyAsync(r => r.Id == id, cancellationToken)) return;

        db.Plays.Add(new PlayEntry
        {
            Id = play.Id,
            RecordingId = play.RecordingId,
            StartedUtcTicks = play.StartedAt.UtcTicks,
            UtcOffsetMinutes = (int)play.StartedAt.Offset.TotalMinutes,
            ListenedMs = (long)play.Listened.TotalMilliseconds,
            HeardMs = (long)play.Heard.TotalMilliseconds,
            Title = play.Title,
            Artist = play.Artist,
            Album = play.Album,
            Duration = play.Duration,
        });
        await db.SaveChangesAsync(cancellationToken);
        OnSmartSongsChanged();
    }

    public async Task UpdateAsync(Guid playId, TimeSpan listened, TimeSpan heard,
        CancellationToken cancellationToken = default)
    {
        var listenedMs = (long)listened.TotalMilliseconds;
        var heardMs = (long)heard.TotalMilliseconds;

        await using var db = new LibraryDbContext(_options);
        await db.Plays.Where(p => p.Id == playId).ExecuteUpdateAsync(
            set => set.SetProperty(p => p.ListenedMs, listenedMs).SetProperty(p => p.HeardMs, heardMs),
            cancellationToken);
    }

    public async Task<IReadOnlyList<Play>> GetPlaysAsync(DateTimeOffset since,
        CancellationToken cancellationToken = default)
    {
        var from = since.UtcTicks;

        await using var db = new LibraryDbContext(_options);
        var rows = await db.Plays.AsNoTracking()
            .Where(p => p.StartedUtcTicks >= from)
            .OrderBy(p => p.StartedUtcTicks)
            .ToListAsync(cancellationToken);

        return [.. rows.Select(ToPlay)];
    }

    public async Task<IReadOnlyList<Guid>> GetRecentlyPlayedAsync(int count,
        CancellationToken cancellationToken = default)
    {
        await using var db = new LibraryDbContext(_options);
        return await db.Plays
            .Where(p => p.RecordingId != null) // what is not in the library cannot be played again
            .GroupBy(p => p.RecordingId!.Value)
            .OrderByDescending(plays => plays.Max(p => p.StartedUtcTicks))
            .Select(plays => plays.Key)
            .Take(count)
            .ToListAsync(cancellationToken);
    }

    private static Play ToPlay(PlayEntry entry)
    {
        var offset = TimeSpan.FromMinutes(entry.UtcOffsetMinutes);
        return new Play(entry.Id, entry.RecordingId,
            new DateTimeOffset(entry.StartedUtcTicks, TimeSpan.Zero).ToOffset(offset),
            TimeSpan.FromMilliseconds(entry.ListenedMs), TimeSpan.FromMilliseconds(entry.HeardMs),
            entry.Title, entry.Artist, entry.Album, entry.Duration);
    }

    public async Task ClearAsync(CancellationToken cancellationToken = default)
    {
        await using var db = new LibraryDbContext(_options);
        await db.Plays.ExecuteDeleteAsync(cancellationToken);
        await EraseDeletedAsync((SqliteConnection)db.Database.GetDbConnection(), cancellationToken);

        // The copies made before migrations (see Open) hold the history too.
        var path = Path.GetFullPath(db.Database.GetDbConnection().DataSource);
        SqliteException? failure = null;
        foreach (var copy in Directory.GetFiles(Path.GetDirectoryName(path)!, $"{Path.GetFileName(path)}.bak-*"))
        {
            try
            {
                await ClearCopyAsync(copy, cancellationToken);
            }
            catch (SqliteException ex)
            {
                failure = ex; // a damaged copy must not keep the others from being cleared
            }
        }

        OnSmartSongsChanged();
        if (failure is not null) throw failure;
    }

    private static async Task ClearCopyAsync(string copy, CancellationToken cancellationToken)
    {
        // No pool: the file must be let go of at once.
        var address = new SqliteConnectionStringBuilder { DataSource = copy, Pooling = false }.ToString();
        await using var connection = new SqliteConnection(address);
        await connection.OpenAsync(cancellationToken);

        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = 'Plays'";
        if ((long)(await command.ExecuteScalarAsync(cancellationToken))! == 0) return; // from before history

        command.CommandText = "DELETE FROM Plays";
        await command.ExecuteNonQueryAsync(cancellationToken);
        await EraseDeletedAsync(connection, cancellationToken);
    }

    // A deleted row stays readable in the file, and in its write-ahead log, until both are rewritten.
    private static async Task EraseDeletedAsync(SqliteConnection connection, CancellationToken cancellationToken)
    {
        if (connection.State != System.Data.ConnectionState.Open) await connection.OpenAsync(cancellationToken);

        await using var command = connection.CreateCommand();
        command.CommandText = "VACUUM; PRAGMA wal_checkpoint(TRUNCATE);";
        await command.ExecuteNonQueryAsync(cancellationToken);
    }
}