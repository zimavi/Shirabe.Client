using Shirabe.Client.Plugins;
using Shirabe.Client.ViewModels;
using Shirabe.Core.Library;
using Shirabe.Plugins;

using Xunit;

using CorePlaybackState = Shirabe.Core.Playback.PlaybackState;
using PluginPlaybackState = Shirabe.Plugins.PlaybackState;

namespace Shirabe.Tests;

/// <summary>What plugins see of the player and the queue, and what they can do to them.</summary>
public sealed class PluginPlayerTests
{
    private readonly FakeAudioPlayer _audio = new();
    private readonly PlayerViewModel _player;
    private readonly IPlayback _playback;
    private readonly IQueue _queue;

    public PluginPlayerTests()
    {
        SynchronizationContext.SetSynchronizationContext(null);
        _player = new PlayerViewModel(_audio);
        var services = new PluginServices(secretStore: null);
        services.UsePlayer(_player);
        _playback = services.Playback;
        _queue = services.Queue;
    }

    [Fact]
    public async Task Nothing_loaded_is_stopped_without_a_track()
    {
        var snapshot = await _playback.GetSnapshotAsync(TestContext.Current.CancellationToken);

        Assert.Equal(PluginPlaybackState.Stopped, snapshot.State);
        Assert.Null(snapshot.Track);
        Assert.Empty(await _queue.GetAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task A_playing_song_is_described_without_a_path_and_loading_it_is_announced()
    {
        var events = new List<PlaybackChangedEventArgs>();
        _playback.Changed += (_, e) => events.Add(e);

        await _player.PlayTracksAsync(Tracks("A", "B"), 0);

        var snapshot = await _playback.GetSnapshotAsync(TestContext.Current.CancellationToken);
        Assert.Equal(PluginPlaybackState.Playing, snapshot.State);
        Assert.Equal("A", snapshot.Track!.Title);
        Assert.Equal(["Artist"], snapshot.Track.Artists);
        Assert.Equal("Album", snapshot.Track.Album);
        Assert.Equal(TimeSpan.FromMinutes(3), snapshot.Track.Duration);
        Assert.Contains(events, e => e.Reason == PlaybackChangeReason.Loaded && e.Snapshot.Track!.Title == "A");
        Assert.Contains(events, e => e.Reason == PlaybackChangeReason.Resumed);
    }

    [Fact]
    public async Task Pause_seek_volume_next_and_previous_work_and_are_announced()
    {
        await _player.PlayTracksAsync(Tracks("A", "B"), 0);
        var events = new List<PlaybackChangeReason>();
        _playback.Changed += (_, e) => events.Add(e.Reason);
        var ct = TestContext.Current.CancellationToken;

        await _playback.PlayPauseAsync(ct);
        Assert.Equal(CorePlaybackState.Paused, _audio.State);
        Assert.Contains(PlaybackChangeReason.Paused, events);

        await _playback.SeekAsync(TimeSpan.FromSeconds(30), ct);
        Assert.Equal(TimeSpan.FromSeconds(30), _audio.Position);
        Assert.Contains(PlaybackChangeReason.Seeked, events);

        await _playback.SetVolumeAsync(3, ct);
        Assert.Equal(1, _player.Volume); // clamped
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => _playback.SetVolumeAsync(double.NaN, ct));

        await _playback.NextAsync(ct);
        Assert.Equal("B", _player.Title);

        await _playback.PreviousAsync(ct); // at the start of B: goes back to A
        Assert.Equal("A", _player.Title);
    }

    [Fact]
    public async Task Controls_do_nothing_while_nothing_is_loaded()
    {
        var ct = TestContext.Current.CancellationToken;

        await _playback.PlayPauseAsync(ct);
        await _playback.NextAsync(ct);
        await _playback.PreviousAsync(ct);
        await _playback.SeekAsync(TimeSpan.FromSeconds(5), ct);

        Assert.Equal(CorePlaybackState.Stopped, _audio.State);
    }

    [Fact]
    public async Task The_queue_lists_entries_in_play_order_and_tells_which_is_current()
    {
        var ct = TestContext.Current.CancellationToken;
        await _player.PlayTracksAsync(Tracks("A", "B", "C"), 1);

        var entries = await _queue.GetAsync(ct);

        Assert.Equal(["A", "B", "C"], Titles(entries));
        Assert.Equal([false, true, false], entries.Select(e => e.IsCurrent));
        Assert.Equal(3, entries.Select(e => e.Id).Distinct().Count());
        Assert.Equal(entries.Select(e => e.Id), (await _queue.GetAsync(ct)).Select(e => e.Id)); // the ids are stable
    }

    [Fact]
    public async Task The_same_song_queued_twice_has_two_entries()
    {
        var track = Track("A");
        await _player.PlayTracksAsync([track, track], 0);

        var entries = await _queue.GetAsync(TestContext.Current.CancellationToken);

        Assert.Equal(2, entries.Select(e => e.Id).Distinct().Count());
    }

    [Fact]
    public async Task Jump_remove_move_and_clear_edit_the_queue()
    {
        var ct = TestContext.Current.CancellationToken;
        await _player.PlayTracksAsync(Tracks("A", "B", "C", "D"), 0);
        var ids = (await _queue.GetAsync(ct)).Select(e => e.Id).ToList();
        var announced = new List<IReadOnlyList<QueueEntry>>();
        _queue.Changed += (_, e) => announced.Add(e.Entries);

        Assert.False(await _queue.RemoveAsync(ids[0], ct)); // the loaded entry cannot go
        Assert.True(await _queue.RemoveAsync(ids[1], ct));
        Assert.False(await _queue.RemoveAsync(ids[1], ct)); // already gone
        Assert.Equal(["A", "C", "D"], Titles(await _queue.GetAsync(ct)));

        Assert.True(await _queue.MoveAsync(ids[3], 0, ct));
        Assert.False(await _queue.MoveAsync(ids[3], 9, ct));
        Assert.Equal(["D", "A", "C"], Titles(await _queue.GetAsync(ct)));
        Assert.Equal("A", _player.Title); // still the loaded song

        Assert.True(await _queue.JumpAsync(ids[2], ct));
        Assert.Equal("C", _player.Title);
        Assert.False(await _queue.JumpAsync("nonsense", ct));

        await _queue.ClearUpcomingAsync(ct);
        Assert.Equal(["C"], Titles(await _queue.GetAsync(ct)));

        Assert.NotEmpty(announced);
        Assert.Equal(["C"], Titles(announced[^1]));
    }

    [Fact]
    public async Task Moving_to_another_song_announces_the_queue_with_the_new_current_entry()
    {
        await _player.PlayTracksAsync(Tracks("A", "B"), 0);
        IReadOnlyList<QueueEntry>? last = null;
        _queue.Changed += (_, e) => last = e.Entries;

        await _player.NextCommand.ExecuteAsync(null);

        Assert.Equal([false, true], last!.Select(e => e.IsCurrent));
    }

    [Fact]
    public async Task A_song_dropped_on_the_window_has_no_artist()
    {
        await _player.OpenAsync(Path.Combine(Path.GetTempPath(), "dropped.flac"));

        var snapshot = await _playback.GetSnapshotAsync(TestContext.Current.CancellationToken);

        Assert.Empty(snapshot.Track!.Artists);
    }

    private static string[] Titles(IReadOnlyList<QueueEntry> entries) => [.. entries.Select(e => e.Track.Title)];

    private static TrackSummary Track(string title) =>
        new(Guid.NewGuid(), title, "Artist", "Album", TimeSpan.FromMinutes(3),
            new Uri(Path.Combine(Path.GetTempPath(), title + ".flac")).AbsoluteUri);

    private static List<TrackSummary> Tracks(params string[] titles) => [.. titles.Select(Track)];
}