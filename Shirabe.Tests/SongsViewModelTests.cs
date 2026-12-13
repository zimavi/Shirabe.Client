using Shirabe.Client.ViewModels;
using Shirabe.Core.Library;
using Shirabe.Core.Media;

using Xunit;

namespace Shirabe.Tests;

public class SongsViewModelTests
{
    private readonly FakeLibrary _library = new();
    private readonly FakeScanner _scanner = new();
    private readonly FakeFolderPicker _picker = new();
    private readonly FakeAudioPlayer _audio = new();
    private readonly PlayerViewModel _playerViewModel;
    private readonly SongsViewModel _viewModel;

    public SongsViewModelTests()
    {
        SynchronizationContext.SetSynchronizationContext(null); // run UI-thread hops inline
        _playerViewModel = new PlayerViewModel(_audio);
        _viewModel = new SongsViewModel(_library, _scanner, _picker, _playerViewModel);
    }

    [Fact]
    public async Task LoadAsync_shows_the_tracks_and_a_summary()
    {
        _library.Tracks = [Track("One"), Track("Two")];

        await _viewModel.LoadAsync();

        Assert.Equal(2, _viewModel.Tracks.Count);
        Assert.True(_viewModel.HasTracks);
        Assert.Equal("In the library: 2", _viewModel.Summary);
        Assert.False(_viewModel.ShowEmptyState);
    }

    [Fact]
    public async Task A_single_track_is_summarised_in_the_singular()
    {
        _library.Tracks = [Track("One")];

        await _viewModel.LoadAsync();

        Assert.Equal("In the library: 1", _viewModel.Summary);
    }

    [Fact]
    public async Task Songs_are_removed_only_after_confirming_and_leave_the_queue()
    {
        _library.Tracks = [Track("One"), Track("Two"), Track("Three")];
        await _viewModel.LoadAsync();
        await _viewModel.PlayCommand.ExecuteAsync(_library.Tracks[0]);
        TrackSummary[] going = [_library.Tracks[0], _library.Tracks[1]];

        _viewModel.AskRemoveCommand.Execute(going);
        _viewModel.CancelRemoveCommand.Execute(null);
        await _viewModel.ConfirmRemoveCommand.ExecuteAsync(null);
        Assert.Empty(_scanner.Removed);

        _viewModel.AskRemoveCommand.Execute(going);
        await _viewModel.ConfirmRemoveCommand.ExecuteAsync(null);

        Assert.Equal(going.Select(t => t.RecordingId), _scanner.Removed);
        Assert.False(_viewModel.IsConfirmingRemoval);
        // The song that is playing carries on; the other one that was removed leaves the queue.
        Assert.Equal(["One", "Three"], _playerViewModel.QueueItems.Select(i => i.Track.Title));
        Assert.False(_playerViewModel.CanAddToPlaylist);
        Assert.Null(_playerViewModel.Capture().Track);
    }

    [Fact]
    public async Task Rescanning_scans_that_folder()
    {
        await _viewModel.RescanAsync("music");

        Assert.Equal("music", _scanner.ScannedFolder);
    }

    [Fact]
    public async Task Added_songs_are_the_chosen_files()
    {
        var picker = new FakeFilePicker { OpenManyResult = ["a.mp3", "b.flac"] };
        var viewModel = new SongsViewModel(_library, _scanner, _picker, _playerViewModel, filePicker: picker);

        await viewModel.AddSongsCommand.ExecuteAsync(null);

        Assert.Equal(["a.mp3", "b.flac"], _scanner.AddedFiles);
        Assert.Contains("*.flac", picker.LastOpenPattern!);
    }

    [Fact]
    public async Task Dropped_songs_are_added_and_played_in_the_order_dropped()
    {
        var folder = Path.Combine(Path.GetTempPath(), "shirabe-drop");
        var first = Path.Combine(folder, "z.mp3");
        var second = Path.Combine(folder, "a.mp3");
        static TrackSummary At(string title, string path) => Track(title) with { MediaUri = new Uri(path).AbsoluteUri };
        _library.Tracks = [At("Second", second), At("Other", Path.Combine(folder, "other.mp3")), At("First", first)];

        await _viewModel.DropAsync([first, second, Path.Combine(folder, "cover.jpg")]);

        Assert.Equal([first, second], _scanner.AddedFiles);
        Assert.Equal(["First", "Second"], _playerViewModel.QueueItems.Select(i => i.Track.Title));
        Assert.Equal("First", _playerViewModel.CurrentTrack!.Title);
        Assert.False(SongsViewModel.CanImport([Path.Combine(folder, "cover.jpg")]));
    }

    [Fact]
    public async Task An_empty_library_shows_the_empty_state()
    {
        await _viewModel.LoadAsync();

        Assert.False(_viewModel.HasTracks);
        Assert.True(_viewModel.ShowEmptyState);
    }

    [Fact]
    public async Task A_library_that_fails_to_load_shows_a_message_and_keeps_the_old_list()
    {
        _library.Tracks = [Track("One")];
        await _viewModel.LoadAsync();
        _library.Failure = new InvalidOperationException("disk error");

        await _viewModel.LoadAsync();

        Assert.Contains("disk error", _viewModel.ErrorMessage);
        Assert.Single(_viewModel.Tracks);
    }

