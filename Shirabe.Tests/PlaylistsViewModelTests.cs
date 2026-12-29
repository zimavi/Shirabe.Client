using Shirabe.Client.Services;
using Shirabe.Client.ViewModels;
using Shirabe.Core.Library;
using Shirabe.Core.Playlists;

using Xunit;

namespace Shirabe.Tests;

public class PlaylistsViewModelTests
{
    private readonly FakePlaylistStore _store = new();
    private readonly PlayerViewModel _player;
    private readonly FakeFilePicker _picker = new();
    private readonly FakePlaylistFiles _files = new();
    private readonly List<PageNotice> _notices = [];
    private readonly PlaylistsViewModel _viewModel;
    private PlaylistEditorViewModel? _editor;

    public PlaylistsViewModelTests()
    {
        SynchronizationContext.SetSynchronizationContext(null); // run UI-thread hops inline
        _player = new PlayerViewModel(new FakeAudioPlayer());
        _viewModel = new PlaylistsViewModel(_store, _player, filePicker: _picker, files: _files);
        _viewModel.Reported += (_, notice) => _notices.Add(notice);
        _viewModel.EditorRequested += (_, editor) => _editor = editor;
    }

    [Fact]
    public async Task An_open_smart_playlist_fills_itself_anew_and_cannot_be_edited_by_hand()
    {
        var first = new TrackSummary(Guid.NewGuid(), "One", null, null, null, "file:///one.mp3");
        var second = first with { RecordingId = Guid.NewGuid(), Title = "Two" };
        var id = _store.Add("All", first, second);
        _store.Rules[id] = new SmartRules(true, []);
        await _viewModel.ShowAsync(id);
        var rows = _viewModel.OpenRows;

        await _viewModel.RemoveEntryCommand.ExecuteAsync(rows[0]);
        await _viewModel.MoveDownCommand.ExecuteAsync(rows[0]);
        _store.RaiseSmartSongsChanged(); // nothing differs: the rows are not built anew

        Assert.True(_viewModel.IsSmart);
        Assert.Same(rows, _viewModel.OpenRows);
        Assert.Null(_viewModel.ErrorMessage);

        _store.Refill(id, second);
        _store.RaiseSmartSongsChanged();
        Assert.Equal("Two", Assert.Single(_viewModel.OpenRows).Entry.Track.Title);

        _store.Refill(id);
        _store.RaiseSmartSongsChanged();
        Assert.Equal("No songs match the rules.", _viewModel.OpenEmptyText);
    }

    [Fact]
    public async Task Songs_are_pinned_excluded_and_allowed_again()
    {
        var song = new TrackSummary(Guid.NewGuid(), "One", null, null, null, "file:///one.mp3");
        var id = _store.Add("All", song);
        _store.Rules[id] = new SmartRules(true, []);
        DialogViewModel? dialog = null;
        _viewModel.DialogRequested += (_, requested) => dialog = requested;
        await _viewModel.ShowAsync(id);

        await _viewModel.TogglePinCommand.ExecuteAsync(_viewModel.OpenRows[0]);
        Assert.True(_viewModel.OpenRows[0].IsPinned);
        await _viewModel.TogglePinCommand.ExecuteAsync(_viewModel.OpenRows[0]);
        Assert.False(_viewModel.OpenRows[0].IsPinned);

        await _viewModel.ExcludeCommand.ExecuteAsync(_viewModel.OpenRows[0]);
        Assert.True(_viewModel.HasExcluded);
        _viewModel.ShowExcludedCommand.Execute(null);
        var excluded = Assert.IsType<ExcludedSongsViewModel>(dialog);
        var closed = false;
        excluded.Closed += (_, _) => closed = true;
        await excluded.AllowAgainCommand.ExecuteAsync(excluded.Songs[0]);

        Assert.True(closed); // nothing is left to show
        Assert.False(_viewModel.HasExcluded);
        Assert.Equal((id, song.RecordingId, SongChoice.None), _store.Choices[^1]);
    }

