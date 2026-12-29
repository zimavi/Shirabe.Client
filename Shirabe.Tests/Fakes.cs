using Shirabe.Client.Services;
using Shirabe.Core.Library;
using Shirabe.Core.Playlists;

namespace Shirabe.Tests;

internal sealed class FakeLibrary : ILibrary
{
    public List<TrackSummary> Tracks { get; set; } = [];

    public Exception? Failure { get; set; }

    public int LoadCount { get; private set; }

    public Task<IReadOnlyList<TrackSummary>> GetTracksAsync(CancellationToken cancellationToken = default)
    {
        LoadCount++;
        if (Failure is not null) throw Failure;
        return Task.FromResult<IReadOnlyList<TrackSummary>>(Tracks.ToList());
    }

    public List<AlbumSummary> Albums { get; set; } = [];

    public Task<IReadOnlyList<AlbumSummary>> GetAlbumsAsync(CancellationToken cancellationToken = default)
    {
        if (Failure is not null) throw Failure;
        return Task.FromResult<IReadOnlyList<AlbumSummary>>(Albums.ToList());
    }

    public List<ArtistSummary> Artists { get; set; } = [];

    public Task<IReadOnlyList<ArtistSummary>> GetArtistsAsync(CancellationToken cancellationToken = default)
    {
        if (Failure is not null) throw Failure;
        return Task.FromResult<IReadOnlyList<ArtistSummary>>(Artists.ToList());
    }
}

internal sealed class FakeScanner : IFolderScanner
{
    public ScanResult Result { get; set; } = new(0, 0, 0, 0, []);

    public Exception? Failure { get; set; }

    /// <summary>Called while the scan "runs", to report progress.</summary>
    public Action<IProgress<ScanProgress>?>? DuringScan { get; set; }

    /// <summary>Keep scanning until the token is cancelled.</summary>
    public bool WaitForCancellation { get; set; }

    public string? ScannedFolder { get; private set; }

    public List<string> Folders { get; } = [];

    public Task<IReadOnlyList<string>> GetFoldersAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<string>>([.. Folders]);

    public Task ForgetFolderAsync(string folder, CancellationToken cancellationToken = default)
    {
        Folders.Remove(folder);
        return Task.CompletedTask;
    }

    public List<string> AddedFiles { get; } = [];

    public Task<ScanResult> AddFilesAsync(IReadOnlyList<string> files, IProgress<ScanProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        if (Failure is not null) throw Failure;
        AddedFiles.AddRange(files);
        return Task.FromResult(Result);
    }

    public List<Guid> Removed { get; } = [];

    public Task RemoveAsync(IReadOnlyCollection<Guid> recordingIds, CancellationToken cancellationToken = default)
    {
        if (Failure is not null) throw Failure;
        Removed.AddRange(recordingIds);
        return Task.CompletedTask;
    }

    public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public async Task<ScanResult> ScanFolderAsync(
        string folder, IProgress<ScanProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        ScannedFolder = folder;
        Started.TrySetResult();
        DuringScan?.Invoke(progress);
        if (WaitForCancellation) await Task.Delay(Timeout.Infinite, cancellationToken);
        if (Failure is not null) throw Failure;
        return Result;
    }
}

internal sealed class FakeFolderPicker : IFolderPicker
{
    public string? Choice { get; set; }

    public Task<string?> PickFolderAsync() => Task.FromResult(Choice);
}

/// <summary>Playlists in memory. Songs are whatever <see cref="Songs"/> knows; unknown ids get a placeholder.</summary>
internal sealed class FakePlaylistStore : IPlaylistStore
{
    private readonly List<(Guid Id, string Name, string? Description, List<PlaylistEntrySummary> Entries)> _playlists =
        [];

    public Dictionary<Guid, TrackSummary> Songs { get; } = [];

    /// <summary>Songs reported as unavailable.</summary>
    public HashSet<Guid> Missing { get; } = [];

    public Exception? Failure { get; set; }

    /// <summary>The cover chosen for each playlist: the path as it was given.</summary>
    public Dictionary<Guid, string> Covers { get; } = [];

    /// <summary>What <see cref="SetCoverAsync"/> throws.</summary>
    public Exception? CoverFailure { get; set; }

