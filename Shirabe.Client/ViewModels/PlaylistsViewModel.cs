using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

using Shirabe.Client.Converters;
using Shirabe.Client.Localization;
using Shirabe.Client.Services;
using Shirabe.Core.Library;
using Shirabe.Core.Playlists;

namespace Shirabe.Client.ViewModels;

/// <summary>One line of the playlist grid. The grid is a list of lines, so that only the visible ones are built.</summary>
public sealed record PlaylistRow(IReadOnlyList<PlaylistSummary> Playlists);

/// <summary>An entry of the open playlist, as its row shows it.</summary>
public sealed partial class PlaylistEntryRow(PlaylistEntrySummary entry, bool isPinned = false) : ObservableObject
{
    /// <summary>Pinned to the open smart playlist.</summary>
    public bool IsPinned => isPinned;

    public PlaylistEntrySummary Entry => entry;

    /// <summary>The player has this song loaded.</summary>
    [ObservableProperty]
    public partial bool IsCurrent { get; set; }
}

/// <summary>An entry dropped between two others.</summary>
/// <param name="Gap">
/// Where it was dropped: 0 is before the first entry, the number of entries is after the last.
/// </param>
public sealed record PlaylistDrop(PlaylistEntryRow Row, int Gap);

/// <summary>The person's playlists, as a grid; one of them can be open, showing its songs.</summary>
public partial class PlaylistsViewModel : SongPageViewModel
{
    private readonly IPlaylistStore store;
    private readonly PlayerViewModel player;
    private readonly IFilePicker? filePicker;
    private readonly IPlaylistFiles? files;
    private readonly AppSettings? settings;
    private IReadOnlyList<PlaylistSummary> _all = [];

    // The playlist that was asked for last: a slower load of another one must not replace it.
    private Guid? _openId;