    [Fact]
    public async Task A_smart_playlist_is_saved_as_an_ordinary_one_which_then_opens()
    {
        var song = new TrackSummary(Guid.NewGuid(), "One", null, null, null, "file:///one.mp3");
        var id = _store.Add("Unheard", song);
        _store.Rules[id] = new SmartRules(true, []);
        await _viewModel.ShowAsync(id);

        _viewModel.SaveAsPlaylistCommand.Execute(null);
        Assert.Equal("Unheard", _editor!.Name);
        await _editor.SaveCommand.ExecuteAsync(null);

        Assert.NotEqual(id, _viewModel.OpenSummary!.Id);
        Assert.False(_viewModel.IsSmart);
        Assert.Equal(song.RecordingId, Assert.Single(_viewModel.OpenRows).Entry.Track.RecordingId);
    }

    [Fact]
    public async Task Search_filters_by_name_and_says_when_nothing_matches()
    {
        _store.Add("Evening");
        _store.Add("Morning run");
        await _viewModel.LoadAsync();

        _viewModel.SearchText = " RUN ";
        Assert.Equal(["Morning run"], _viewModel.Playlists.Select(p => p.Name));

        _viewModel.SearchText = "night";
        Assert.True(_viewModel.ShowNoMatches);
        Assert.False(_viewModel.ShowEmptyState);
    }

    [Fact]
    public async Task A_new_playlist_is_stored_on_save_and_then_open()
    {
        await _viewModel.LoadAsync();
        Assert.True(_viewModel.ShowEmptyState);

        _viewModel.NewCommand.Execute(null);
        var editor = Assert.IsType<PlaylistEditorViewModel>(_editor);
        Assert.False(editor.SaveCommand.CanExecute(null));
        editor.Name = "  Road ";
        await editor.SaveCommand.ExecuteAsync(null);

        Assert.Equal("Road", _viewModel.OpenSummary?.Name);
        Assert.True(_viewModel.IsOpenEmpty);
        Assert.False(_viewModel.CanPlayOpen);
        Assert.Single(_viewModel.Playlists);
    }