    [Fact]
    public async Task Adding_a_folder_scans_it_summarises_the_result_and_reloads_the_list()
    {
        _picker.Choice = Path.Combine(Path.GetTempPath(), "Music");
        _scanner.Result = new ScanResult(3, 1, 10, 2, [new ScanFailure("x.flac", "broken")]);
        _library.Tracks = [Track("One"), Track("Two"), Track("Three")];

        await _viewModel.AddFolderCommand.ExecuteAsync(null);

        Assert.Equal(_picker.Choice, _scanner.ScannedFolder);
        Assert.Equal("Scan finished: 3 added, 1 updated, 10 unchanged, 2 no longer found, 1 could not be read",
            _viewModel.ScanText);
        Assert.Equal(3, _viewModel.Tracks.Count);
        Assert.False(_viewModel.IsScanning);
    }

    [Fact]
    public async Task Dismissing_the_folder_dialog_does_nothing()
    {
        _picker.Choice = null;

        await _viewModel.AddFolderCommand.ExecuteAsync(null);

        Assert.Null(_scanner.ScannedFolder);
        Assert.Null(_viewModel.ScanText);
        Assert.Equal(0, _library.LoadCount);
    }

    [Fact]
    public async Task Scan_progress_is_exposed_while_scanning()
    {
        _picker.Choice = "folder";
        (int, int, string?)? seenWhileScanning = null;
        _scanner.DuringScan = progress =>
        {
            progress!.Report(new ScanProgress(5, 10));
            seenWhileScanning = (_viewModel.ScanProcessed, _viewModel.ScanTotal, _viewModel.ScanText);
        };

        await _viewModel.AddFolderCommand.ExecuteAsync(null);

        Assert.Equal((5, 10, "Scanning 5 of 10"), seenWhileScanning);
    }

    [Fact]
    public async Task A_folder_that_cannot_be_scanned_shows_an_error()
    {
        _picker.Choice = "missing-folder";
        _scanner.Failure = new DirectoryNotFoundException("not there");

        await _viewModel.AddFolderCommand.ExecuteAsync(null);

        Assert.Contains("missing-folder", _viewModel.ErrorMessage);
        Assert.Contains("not there", _viewModel.ErrorMessage);
        Assert.False(_viewModel.IsScanning);
    }

    [Fact]
    public async Task Cancelling_stops_the_scan_and_still_reloads_what_was_found()
    {
        _picker.Choice = "folder";
        _scanner.WaitForCancellation = true;

        var run = _viewModel.AddFolderCommand.ExecuteAsync(null);
        await _scanner.Started.Task;
        Assert.True(_viewModel.IsScanning);
        Assert.False(_viewModel.AddFolderCommand.CanExecute(null)); // no second scan at the same time

        _viewModel.CancelScanCommand.Execute(null);
        await run;

        Assert.Equal("Scan cancelled", _viewModel.ScanText);
        Assert.False(_viewModel.IsScanning);
        Assert.Equal(1, _library.LoadCount);
    }

    [Fact]
    public async Task Playing_a_row_plays_that_song_and_queues_the_whole_list()
    {
        _library.Tracks = [Track("One"), Track("Two"), Track("Three")];
        await _viewModel.LoadAsync();

        await _viewModel.PlayCommand.ExecuteAsync(_viewModel.Tracks[1]);

        Assert.Equal(new Uri(Path.Combine(Path.GetTempPath(), "Three.flac")).LocalPath,
            Assert.IsType<LocalFileSource>(_audio.Loaded).Path);
        // The queue runs in the order shown, which is by title.
        Assert.Equal(["One", "Three", "Two"], _playerViewModel.QueueItems.Select(i => i.Track.Title));
        Assert.Equal("Three",
            _playerViewModel.QueueItems[_playerViewModel.QueueItems.ToList().FindIndex(i => i.IsCurrent)].Track.Title);
    }

    [Fact]
    public async Task A_row_that_is_no_longer_in_the_list_still_plays()
    {
        await _viewModel.PlayCommand.ExecuteAsync(Track("Gone"));

        Assert.Equal("Gone", _playerViewModel.Title);
    }

    [Fact]
    public async Task The_row_menu_can_queue_a_song_next_or_last()
    {
        _library.Tracks = [Track("One"), Track("Two")];
        await _viewModel.LoadAsync();
        await _viewModel.PlayCommand.ExecuteAsync(_viewModel.Tracks[0]);

        await _viewModel.AddToQueueCommand.ExecuteAsync([Track("Last")]);
        await _viewModel.PlayNextCommand.ExecuteAsync([Track("Next")]);

        Assert.Equal(["One", "Next", "Two", "Last"], _playerViewModel.QueueItems.Select(i => i.Track.Title));
    }

    private static TrackSummary Track(string title) =>
        new(Guid.NewGuid(), title, "Artist", "Album", TimeSpan.FromMinutes(3),
            new Uri(Path.Combine(Path.GetTempPath(), title + ".flac")).AbsoluteUri);
}