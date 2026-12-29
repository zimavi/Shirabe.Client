using System.Linq.Expressions;

using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

using Shirabe.Core.Library;
using Shirabe.Core.Metadata;
using Shirabe.Library.Model;
using Shirabe.Metadata;

namespace Shirabe.Library;

/// <summary>The user's local music: a SQLite database filled by scanning folders.</summary>
public sealed partial class LocalLibrary : ILibrary, IFolderScanner, IMetadataStore, IFileTags
{
    private const int SaveEvery = 200;

    /// <summary>
    /// Bump when the scanner starts reading something new from files: unchanged files that an older version
    /// scanned are then read once more (see <see cref="MediaSource.ScannerVersion"/>).
    /// 1 = tags and covers. 2 = also the metadata documents (sidecar file and embedded tag). 3 = one credit per artist.
    /// </summary>
    private const int ScannerVersion = 3;

    private readonly DbContextOptions<LibraryDbContext> _options;
    private readonly ArtworkCache _artwork;
    private readonly HttpClient _http;

    private LocalLibrary(DbContextOptions<LibraryDbContext> options, ArtworkCache artwork,
        HttpMessageHandler? downloads)
    {
        _options = options;
        _artwork = artwork;
        _http = CreateHttp(downloads);
    }

    /// <summary>
    /// Opens the database at <paramref name="path"/>, creating or migrating it. Before migrating an existing
    /// database a copy is kept next to it (library.db.bak-yyyyMMddHHmmss), because the library holds user data.
    /// </summary>
    /// <param name="downloads">How linked pictures are fetched; tests pass a fake, the app the default.</param>
    public static LocalLibrary Open(string path, HttpMessageHandler? downloads = null)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var connectionString = new SqliteConnectionStringBuilder { DataSource = path }.ToString();
        var options = new DbContextOptionsBuilder<LibraryDbContext>().UseSqlite(connectionString).Options;

        using var db = new LibraryDbContext(options);
        if (db.Database.GetPendingMigrations().Any() && db.Database.GetAppliedMigrations().Any())
        {
            SqliteConnection.ClearAllPools(); // release the file so it can be copied
            File.Copy(path, $"{path}.bak-{DateTime.UtcNow:yyyyMMddHHmmss}");
        }

        db.Database.Migrate();

