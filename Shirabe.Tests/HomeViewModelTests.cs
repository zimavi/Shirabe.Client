using Shirabe.Client.ViewModels;
using Shirabe.Core.Library;

using Xunit;

namespace Shirabe.Tests;

public class HomeViewModelTests
{
    private readonly FakeLibrary _library = new();
    private readonly PlayRecorderTests.History _history = new();
    private readonly PlayerViewModel _player;
    private readonly HomeViewModel _home;

    public HomeViewModelTests()
    {
        SynchronizationContext.SetSynchronizationContext(null);
        _player = new PlayerViewModel(new FakeAudioPlayer());
        _home = new HomeViewModel(_player, library: _library, history: _history);
    }

    private static TrackSummary Song(string title) =>
        new(Guid.NewGuid(), title, null, null, null, $"file:///{title}.flac");

    private Play PlayOf(TrackSummary song, int minute) => new(Guid.NewGuid(), song.RecordingId,
        new DateTimeOffset(2026, 12, 12, 20, minute, 0, TimeSpan.Zero), default, default, song.Title, null, null, null);

    [Fact]
    public async Task Recently_played_shows_songs_still_in_the_library_newest_first()
    {
        var (one, two, gone) = (Song("one"), Song("two"), Song("gone"));
        _library.Tracks = [one, two];
        await _history.AddAsync(PlayOf(one, 1), TestContext.Current.CancellationToken);
        await _history.AddAsync(PlayOf(gone, 2), TestContext.Current.CancellationToken);
        await _history.AddAsync(PlayOf(two, 3), TestContext.Current.CancellationToken);

        await _home.LoadAsync();

        Assert.Equal([two, one], _home.Recent);
        Assert.False(_home.IsLibraryEmpty);
    }

    [Fact]
    public async Task Continue_plays_the_recent_songs_when_nothing_is_loaded_and_is_off_while_playing()
    {
        var song = Song("one");
        _library.Tracks = [song];
        Assert.False(_home.ContinueCommand.CanExecute(null));
        await _history.AddAsync(PlayOf(song, 1), TestContext.Current.CancellationToken);
        await _home.LoadAsync();
        Assert.True(_home.ContinueCommand.CanExecute(null));

        await _home.ContinueCommand.ExecuteAsync(null);

        Assert.Equal(song, _player.CurrentTrack);
        Assert.False(_home.ContinueCommand.CanExecute(null));
    }

    [Fact]
    public async Task An_empty_library_offers_a_folder_instead_of_shuffle()
    {
        await _home.LoadAsync();

        Assert.True(_home.IsLibraryEmpty);
        Assert.False(_home.CanShuffle);
        Assert.True(_home.ShowDropHint);
    }
}