    [Fact]
    public async Task Cancelling_the_editor_stores_nothing()
    {
        await _viewModel.LoadAsync();
        _viewModel.NewCommand.Execute(null);
        var closed = false;
        _editor!.Closed += (_, _) => closed = true;
        _editor.Name = "Road";

        _editor.CancelCommand.Execute(null);

        Assert.True(closed);
        Assert.Empty(await _store.GetPlaylistsAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task A_save_that_fails_keeps_the_editor_open_with_the_reason()
    {
        _viewModel.NewCommand.Execute(null);
        var closed = false;
        _editor!.Closed += (_, _) => closed = true;
        _editor.Name = "Road";
        _store.Failure = new IOException("disk full");

        await _editor.SaveCommand.ExecuteAsync(null);

        Assert.False(closed);
        Assert.Equal("Road", _editor.Name);
        Assert.Contains("disk full", _editor.ErrorMessage);
    }

    [Fact]
    public async Task Renaming_changes_the_open_playlist()
    {
        await Open(_store.Add("Old"));

        _viewModel.EditCommand.Execute(null);
        Assert.Equal("Old", _editor!.Name);
        _editor.Name = "New";
        await _editor.SaveCommand.ExecuteAsync(null);

        Assert.Equal("New", _viewModel.OpenSummary?.Name);
    }

    [Fact]
    public async Task The_description_and_the_picture_are_stored_only_on_save()
    {
        var id = _store.Add("Mix");
        await Open(id);
        _picker.OpenResult = "/pictures/cover.png";

        _viewModel.EditCommand.Execute(null);
        Assert.False(_editor!.RemovePictureCommand.CanExecute(null));
        _editor.Description = "For the train";
        await _editor.ChoosePictureCommand.ExecuteAsync(null);
        Assert.Equal("/pictures/cover.png", _editor.PreviewPath);
        Assert.Empty(_store.Covers);
        Assert.Null(_viewModel.OpenSummary?.Description);

        await _editor.SaveCommand.ExecuteAsync(null);

        Assert.Equal("/pictures/cover.png", _store.Covers[id]);
        Assert.Equal("For the train", _viewModel.OpenSummary?.Description);
        Assert.True(_viewModel.OpenSummary?.HasCustomCover);

        _viewModel.EditCommand.Execute(null);
        _editor.RemovePictureCommand.Execute(null);
        Assert.Null(_editor.PreviewPath);
        Assert.Single(_store.Covers);
        await _editor.SaveCommand.ExecuteAsync(null);

        Assert.Empty(_store.Covers);
        Assert.Equal("For the train", _viewModel.OpenSummary?.Description);
    }

    [Fact]
    public async Task Cancelling_the_file_dialog_keeps_the_picture()
    {
        var id = _store.Add("Mix");
        await _store.SetCoverAsync(id, "/pictures/old.png", TestContext.Current.CancellationToken);
        await Open(id);
        _viewModel.EditCommand.Execute(null);
        _picker.OpenResult = null;

        await _editor!.ChoosePictureCommand.ExecuteAsync(null);

        Assert.Equal("/pictures/old.png", _editor.PreviewPath);
    }

    [Fact]
    public async Task An_unusable_picture_leaves_the_playlist_as_it_was()
    {
        await Open(_store.Add("Mix"));
        _picker.OpenResult = "/pictures/notes.txt";
        _viewModel.EditCommand.Execute(null);
        _editor!.Name = "Changed";
        await _editor.ChoosePictureCommand.ExecuteAsync(null);
        _store.CoverFailure = new InvalidDataException();

        await _editor.SaveCommand.ExecuteAsync(null);

        Assert.NotNull(_editor.ErrorMessage);
        var stored = Assert.Single(await _store.GetPlaylistsAsync(TestContext.Current.CancellationToken));
        Assert.Equal("Mix", stored.Name);
    }

    [Fact]
    public async Task A_new_playlist_with_an_unusable_picture_is_not_created_twice()
    {
        _picker.OpenResult = "/pictures/notes.txt";
        _viewModel.NewCommand.Execute(null);
        _editor!.Name = "Road";
        await _editor.ChoosePictureCommand.ExecuteAsync(null);
        _store.CoverFailure = new InvalidDataException();
        await _editor.SaveCommand.ExecuteAsync(null);

        _editor.RemovePictureCommand.Execute(null);
        _store.CoverFailure = null;
        await _editor.SaveCommand.ExecuteAsync(null);

        Assert.Single(await _store.GetPlaylistsAsync(TestContext.Current.CancellationToken));
        Assert.Equal("Road", _viewModel.OpenSummary?.Name);
    }

    [Fact]
    public async Task Cancelling_after_a_half_done_save_still_shows_the_new_playlist()
    {
        _picker.OpenResult = "/pictures/notes.txt";
        _viewModel.NewCommand.Execute(null);
        _editor!.Name = "Road";
        await _editor.ChoosePictureCommand.ExecuteAsync(null);
        _store.CoverFailure = new InvalidDataException();
        await _editor.SaveCommand.ExecuteAsync(null);

        _editor.CancelCommand.Execute(null);

        Assert.Equal("Road", _viewModel.OpenSummary?.Name);
    }

    [Fact]
    public async Task Deleting_asks_first_and_then_shows_the_grid()
    {
        await Open(_store.Add("Mix"));

        _viewModel.DeleteCommand.Execute(null);
        Assert.True(_viewModel.IsConfirmingDelete);
        _viewModel.CancelDeleteCommand.Execute(null);
        await _viewModel.ConfirmDeleteCommand.ExecuteAsync(null); // nothing was confirmed
        Assert.True(_viewModel.IsPlaylistOpen);

        _viewModel.DeleteCommand.Execute(null);
        await _viewModel.ConfirmDeleteCommand.ExecuteAsync(null);

        Assert.False(_viewModel.IsPlaylistOpen);
        Assert.Empty(_viewModel.Playlists);
    }

    [Fact]
    public async Task A_delete_that_fails_keeps_the_playlist_open_and_says_why()
    {
        await Open(_store.Add("Mix"));
        _viewModel.DeleteCommand.Execute(null);
        _store.Failure = new IOException("locked");

        await _viewModel.ConfirmDeleteCommand.ExecuteAsync(null);

        Assert.True(_viewModel.IsPlaylistOpen);
        Assert.Contains("locked", _viewModel.ErrorMessage);
    }

    [Fact]
    public async Task Playing_the_second_copy_of_a_song_starts_there_and_queues_the_rest()
    {
        var one = Song("One");
        var two = Song("Two");
        await Open(_store.Add("Mix", one, two, one, Song("Three")));

        await _viewModel.PlayEntryCommand.ExecuteAsync(_viewModel.OpenRows[2]);

        Assert.Equal(one, _player.CurrentTrack);
        Assert.Equal(["One", "Three"], _player.QueueItems.Select(i => i.Track.Title).TakeLast(2));
        Assert.Equal(4, _player.QueueItems.Count);
        Assert.Equal(["True", "False", "True", "False"], _viewModel.OpenRows.Select(r => r.IsCurrent.ToString()));
    }

    [Fact]
    public async Task Unavailable_songs_are_shown_but_never_played()
    {
        var gone = Song("Gone");
        var here = Song("Here");
        _store.Missing.Add(gone.RecordingId);
        var id = _store.Add("Mix", gone, here);
        await Open(id);
        Assert.Equal(2, _viewModel.OpenRows.Count);

        await _viewModel.PlayEntryCommand.ExecuteAsync(_viewModel.OpenRows[0]);
        await _viewModel.PlayEntryNextCommand.ExecuteAsync(_viewModel.OpenRows[0]);
        await _viewModel.AddEntryToQueueCommand.ExecuteAsync(_viewModel.OpenRows[0]);
        Assert.Null(_player.CurrentTrack);

        await _viewModel.PlayCommand.ExecuteAsync(_viewModel.OpenSummary);

        Assert.Equal(here, _player.CurrentTrack);
        Assert.Single(_player.QueueItems);
    }

    [Fact]
    public async Task Removing_an_entry_takes_out_that_copy_only()
    {
        var one = Song("One");
        await Open(_store.Add("Mix", one, Song("Two"), one));
        var kept = _viewModel.OpenRows.Take(2).Select(r => r.Entry.EntryId).ToList();

        await _viewModel.RemoveEntryCommand.ExecuteAsync(_viewModel.OpenRows[2]);

        Assert.Equal(kept, _viewModel.OpenRows.Select(r => r.Entry.EntryId));
        Assert.Equal(2, _viewModel.OpenSummary?.SongCount);
    }

    [Fact]
    public async Task Moving_changes_the_order_and_the_selection_follows()
    {
        await Open(_store.Add("Mix", Song("A"), Song("B"), Song("C")));

        await _viewModel.MoveDownCommand.ExecuteAsync(_viewModel.OpenRows[0]);
        Assert.Equal(["B", "A", "C"], Titles());
        await _viewModel.MoveToBottomCommand.ExecuteAsync(_viewModel.SelectedRow);
        Assert.Equal(["B", "C", "A"], Titles());
        await _viewModel.MoveUpCommand.ExecuteAsync(_viewModel.SelectedRow);
        Assert.Equal(["B", "A", "C"], Titles());
        await _viewModel.MoveToTopCommand.ExecuteAsync(_viewModel.SelectedRow);
        Assert.Equal(["A", "B", "C"], Titles());

        Assert.Same(_viewModel.OpenRows[0], _viewModel.SelectedRow);
    }

    [Fact]
    public async Task Moving_past_an_end_changes_nothing()
    {
        await Open(_store.Add("Mix", Song("A"), Song("B")));
        var rows = _viewModel.OpenRows;

        await _viewModel.MoveUpCommand.ExecuteAsync(rows[0]);
        await _viewModel.MoveToTopCommand.ExecuteAsync(rows[0]);
        await _viewModel.MoveDownCommand.ExecuteAsync(rows[1]);
        await _viewModel.MoveToBottomCommand.ExecuteAsync(rows[1]);

        Assert.Same(rows, _viewModel.OpenRows); // not even loaded again
    }

    [Fact]
    public async Task Moving_one_of_two_copies_moves_that_one_and_leaves_the_queue_alone()
    {
        var one = Song("A");
        await Open(_store.Add("Mix", one, Song("B"), one));
        await _viewModel.PlayEntryCommand.ExecuteAsync(_viewModel.OpenRows[0]);
        var second = _viewModel.OpenRows[2];

        await _viewModel.MoveUpCommand.ExecuteAsync(second);
        await _viewModel.MoveUpCommand.ExecuteAsync(second); // a row from before the reload still means its entry

        Assert.Equal(second.Entry.EntryId, _viewModel.OpenRows[0].Entry.EntryId);
        Assert.Equal(["A", "A", "B"], Titles());
        Assert.Equal(["A", "B", "A"], _player.QueueItems.Select(i => i.Track.Title));
    }

    [Theory]
    [InlineData(0, 3, "BCAD")] // down: the gap before D
    [InlineData(0, 4, "BCDA")] // after the last
    [InlineData(3, 0, "DABC")] // up
    [InlineData(2, 1, "ACBD")]
    [InlineData(1, 1, "ABCD")] // the gap just above itself
    [InlineData(1, 2, "ABCD")] // and just below
    public async Task Dropping_an_entry_into_a_gap_puts_it_there(int from, int gap, string expected)
    {
        await Open(_store.Add("Mix", Song("A"), Song("B"), Song("C"), Song("D")));

        await _viewModel.DropCommand.ExecuteAsync(new PlaylistDrop(_viewModel.OpenRows[from], gap));

        Assert.Equal(expected, string.Concat(Titles()));
    }

    [Fact]
    public async Task Dropping_an_entry_that_is_not_in_the_open_playlist_does_nothing()
    {
        await Open(_store.Add("Other", Song("X")));
        var stranger = _viewModel.OpenRows[0];
        _viewModel.Close();
        await Open(_store.Add("Mix", Song("A"), Song("B")));

        await _viewModel.DropCommand.ExecuteAsync(new PlaylistDrop(stranger, 2));

        Assert.Equal("AB", string.Concat(Titles()));
    }

    [Fact]
    public async Task A_move_that_fails_keeps_the_order_and_says_why()
    {
        await Open(_store.Add("Mix", Song("A"), Song("B")));
        _store.Failure = new IOException("locked");

        await _viewModel.MoveDownCommand.ExecuteAsync(_viewModel.OpenRows[0]);

        Assert.Equal(["A", "B"], Titles());
        Assert.Contains("locked", _viewModel.ErrorMessage);
    }

    [Fact]
    public async Task A_playlist_that_is_gone_closes_when_the_page_loads_again()
    {
        var id = _store.Add("Mix");
        await Open(id);
        await _store.DeleteAsync(id, TestContext.Current.CancellationToken);

        await _viewModel.LoadAsync();

        Assert.False(_viewModel.IsPlaylistOpen);
    }

    [Fact]
    public async Task A_failed_load_says_why_and_keeps_what_was_shown()
    {
        _store.Add("Mix");
        await _viewModel.LoadAsync();
        _store.Failure = new IOException("damaged");

        await _viewModel.LoadAsync();

        Assert.Contains("damaged", _viewModel.ErrorMessage);
        Assert.Single(_viewModel.Playlists);
    }

    [Fact]
    public async Task An_import_shows_the_new_playlist_and_what_was_skipped()
    {
        await _viewModel.LoadAsync();
        _viewModel.SearchText = "something else";
        _picker.OpenResult = "/lists/road.m3u8";
        _files.Import = _ => Task.FromResult(new PlaylistImport(_store.Add("Road"), 3,
            [.. Enumerable.Range(1, 7).Select(i => $"gone{i}.mp3")]));

        await _viewModel.ImportCommand.ExecuteAsync(null);

        Assert.Equal("*.m3u8;*.m3u", _picker.LastOpenPattern);
        Assert.Equal(["Road"], _viewModel.Playlists.Select(p => p.Name));
        var notice = Assert.Single(_notices);
        Assert.Equal("road.m3u8", notice.Title);
        var lines = notice.Message.Split('\n');
        Assert.Contains("3", lines[0]);
        Assert.Contains("7", lines[1]);
        Assert.Equal(["gone1.mp3", "gone2.mp3", "gone3.mp3", "gone4.mp3", "gone5.mp3", "…"], lines[2..]);
    }

    [Fact]
    public async Task An_import_that_matches_nothing_says_so()
    {
        _picker.OpenResult = "/lists/road.m3u";

        await _viewModel.ImportCommand.ExecuteAsync(null);

        Assert.Single(_notices);
        Assert.Empty(_viewModel.Playlists);
    }

    [Fact]
    public async Task Cancelling_a_file_dialog_does_nothing()
    {
        await Open(_store.Add("Mix"));

        await _viewModel.ImportCommand.ExecuteAsync(null);
        await _viewModel.ExportCommand.ExecuteAsync(null);

        Assert.Empty(_notices);
        Assert.Empty(_files.Exports);
    }

    [Theory]
    [InlineData("Mix", "Mix.m3u8")]
    [InlineData("AC/DC: best?", "AC_DC_ best_.m3u8")]
    [InlineData("...", "playlist.m3u8")]
    public async Task An_export_suggests_a_file_named_after_the_playlist(string name, string expected)
    {
        var id = _store.Add(name);
        await Open(id);
        _picker.SaveResult = "/lists/out.m3u8";
        _files.ExportResult = new PlaylistExport(2, []);

        await _viewModel.ExportCommand.ExecuteAsync(null);

        Assert.Equal(expected, _picker.LastSuggestedName);
        Assert.Equal((id, "/lists/out.m3u8"), Assert.Single(_files.Exports));
        Assert.Contains("2", Assert.Single(_notices).Message);
    }

    [Fact]
    public async Task A_very_long_name_is_cut_between_characters()
    {
        await Open(_store.Add(new string('a', 99) + "🎵" + "tail"));

        await _viewModel.ExportCommand.ExecuteAsync(null);

        Assert.Equal(new string('a', 99) + ".m3u8", _picker.LastSuggestedName);
    }

    [Fact]
    public async Task A_failed_import_or_export_says_why_on_the_page()
    {
        await Open(_store.Add("Mix"));
        _picker.OpenResult = _picker.SaveResult = "/lists/out.m3u8";
        _files.Failure = new IOException("no space");

        await _viewModel.ExportCommand.ExecuteAsync(null);
        Assert.Contains("no space", _viewModel.ErrorMessage);

        await _viewModel.ImportCommand.ExecuteAsync(null);
        Assert.Contains("no space", _viewModel.ErrorMessage);
        Assert.Empty(_notices);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_linked_cover_may_be_downloaded_only_with_the_setting_on(bool enabled)
    {
        var viewModel = new PlaylistsViewModel(_store, _player, filePicker: _picker, files: _files,
            settings: new AppSettings { DownloadArtworkEnabled = enabled });
        _picker.OpenResult = "/lists/road.m3u";

        await viewModel.ImportCommand.ExecuteAsync(null);

        Assert.Equal(enabled, _files.DownloadAllowed);
    }

    [Fact]
    public async Task A_cover_that_did_not_come_along_is_mentioned()
    {
        _picker.OpenResult = "/lists/road.m3u";
        _files.Import = _ => Task.FromResult(new PlaylistImport(_store.Add("Road"), 1, [],
            PlaylistCoverProblem.DownloadFailed));

        await _viewModel.ImportCommand.ExecuteAsync(null);

        Assert.Equal(2, Assert.Single(_notices).Message.Split('\n').Length);
    }

    private IEnumerable<string> Titles() => _viewModel.OpenRows.Select(r => r.Entry.Track.Title);

    private async Task Open(Guid id)
    {
        await _viewModel.ShowAsync(id);
        Assert.True(_viewModel.IsPlaylistOpen);
    }

    private static TrackSummary Song(string title) =>
        new(Guid.NewGuid(), title, null, null, TimeSpan.FromMinutes(3), $"file:///{title}.flac");
}