    public event EventHandler? PlaylistsChanged;

    /// <summary>The songs of a playlist change behind the page's back, as a smart one's do.</summary>
    public void Refill(Guid id, params TrackSummary[] tracks)
    {
        var i = Index(id);
        _playlists[i].Entries.Clear();
        _playlists[i].Entries.AddRange(tracks.Select(t =>
        {
            Songs[t.RecordingId] = t;
            return new PlaylistEntrySummary(t.RecordingId, t, true);
        }));
    }

    public Guid Add(string name, params TrackSummary[] tracks)
    {
        foreach (var track in tracks) Songs[track.RecordingId] = track;
        var id = Guid.CreateVersion7();
        _playlists.Add((id, name, null, [.. tracks.Select(t => Entry(t.RecordingId))]));
        return id;
    }

    public Task<IReadOnlyList<PlaylistSummary>> GetPlaylistsAsync(CancellationToken cancellationToken = default)
    {
        Fail();
        return Task.FromResult<IReadOnlyList<PlaylistSummary>>(
            [.. _playlists.Select(p => Details(p.Id)!.Summary).OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase)]);
    }

    public Task<PlaylistDetails?> GetPlaylistAsync(Guid playlistId, CancellationToken cancellationToken = default)
    {
        Fail();
        return Task.FromResult(Details(playlistId));
    }

    public Task<Guid> CreateAsync(string name, IReadOnlyList<Guid>? recordingIds = null,
        CancellationToken cancellationToken = default)
    {
        Fail();
        var id = Guid.CreateVersion7();
        _playlists.Add((id, name.Trim(), null, [.. (recordingIds ?? []).Select(Entry)]));
        Changed();
        return Task.FromResult(id);
    }

    public event EventHandler? SmartSongsChanged;

    public void RaiseSmartSongsChanged() => SmartSongsChanged?.Invoke(this, EventArgs.Empty);

    /// <summary>The rules stored for each smart playlist.</summary>
    public Dictionary<Guid, SmartRules> Rules { get; } = [];

    public async Task<Guid> CreateSmartAsync(string name, SmartRules rules,
        CancellationToken cancellationToken = default)
    {
        var id = await CreateAsync(name, null, cancellationToken);
        Rules[id] = rules;
        return id;
    }

    public Task SetRulesAsync(Guid playlistId, SmartRules rules, CancellationToken cancellationToken = default)
    {
        Fail();
        Rules[playlistId] = rules;
        Changed();
        return Task.CompletedTask;
    }

    public Task<SmartPreview> PreviewAsync(Guid? playlistId, CancellationToken cancellationToken = default) =>
        Task.FromResult(new SmartPreview([], _ => []));

    /// <summary>Every choice made, in order.</summary>
    public List<(Guid Playlist, Guid Song, SongChoice Choice)> Choices { get; } = [];

    public Task SetChoiceAsync(Guid playlistId, Guid recordingId, SongChoice choice,
        CancellationToken cancellationToken = default)
    {
        Fail();
        Choices.Add((playlistId, recordingId, choice));
        Changed();
        return Task.CompletedTask;
    }

    public Task UpdateAsync(Guid playlistId, string name, string? description,
        CancellationToken cancellationToken = default)
    {
        Fail();
        var i = Index(playlistId);
        _playlists[i] = (playlistId, name.Trim(), description, _playlists[i].Entries);
        Changed();
        return Task.CompletedTask;
    }

    public Task SetCoverAsync(Guid playlistId, string? imagePath, CancellationToken cancellationToken = default)
    {
        Fail();
        Index(playlistId);
        if (CoverFailure is not null) throw CoverFailure;
        if (imagePath is null) Covers.Remove(playlistId);
        else Covers[playlistId] = imagePath;
        Changed();
        return Task.CompletedTask;
    }

    public Task DeleteAsync(Guid playlistId, CancellationToken cancellationToken = default)
    {
        Fail();
        if (_playlists.RemoveAll(p => p.Id == playlistId) > 0) Changed();
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<Guid>> AddAsync(Guid playlistId, IReadOnlyList<Guid> recordingIds, bool allowDuplicates,
        CancellationToken cancellationToken = default)
    {
        Fail();
        var entries = _playlists[Index(playlistId)].Entries;
        var skipped = new List<Guid>();
        foreach (var id in recordingIds)
        {
            if (!allowDuplicates && entries.Any(e => e.Track.RecordingId == id)) skipped.Add(id);
            else entries.Add(Entry(id));
        }

        Changed();
        return Task.FromResult<IReadOnlyList<Guid>>(skipped);
    }

    public Task RemoveEntryAsync(Guid playlistId, Guid entryId, CancellationToken cancellationToken = default)
    {
        Fail();
        _playlists[Index(playlistId)].Entries.RemoveAll(e => e.EntryId == entryId);
        Changed();
        return Task.CompletedTask;
    }

    public Task MoveEntryAsync(Guid playlistId, Guid entryId, int newIndex,
        CancellationToken cancellationToken = default)
    {
        Fail();
        var entries = _playlists[Index(playlistId)].Entries;
        var entry = entries.Single(e => e.EntryId == entryId);
        entries.Remove(entry);
        entries.Insert(Math.Clamp(newIndex, 0, entries.Count), entry);
        Changed();
        return Task.CompletedTask;
    }

    private PlaylistDetails? Details(Guid id)
    {
        if (_playlists.All(p => p.Id != id)) return null;

        var playlist = _playlists[Index(id)];
        PlaylistEntrySummary[] entries =
        [
            .. playlist.Entries.Select(e => e with { IsAvailable = !Missing.Contains(e.Track.RecordingId) }),
        ];
        var duration = entries.Aggregate(TimeSpan.Zero, (sum, e) => sum + (e.Track.Duration ?? TimeSpan.Zero));
        return new PlaylistDetails(
            new PlaylistSummary(id, playlist.Name, playlist.Description, Covers.GetValueOrDefault(id), entries.Length,
                duration, Covers.ContainsKey(id), Rules.ContainsKey(id)), entries)
        {
            Rules = Rules.GetValueOrDefault(id),
            Pinned = [.. Latest(id, SongChoice.Pinned)],
            Excluded = [.. Latest(id, SongChoice.Excluded).Select(song => Songs[song])],
        };
    }

    private IEnumerable<Guid> Latest(Guid playlist, SongChoice choice) => Choices.Where(c => c.Playlist == playlist)
        .GroupBy(c => c.Song).Where(g => g.Last().Choice == choice).Select(g => g.Key);

    private PlaylistEntrySummary Entry(Guid recordingId) => new(
        Guid.CreateVersion7(),
        Songs.GetValueOrDefault(recordingId)
        ?? new TrackSummary(recordingId, "Song", null, null, null, "file:///song.flac"),
        true);

    private int Index(Guid id) => _playlists.FindIndex(p => p.Id == id) is var i and >= 0
        ? i
        : throw new InvalidOperationException("No such playlist.");

    private void Fail()
    {
        if (Failure is not null) throw Failure;
    }

    private void Changed() => PlaylistsChanged?.Invoke(this, EventArgs.Empty);
}

internal sealed class FakePlaylistFiles : IPlaylistFiles
{
    /// <summary>What importing does; by default nothing matches.</summary>
    public Func<string, Task<PlaylistImport>> Import { get; set; } =
        _ => Task.FromResult(new PlaylistImport(null, 0, []));

    public PlaylistExport ExportResult { get; set; } = new(0, []);

    public Exception? Failure { get; set; }

    public List<(Guid PlaylistId, string Path)> Exports { get; } = [];

    /// <summary>Whether the last import was allowed to download a linked cover.</summary>
    public bool? DownloadAllowed { get; private set; }

    public Task<PlaylistImport> ImportAsync(string path, bool downloadCover = false,
        CancellationToken cancellationToken = default)
    {
        DownloadAllowed = downloadCover;
        return Failure is null ? Import(path) : throw Failure;
    }

    public Task<PlaylistExport> ExportAsync(Guid playlistId, string path,
        CancellationToken cancellationToken = default)
    {
        if (Failure is not null) throw Failure;
        Exports.Add((playlistId, path));
        return Task.FromResult(ExportResult);
    }
}