    public PlaylistsViewModel(IPlaylistStore store, PlayerViewModel player,
        Func<TrackSummary, PropertiesViewModel>? propertiesFactory = null, IFilePicker? filePicker = null,
        IPlaylistFiles? files = null, AppSettings? settings = null) : base(propertiesFactory)
    {
        this.settings = settings;
        this.filePicker = filePicker;
        this.files = files;
        this.store = store;
        this.player = player;

        // Both live as long as the app, so there is nothing to unsubscribe.
        store.SmartSongsChanged += (_, _) => OnUiThread(() => _ = RefreshSmartAsync());
        player.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(PlayerViewModel.CurrentTrack)) MarkCurrent();
        };
    }

    /// <summary>Where the playlists are kept, for the shell's "Add to playlist".</summary>
    internal IPlaylistStore Store => store;

    /// <summary>How a cover is chosen, for the same dialog opened from "Add to playlist".</summary>
    internal IFilePicker? FilePicker => filePicker;

    /// <summary>What the search leaves, by name.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<PlaylistSummary> Playlists { get; private set; } = [];

    [ObservableProperty] public partial IReadOnlyList<PlaylistRow> Rows { get; private set; } = [];

    [ObservableProperty] public partial string? SearchText { get; set; }

    /// <summary>How many playlists fit beside each other; the view sets it from its width.</summary>
    [ObservableProperty]
    public partial int Columns { get; set; } = 4;

    /// <summary>The width and height of a cover in the grid.</summary>
    [ObservableProperty]
    public partial double CoverSize { get; private set; } = CoverGrid.MinCover;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsPlaylistOpen), nameof(OpenSummary), nameof(OpenDetails), nameof(BackText),
        nameof(IsOpenEmpty), nameof(CanPlayOpen), nameof(DeleteQuestion), nameof(IsSmart), nameof(OpenEmptyText), nameof(HasExcluded), nameof(ExcludedText))]
    public partial PlaylistDetails? OpenPlaylist { get; private set; }

    [ObservableProperty] public partial IReadOnlyList<PlaylistEntryRow> OpenRows { get; private set; } = [];

    /// <summary>The selected entry of the open playlist; it stays selected when the playlist loads again.</summary>
    [ObservableProperty]
    public partial PlaylistEntryRow? SelectedRow { get; set; }

    /// <summary>Deleting was asked for and waits for a yes.</summary>
    [ObservableProperty]
    public partial bool IsConfirmingDelete { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowEmptyState))]
    public partial string? ErrorMessage { get; private set; }

    /// <summary>The person wants to create or edit a playlist. The shell shows the dialog.</summary>
    public event EventHandler<PlaylistEditorViewModel>? EditorRequested;

    public bool IsPlaylistOpen => OpenPlaylist is not null;

    public PlaylistSummary? OpenSummary => OpenPlaylist?.Summary;

    public bool IsOpenEmpty => OpenPlaylist is { Entries.Count: 0 };

    /// <summary>The open playlist is filled by rules: its songs cannot be moved or taken out by hand.</summary>
    public bool IsSmart => OpenSummary?.IsSmart == true;

    public bool HasExcluded => OpenPlaylist is { Excluded.Count: > 0 };

    public string ExcludedText => Loc.Get("Smart_ExcludedCount", OpenPlaylist?.Excluded.Count ?? 0);

    /// <summary>The shell shows this dialog, as it does the editor.</summary>
    public event EventHandler<DialogViewModel>? DialogRequested;

    [RelayCommand]
    private Task TogglePinAsync(PlaylistEntryRow? row) =>
        row is null ? Task.CompletedTask : ChooseAsync(row, row.IsPinned ? SongChoice.None : SongChoice.Pinned);

    [RelayCommand]
    private Task ExcludeAsync(PlaylistEntryRow? row) =>
        row is null ? Task.CompletedTask : ChooseAsync(row, SongChoice.Excluded);

    private async Task ChooseAsync(PlaylistEntryRow row, SongChoice choice)
    {
        if (!IsSmart || OpenSummary is not { Id: var id }) return;

        if (await TryChangeAsync(() => store.SetChoiceAsync(id, row.Entry.Track.RecordingId, choice)))
            await LoadAsync();
    }

    [RelayCommand]
    private void ShowExcluded()
    {
        if (OpenPlaylist is not { Excluded.Count: > 0 } playlist) return;

        var dialog = new ExcludedSongsViewModel(store, playlist.Summary.Id, playlist.Excluded);
        dialog.Changed += async (_, _) => await LoadAsync();
        DialogRequested?.Invoke(this, dialog);
    }

    public string OpenEmptyText => Loc.Get(!IsSmart ? "Playlists_NoSongs"
        : OpenPlaylist?.Rules is null ? "Smart_NewerRules"
        : "Smart_NoMatches");

    public bool CanPlayOpen => OpenPlaylist?.Entries.Any(e => e.IsAvailable) == true;

    /// <summary>Number of songs, total length and number of unavailable songs of the open playlist.</summary>
    public string OpenDetails
    {
        get
        {
            if (OpenPlaylist is not { } playlist) return "";

            // A total with a song missing from it would be wrong, so it needs every length.
            var length = playlist.Entries.Count > 0 && playlist.Entries.All(e => e.Track.Duration is not null)
                ? TimeSpanTextConverter.Format(playlist.Summary.Duration)
                : null;
            var missing = playlist.Entries.Count(e => !e.IsAvailable);
            string?[] parts =
            [
                Loc.Get("Albums_SongCount", playlist.Entries.Count), length,
                missing > 0 ? Loc.Get("Playlists_UnavailableCount", missing) : null,
            ];
            return string.Join(" \u00b7 ", parts.OfType<string>());
        }
    }

    public string DeleteQuestion => Loc.Get("Playlists_DeleteQuestion", OpenSummary?.Name ?? "");

    public string BackText => Loc.Get(Return is null ? "Playlists_Back" : "Common_Back");

    protected override void OnReturnChanged() => OnPropertyChanged(nameof(BackText));

    // The page reloads every time it opens (MainViewModel.ShowPlaylistsAsync), so this follows a language change by itself.
    public string Summary => Loc.Get("Playlists_Summary", _all.Count);

    public bool HasPlaylists => _all.Count > 0;

    public bool ShowEmptyState => !HasPlaylists && ErrorMessage is null;

    public bool ShowNoMatches => HasPlaylists && Playlists.Count == 0;

    /// <summary>Fills a grid this wide: as many columns as fit, the covers stretched over what is left.</summary>
    public void FitGrid(double width) => (Columns, CoverSize) = CoverGrid.Fit(width);

    public override async Task LoadAsync()
    {
        try
        {
            _all = await store.GetPlaylistsAsync();
            ErrorMessage = null;
        }
        catch (Exception ex)
        {
            // A broken database must not take the app down: say what happened and keep what was shown.
            ErrorMessage = Loc.Get("Playlists_LoadFailed", ex.Message);
        }

        Refresh();
        // The open playlist stays open with its new content; one that was deleted closes.
        if (_openId is { } id) await LoadOpenAsync(id);
    }

    /// <summary>Loads the page with this playlist open; null, or one that is gone, shows the grid.</summary>
    public Task ShowAsync(Guid? playlistId)
    {
        if (playlistId != _openId) Close();
        _openId = playlistId;
        return LoadAsync();
    }

    public void Close()
    {
        _openId = null;
        OpenPlaylist = null;
    }

    private async Task LoadOpenAsync(Guid id)
    {
        PlaylistDetails? details;
        try
        {
            details = await store.GetPlaylistAsync(id);
        }
        catch (Exception ex)
        {
            ErrorMessage = Loc.Get("Playlists_LoadFailed", ex.Message);
            return;
        }

        if (_openId != id) return;

        if (details is null) Close();
        else OpenPlaylist = details;
    }

    // The page keeps its place and selection unless the songs really are different.
    private async Task RefreshSmartAsync()
    {
        if (!IsSmart || OpenSummary is not { Id: var id }) return;

        PlaylistDetails? details = null;
        await TryChangeAsync(async () => details = await store.GetPlaylistAsync(id));
        if (details is not null && _openId == id && OpenPlaylist is { } open
            && !details.Entries.SequenceEqual(open.Entries))
            OpenPlaylist = details;
    }

    partial void OnOpenPlaylistChanged(PlaylistDetails? oldValue, PlaylistDetails? newValue)
    {
        if (oldValue?.Summary.Id != newValue?.Summary.Id) IsConfirmingDelete = false;
        var selected = SelectedRow?.Entry.EntryId; // before the list lets go of it with the old rows
        OpenRows = newValue is null ? [] : [
            .. newValue.Entries.Select(e => new PlaylistEntryRow(e, newValue.Pinned.Contains(e.Track.RecordingId))),
        ];
        SelectedRow = OpenRows.FirstOrDefault(r => r.Entry.EntryId == selected);
        MarkCurrent();
    }

    private void MarkCurrent()
    {
        foreach (var row in OpenRows)
            row.IsCurrent = row.Entry.Track.RecordingId == player.CurrentTrack?.RecordingId;
    }

    partial void OnSearchTextChanged(string? value) => Refresh();

    partial void OnColumnsChanged(int value) => BuildRows();

    private void Refresh()
    {
        var search = SearchText?.Trim();
        // The store already sorts by name.
        Playlists = string.IsNullOrEmpty(search)
            ? _all
            : [.. _all.Where(p => p.Name.Contains(search, StringComparison.OrdinalIgnoreCase))];
        BuildRows();

        OnPropertyChanged(nameof(Summary));
        OnPropertyChanged(nameof(HasPlaylists));
        OnPropertyChanged(nameof(ShowEmptyState));
        OnPropertyChanged(nameof(ShowNoMatches));
    }

    private void BuildRows() => Rows = [.. Playlists.Chunk(Math.Max(1, Columns)).Select(row => new PlaylistRow(row))];

    /// <summary>Opens a playlist of the grid; going back from there is going back to the grid.</summary>
    [RelayCommand]
    private Task OpenAsync(PlaylistSummary? playlist)
    {
        if (playlist is null) return Task.CompletedTask;

        Return = null;
        _openId = playlist.Id;
        return LoadOpenAsync(playlist.Id);
    }

    [RelayCommand]
    private Task BackAsync()
    {
        if (Return is { } back) return back();

        Close();
        return Task.CompletedTask;
    }

    [RelayCommand]
    private void New() => ShowNewEditor(null);

    [RelayCommand]
    private async Task NewSmartAsync()
    {
        if (await RulesEditorAsync(null, null) is { } rules) ShowNewEditor(rules);
    }

    private void ShowNewEditor(SmartRulesViewModel? smart) =>
        ShowAndOpen(new PlaylistEditorViewModel(store, filePicker: filePicker, smart: smart));

    /// <summary>Starts an ordinary playlist holding the songs the open smart playlist has now.</summary>
    [RelayCommand]
    private void SaveAsPlaylist()
    {
        if (!IsSmart || OpenPlaylist is not { Entries.Count: > 0 } open) return;

        ShowAndOpen(new PlaylistEditorViewModel(store, songs: [.. open.Entries.Select(e => e.Track.RecordingId)],
            filePicker: filePicker, copyOf: open.Summary));
    }

    // The new playlist is opened once it is saved.
    private void ShowAndOpen(PlaylistEditorViewModel editor)
    {
        editor.Saved += async (_, id) =>
        {
            SearchText = null;
            Return = null;
            _openId = id;
            await LoadAsync();
        };
        EditorRequested?.Invoke(this, editor);
    }

    [RelayCommand]
    private async Task EditAsync()
    {
        if (OpenPlaylist is not { Summary: var playlist } open) return;

        // Rules written by a newer version cannot be read; saving over them would lose them, so only the rest is edited.
        SmartRulesViewModel? smart = null;
        if (open.Rules is { } rules && (smart = await RulesEditorAsync(playlist.Id, rules)) is null) return;

        var editor = new PlaylistEditorViewModel(store, playlist, filePicker: filePicker, smart: smart);
        editor.Saved += async (_, _) => await LoadAsync();
        EditorRequested?.Invoke(this, editor);
    }

    private async Task<SmartRulesViewModel?> RulesEditorAsync(Guid? playlistId, SmartRules? rules)
    {
        SmartRulesViewModel? editor = null;
        await TryChangeAsync(async () =>
            editor = new SmartRulesViewModel(await store.PreviewAsync(playlistId), rules));
        return editor;
    }

    [RelayCommand]
    private void Delete() => IsConfirmingDelete = IsPlaylistOpen;

    [RelayCommand]
    private void CancelDelete() => IsConfirmingDelete = false;

    [RelayCommand]
    private async Task ConfirmDeleteAsync()
    {
        if (!IsConfirmingDelete || OpenSummary is not { } playlist) return;

        IsConfirmingDelete = false;
        if (!await TryChangeAsync(() => store.DeleteAsync(playlist.Id))) return;

        // A playlist reached through a link has nothing left to go back from, so "back" is taken for the person.
        var back = Return;
        Close();
        await LoadAsync();
        if (back is not null) await back();
    }

    [RelayCommand]
    private async Task RemoveEntryAsync(PlaylistEntryRow? row)
    {
        if (IsSmart) return;
        if (row is null || OpenSummary is not { } playlist) return;

        if (await TryChangeAsync(() => store.RemoveEntryAsync(playlist.Id, row.Entry.EntryId)))
            await LoadAsync();
    }

    [RelayCommand]
    private Task MoveUpAsync(PlaylistEntryRow? row) => MoveAsync(row, index => index - 1);

    [RelayCommand]
    private Task MoveDownAsync(PlaylistEntryRow? row) => MoveAsync(row, index => index + 1);

    [RelayCommand]
    private Task MoveToTopAsync(PlaylistEntryRow? row) => MoveAsync(row, _ => 0);

    [RelayCommand]
    private Task MoveToBottomAsync(PlaylistEntryRow? row) => MoveAsync(row, _ => OpenRows.Count - 1);

    [RelayCommand]
    private Task DropAsync(PlaylistDrop? drop) =>
        // Taking the entry out shifts everything after it, the gap it was dropped in included, one place up.
        drop is null ? Task.CompletedTask : MoveAsync(drop.Row, from => drop.Gap > from ? drop.Gap - 1 : drop.Gap);

    /// <summary>Where this entry stands in the open playlist; -1 when it is not in it.</summary>
    public int IndexOf(PlaylistEntryRow row)
    {
        // By entry: the row may be from before the playlist loaded again, and a song can be here twice.
        for (var i = 0; i < OpenRows.Count; i++)
            if (OpenRows[i].Entry.EntryId == row.Entry.EntryId)
                return i;
        return -1;
    }

    // Changes the stored order only: a queue already made from the playlist keeps its own.
    private async Task MoveAsync(PlaylistEntryRow? row, Func<int, int> target)
    {
        if (row is null || IsSmart || OpenSummary is not { } playlist) return;

        var from = IndexOf(row);
        if (from < 0) return;
        var to = Math.Clamp(target(from), 0, OpenRows.Count - 1);
        if (to == from) return;

        SelectedRow = OpenRows[from];
        if (await TryChangeAsync(() => store.MoveEntryAsync(playlist.Id, row.Entry.EntryId, to)))
            await LoadAsync();
    }

    // A failed change is said on the page, and the page keeps what it showed.
    private async Task<bool> TryChangeAsync(Func<Task> change)
    {
        try
        {
            await change();
            ErrorMessage = null;
            return true;
        }
        catch (Exception ex)
        {
            ErrorMessage = Loc.Get("Playlists_ChangeFailed", ex.Message);
            return false;
        }
    }

    /// <summary>Plays a playlist from its first available song, in order.</summary>
    [RelayCommand]
    private async Task PlayAsync(PlaylistSummary? playlist) =>
        await player.PlayAllAsync(await SongsAsync(playlist), false);

    /// <summary>Plays a playlist in random order.</summary>
    [RelayCommand]
    private async Task ShuffleAsync(PlaylistSummary? playlist) =>
        await player.PlayAllAsync(await SongsAsync(playlist), true);

    [RelayCommand]
    private async Task PlayNextAsync(PlaylistSummary? playlist) =>
        await player.PlayNextAsync(await SongsAsync(playlist));

    [RelayCommand]
    private async Task AddToQueueAsync(PlaylistSummary? playlist) =>
        await player.EnqueueAsync(await SongsAsync(playlist));

    // Read from the store, so that it is the playlist as it is now. Empty when there is nothing to play.
    private async Task<IReadOnlyList<TrackSummary>> SongsAsync(PlaylistSummary? playlist)
    {
        if (playlist is null) return [];

        try
        {
            var details = await store.GetPlaylistAsync(playlist.Id);
            return [.. (details?.Entries ?? []).Where(e => e.IsAvailable).Select(e => e.Track)];
        }
        catch (Exception ex)
        {
            ErrorMessage = Loc.Get("Playlists_LoadFailed", ex.Message);
            return [];
        }
    }

    /// <summary>Plays an entry of the open playlist and queues the playlist after it.</summary>
    [RelayCommand]
    private Task PlayEntryAsync(PlaylistEntryRow? row)
    {
        if (row is not { Entry.IsAvailable: true }) return Task.CompletedTask;

        var playable = OpenRows.Where(r => r.Entry.IsAvailable).ToList();
        // By entry, not by song: the same song can be here twice.
        var index = playable.FindIndex(r => r.Entry.EntryId == row.Entry.EntryId);
        return index < 0
            ? player.PlayTracksAsync([row.Entry.Track], 0) // the playlist changed under us
            : player.PlayTracksAsync([.. playable.Select(r => r.Entry.Track)], index);
    }

    [RelayCommand]
    private Task PlayEntryNextAsync(PlaylistEntryRow? row) =>
        row is { Entry.IsAvailable: true } ? player.PlayNextAsync(row.Entry.Track) : Task.CompletedTask;

    [RelayCommand]
    private Task AddEntryToQueueAsync(PlaylistEntryRow? row) =>
        row is { Entry.IsAvailable: true } ? player.EnqueueAsync(row.Entry.Track) : Task.CompletedTask;
}