        // Covers live in a folder next to the database, so moving or testing with another database moves them too.
        return new LocalLibrary(options,
            new ArtworkCache(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!, "artwork")), downloads);
    }

    public async Task<IReadOnlyList<TrackSummary>> GetTracksAsync(CancellationToken cancellationToken = default)
    {
        await using var db = new LibraryDbContext(_options);
        return await LoadTracksAsync(db, await ResolveDocumentsAsync(db, cancellationToken), cancellationToken);
    }

    /// <param name="recordings">
    /// Exactly these, also ones whose files are all missing (their address is then the last known one). Null: every
    /// playable recording.
    /// </param>
    private async Task<IReadOnlyList<TrackSummary>> LoadTracksAsync(
        LibraryDbContext db, Dictionary<Guid, Resolved> documents, CancellationToken cancellationToken,
        IQueryable<Recording>? recordings = null)
    {
        var rows = await (recordings ?? db.Recordings.Where(r => r.Sources.Any(s => !s.IsMissing)))
            .AsNoTracking()
            .Select(r => new
            {
                Track = new TrackSummary(
                    r.Id,
                    r.Title,
                    null, // filled from the credits below
                    r.ReleaseTracks.Select(t => t.Release.Title).FirstOrDefault(),
                    r.Duration,
                    r.Sources.OrderBy(s => s.IsMissing).ThenBy(s => s.Uri).Select(s => s.Uri).First(),
                    r.ArtworkFile == null ? null : Path.Combine(_artwork.Directory, r.ArtworkFile)),
                r.AddedUtcTicks,
                Place = r.ReleaseTracks.Select(t => new { t.DiscNumber, t.TrackNumber }).FirstOrDefault(),
                Credits = r.Credits.Where(c => c.Role == CreditRoles.Artist || c.Role == CreditRoles.Featured)
                    .OrderBy(c => c.SortOrder).Select(c => new { c.Artist.Name, c.Role }).ToList(),
            })
            .ToListAsync(cancellationToken);

        var tracks = rows.Select(row =>
        {
            CreditedArtist[] artists = [.. row.Credits.Select(c => new CreditedArtist(c.Name, c.Role))];
            return row.Track with
            {
                Artist = Resolution.Join(artists),
                Artists = artists,
                AddedAt = row.AddedUtcTicks is { } ticks ? new DateTimeOffset(ticks, TimeSpan.Zero) : null,
                DiscNumber = row.Place?.DiscNumber,
                TrackNumber = row.Place?.TrackNumber,
            };
        }).ToList();

        var covered = await WithPluginCoversAsync(db, WithDocuments(tracks, documents), cancellationToken);

        // Sorted here, not by SQLite: it compares character codes, which puts І before А and É after Z.
        return
        [
            .. covered
                .OrderBy(t => t.Title, StringComparer.CurrentCultureIgnoreCase).ThenBy(t => t.RecordingId),
        ];
    }

    public Task<ScanResult> ScanFolderAsync(
        string folder, IProgress<ScanProgress>? progress = null, CancellationToken cancellationToken = default) =>
        Task.Run(async () =>
        {
            var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
            var files = Directory.EnumerateFiles(root, "*",
                    new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true })
                .Where(AudioFiles.IsAudio)
                .ToList();
            // Only now that the folder could be read; before the scan, so that a cancelled one can be taken up again.
            await RememberFolderAsync(root, cancellationToken);
            var rootUri = new Uri(root + Path.DirectorySeparatorChar).AbsoluteUri;
            // Ordinal again in memory: the SQLite LIKE ignores case, file systems may not.
            return await ScanAsync(files, s => s.Uri.StartsWith(rootUri),
                uri => uri.StartsWith(rootUri, StringComparison.Ordinal), progress, cancellationToken);
        }, cancellationToken);

    public Task<ScanResult> AddFilesAsync(
        IReadOnlyList<string> files, IProgress<ScanProgress>? progress = null,
        CancellationToken cancellationToken = default) =>
        Task.Run(() =>
        {
            var audio = files.Where(AudioFiles.IsAudio).Select(Path.GetFullPath).Distinct().ToList();
            var uris = audio.Select(file => new Uri(file).AbsoluteUri).ToList();
            // Only these files are looked at, so no other one can be taken for missing.
            return ScanAsync(audio, s => uris.Contains(s.Uri), _ => true, progress, cancellationToken);
        }, cancellationToken);

    /// <param name="mayBeKnown">What the database already has of the scanned place; narrowed by <paramref name="isKnown"/>.
    /// A known file that is not among <paramref name="files"/> is flagged missing.</param>
    private async Task<ScanResult> ScanAsync(List<string> files, Expression<Func<MediaSource, bool>> mayBeKnown,
        Func<string, bool> isKnown, IProgress<ScanProgress>? progress, CancellationToken ct)
    {
        await using var db = new LibraryDbContext(_options);

        // Everything already in the database is read WITHOUT change tracking and referred to by id. EF re-checks
        // every tracked entity on each SaveChanges, so tracking the whole library made a scan quadratic in its
        // size (a rescan of 6000 unchanged files took 9 s). Rows are attached only when they actually change.
        var known = (await db.MediaSources.AsNoTracking().Where(mayBeKnown).ToListAsync(ct))
            .Where(s => isKnown(s.Uri))
            .ToDictionary(s => s.Uri);

        var artistIds = new Dictionary<string, Guid>(StringComparer.OrdinalIgnoreCase);
        foreach (var artist in await db.Artists.AsNoTracking().Select(a => new { a.Name, a.Id }).ToListAsync(ct))
            artistIds.TryAdd(artist.Name, artist.Id);

        var releaseIds = new Dictionary<(string Title, string Artist), Guid>();
        var existingReleases = await db.Releases.AsNoTracking()
            .Select(r => new
            {
                r.Id,
                r.Title,
                AlbumArtists = r.Credits.Where(c => c.Role == CreditRoles.AlbumArtist).OrderBy(c => c.SortOrder)
                    .Select(c => c.Artist.Name).ToList(),
            })
            .ToListAsync(ct);
        foreach (var release in existingReleases)
            releaseIds.TryAdd(ReleaseKey(release.Title, release.AlbumArtists), release.Id);
        var claimed = new HashSet<Guid>(); // releases a file of this scan belongs to

        Guid FindOrCreateArtist(string name)
        {
            if (artistIds.TryGetValue(name, out var id)) return id;
            var created = new Artist { Name = name };
            db.Artists.Add(created);
            return artistIds[name] = created.Id;
        }

        List<ArtistCredit> CreditsFor(IEnumerable<CreditedArtist> artists) =>
        [
            .. artists.Select((a, i) => new ArtistCredit
            {
                ArtistId = FindOrCreateArtist(a.Name), Role = a.Role, SortOrder = i
            }),
        ];

        // sameRelease: where an unchanged file already is. It keeps that release (and its id) when only the way the
        // artists are read has changed.
        Guid FindOrCreateRelease(FileTags tags, IReadOnlyList<CreditedArtist> albumArtists, Guid? sameRelease)
        {
            var key = ReleaseKey(tags.Album!, albumArtists.Select(a => a.Name));
            if (!releaseIds.TryGetValue(key, out var id))
            {
                if (sameRelease is { } old && !claimed.Contains(old))
                {
                    id = old;
                    foreach (var stale in releaseIds.Where(p => p.Value == old).Select(p => p.Key).ToList())
                        releaseIds.Remove(stale);
                    db.ArtistCredits.RemoveRange(db.ArtistCredits
                        .Where(c => c.ReleaseId == old && c.Role == CreditRoles.AlbumArtist));
                    foreach (var credit in CreditsFor(albumArtists))
                    {
                        credit.ReleaseId = old;
                        db.ArtistCredits.Add(credit);
                    }
                }
                else
                {
                    var created = new Release { Title = tags.Album!, Year = tags.Year };
                    created.Credits.AddRange(CreditsFor(albumArtists));
                    db.Releases.Add(created);
                    id = created.Id;
                }

                releaseIds[key] = id;
            }

            claimed.Add(id);
            return id;
        }

        void Apply(Recording recording, FileTags tags, Guid? sameRelease = null)
        {
            recording.Title = tags.Title;
            recording.Duration = tags.Duration;
            recording.ArtworkFile = SaveCover(tags);

            db.ArtistCredits.RemoveRange(recording.Credits.Where(c =>
                c.Role == CreditRoles.Artist || c.Role == CreditRoles.Featured));
            db.ReleaseTracks.RemoveRange(recording.ReleaseTracks);
            var artists = ArtistNames.From(tags.Artist, tags.ArtistList, CreditRoles.Artist);
            recording.Credits.AddRange(CreditsFor(artists));
            if (tags.Album is null) return;

            // Without an album-artist tag the main track artists stand in. A compilation without that tag therefore
            // splits per artist; merging by title alone would glue unrelated "Greatest Hits" together.
            var albumArtists = ArtistNames.From(tags.AlbumArtist, null, CreditRoles.AlbumArtist)
                .Where(a => a.Role == CreditRoles.AlbumArtist).ToList();
            if (albumArtists.Count == 0)
                albumArtists =
                [
                    .. artists.Where(a => a.Role == CreditRoles.Artist)
                        .Select(a => a with { Role = CreditRoles.AlbumArtist }),
                ];

            recording.ReleaseTracks.Add(new ReleaseTrack
            {
                ReleaseId = FindOrCreateRelease(tags, albumArtists, sameRelease),
                DiscNumber = tags.DiscNumber,
                TrackNumber = tags.TrackNumber,
            });
        }

        // Writes the batch and forgets it, so the change tracker only ever holds one batch.
        async Task SaveBatchAsync(CancellationToken token)
        {
            await db.SaveChangesAsync(token);
            db.ChangeTracker.Clear();
        }

        // Recordings that already have stored documents from files, so a scan deletes only where there is something to delete.
        var withDocuments = (await db.MetadataDocuments.AsNoTracking()
                .Where(d => d.Origin != DocumentOrigin.Applied).Select(d => d.RecordingId).Distinct().ToListAsync(ct))
            .ToHashSet();
        var documentProblems = new List<ScanFailure>();

        int added = 0, updated = 0, unchanged = 0, processed = 0;
        var failed = new List<ScanFailure>();
        var seen = new HashSet<string>();
        var now = DateTime.UtcNow.Ticks; // one for the whole scan: what arrives together sorts together

        try
        {
            foreach (var file in files)
            {
                ct.ThrowIfCancellationRequested();
                var uri = new Uri(file).AbsoluteUri;
                seen.Add(uri);

                try
                {
                    var info = new FileInfo(file);
                    var modified = info.LastWriteTimeUtc.Ticks;
                    known.TryGetValue(uri, out var source);

                    if (source is not null && source.SizeBytes == info.Length && source.ModifiedUtcTicks == modified
                        && source.ScannerVersion == ScannerVersion)
                    {
                        if (source.IsMissing)
                        {
                            db.MediaSources.Attach(source);
                            source.IsMissing = false;
                        }

                        // The audio did not change, but its sidecar may have appeared, changed or gone.
                        var stamp = SidecarStampOf(file);
                        if (stamp == source.SidecarStamp)
                        {
                            unchanged++;
                        }
                        else
                        {
                            var (found, problems) = ReadFileDocuments(file, null, sidecar: true, embedded: false);
                            var rows = ToRows(source.RecordingId, found, problems);
                            await ReplaceStoredAsync(db, source.RecordingId, [DocumentOrigin.Sidecar], rows,
                                withDocuments, ct);
                            db.MediaSources.Attach(source);
                            source.SidecarStamp = stamp;
                            documentProblems.AddRange(problems.Select(p => new ScanFailure(file, p)));
                            updated++;
                        }
                    }
                    else
                    {
                        var tags = TagReader.Read(file);
                        var stamp = SidecarStampOf(file);
                        var (found, problems) =
                            ReadFileDocuments(file, tags.EmbeddedDocument, sidecar: true, embedded: true);
                        if (source is null)
                        {
                            var recording = new Recording { Title = tags.Title, AddedUtcTicks = now };
                            Apply(recording, tags);
                            recording.Sources.Add(new MediaSource
                            {
                                Uri = uri,
                                SizeBytes = info.Length,
                                ModifiedUtcTicks = modified,
                                ScannerVersion = ScannerVersion,
                                SidecarStamp = stamp,
                            });
                            db.Recordings.Add(recording);
                            await ReplaceStoredAsync(db, recording.Id, [], ToRows(recording.Id, found, problems),
                                withDocuments, ct);
                            added++;
                        }
                        else
                        {
                            var recording = await db.Recordings
                                .Include(r => r.Credits)
                                .Include(r => r.ReleaseTracks)
                                .SingleAsync(r => r.Id == source.RecordingId, ct);
                            var unchangedFile = source.SizeBytes == info.Length && source.ModifiedUtcTicks == modified;
                            Apply(recording, tags,
                                unchangedFile ? recording.ReleaseTracks.FirstOrDefault()?.ReleaseId : null);
                            db.MediaSources.Attach(source);
                            source.SizeBytes = info.Length;
                            source.ModifiedUtcTicks = modified;
                            source.ScannerVersion = ScannerVersion;
                            source.SidecarStamp = stamp;
                            source.IsMissing = false;
                            await ReplaceStoredAsync(
                                db, source.RecordingId, [DocumentOrigin.Sidecar, DocumentOrigin.Embedded],
                                ToRows(source.RecordingId, found, problems), withDocuments, ct);
                            updated++;
                        }

                        documentProblems.AddRange(problems.Select(p => new ScanFailure(file, p)));
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
                {
                    failed.Add(new ScanFailure(file, ex.Message));
                }

                progress?.Report(new ScanProgress(++processed, files.Count));
                if (processed % SaveEvery == 0) await SaveBatchAsync(ct);
            }
        }
        catch (OperationCanceledException)
        {
            await SaveBatchAsync(CancellationToken.None); // keep what was scanned so far
            throw;
        }

        var markedMissing = 0;
        foreach (var source in known.Values.Where(s => !seen.Contains(s.Uri) && !s.IsMissing))
        {
            db.MediaSources.Attach(source);
            source.IsMissing = true;
            markedMissing++;
        }

        await SaveBatchAsync(ct);
        OnSmartSongsChanged();
        return new ScanResult(added, updated, unchanged, markedMissing, failed, documentProblems);
    }

    // A cover that cannot be stored (disk full, folder locked) must not stop the scan: the song just has no cover.
    private string? SaveCover(FileTags tags)
    {
        if (tags.Cover is null) return null;
        try
        {
            return _artwork.Save(tags.Cover);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static (string, string) ReleaseKey(string title, IEnumerable<string> albumArtists) =>
        (title.ToLowerInvariant(), string.Join(TagReader.ValueSeparator, albumArtists).ToLowerInvariant());
}