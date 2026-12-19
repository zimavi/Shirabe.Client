using Shirabe.Client.Services;
using Shirabe.Client.ViewModels;
using Shirabe.Core.Library;
using Shirabe.Core.Media;
using Shirabe.Core.Playback;

using Xunit;

namespace Shirabe.Tests;

/// <summary>Playing only a part of a song: loading at its start, the end, looping, and keeping it.</summary>
public class PlayerSectionTests
{
    private readonly FakeAudioPlayer _audio = new(); // every song is 120 s long
    private readonly FakeSectionStore _store = new();
    private readonly PlayerViewModel _player;

    public PlayerSectionTests()
    {
        SynchronizationContext.SetSynchronizationContext(null);
        _player = new PlayerViewModel(_audio) { SectionStore = _store };
    }

    private static PlaybackSection Part(double start, double end, bool enabled = true) =>
        new(TimeSpan.FromSeconds(start), TimeSpan.FromSeconds(end), enabled);

    private static TrackSummary Track(string title, string artist = "Artist") =>
        new(Guid.NewGuid(), title, artist, "Album", TimeSpan.FromMinutes(2),
            new Uri(Path.Combine(Path.GetTempPath(), title + ".flac")).AbsoluteUri);

    private async Task<List<TrackSummary>> PlayAsync(params string[] titles)
    {
        var tracks = titles.Select(t => Track(t)).ToList();
        await _player.PlayTracksAsync(tracks, 0);
        return tracks;
    }

    private void At(double seconds) => _audio.Position = TimeSpan.FromSeconds(seconds);

    [Fact]
    public async Task A_song_with_a_section_starts_at_its_start_before_it_is_heard()
    {
        var song = Track("A");
        _store.Sections[song.RecordingId] = Part(30, 50);

        await _player.PlayTracksAsync([song], 0);

        Assert.Equal(TimeSpan.FromSeconds(30), _audio.Position);
        Assert.Equal(30, _player.PositionSeconds);
        Assert.Equal(PlaybackState.Playing, _audio.State);
        Assert.True(_player.IsSectionOn);
    }

    [Fact]
    public async Task A_section_that_is_off_is_kept_and_does_not_play()
    {
        var song = Track("A");
        _store.Sections[song.RecordingId] = Part(30, 50, enabled: false);

        await _player.PlayTracksAsync([song], 0);
        At(80);
        _player.CheckSection();

        Assert.Empty(_audio.Seeks);
        Assert.True(_player.HasSection);
        Assert.False(_player.IsSectionOn);
        Assert.Equal(TimeSpan.FromSeconds(80), _audio.Position);
    }

    [Fact]
    public async Task Before_the_end_nothing_happens_and_at_the_end_the_next_song_plays()
    {
        var songs = await PlayAsync("A", "B");
        _store.Sections[songs[0].RecordingId] = Part(10, 20);
        await _player.PlayTracksAsync(songs, 0); // again, now with the section

        At(19.98);
        _player.CheckSection();
        Assert.Equal("A", _player.Title);

        At(20);
        _player.CheckSection();
        Assert.Equal("B", _player.Title);
        Assert.Equal(PlaybackState.Playing, _audio.State);
    }

    [Fact]
    public async Task A_seek_past_the_end_ends_the_section_at_once()
    {
        var songs = await PlayAsync("A", "B");
        _store.Sections[songs[0].RecordingId] = Part(10, 20);
        await _player.PlayTracksAsync(songs, 0);

        At(100);
        _player.CheckSection();

        Assert.Equal("B", _player.Title);
    }

    [Fact]
    public async Task A_seek_before_the_start_plays_on_through_it()
    {
        var songs = await PlayAsync("A", "B");
        _store.Sections[songs[0].RecordingId] = Part(10, 20);
        await _player.PlayTracksAsync(songs, 0);

        At(2);
        _player.CheckSection();

        Assert.Equal("A", _player.Title);
        Assert.Equal(TimeSpan.FromSeconds(2), _audio.Position);
    }

    [Fact]
    public async Task Repeat_one_loops_the_section_without_loading_the_song_again()
    {
        var songs = await PlayAsync("A", "B");
        _store.Sections[songs[0].RecordingId] = Part(10, 20);
        await _player.PlayTracksAsync(songs, 0);
        _player.SetRepeat(RepeatMode.One);
        var loads = _audio.Loads.Count;

        At(20.01);
        _player.CheckSection();

        Assert.Equal("A", _player.Title);
        Assert.Equal(TimeSpan.FromSeconds(10), _audio.Position);
        Assert.Equal(loads, _audio.Loads.Count);
        Assert.Equal(PlaybackState.Playing, _audio.State);
    }

    [Fact]
    public async Task A_section_to_the_songs_end_leaves_the_end_to_the_player_and_loops_from_its_start()
    {
        var song = Track("A");
        _store.Sections[song.RecordingId] = Part(10, 120);
        await _player.PlayTracksAsync([song], 0);
        _player.SetRepeat(RepeatMode.One);
        var loads = _audio.Loads.Count;

        At(119.99);
        _player.CheckSection();
        Assert.Equal(TimeSpan.FromSeconds(119.99), _audio.Position); // not cut short by the check

        _audio.RaiseEnded(); // the song ends by itself
        Assert.Equal(TimeSpan.FromSeconds(10), _audio.Position);
        Assert.Equal(PlaybackState.Playing, _audio.State);
        Assert.Equal(loads, _audio.Loads.Count);
    }

    [Fact]
    public async Task At_the_end_of_the_queue_it_stops_at_the_section_start()
    {
        var song = Track("A");
        _store.Sections[song.RecordingId] = Part(10, 20);
        await _player.PlayTracksAsync([song], 0);

        At(20);
        _player.CheckSection();

        Assert.Equal(PlaybackState.Stopped, _audio.State);
        Assert.Equal(10, _player.PositionSeconds);
    }

    [Fact]
    public async Task The_end_is_not_handled_twice_while_the_way_on_is_still_loading()
    {
        var songs = await PlayAsync("A", "B", "C");
        _store.Sections[songs[0].RecordingId] = Part(10, 20);
        var gate = new TaskCompletionSource<PlaybackSection?>();
        _store.Gates[songs[1].RecordingId] = gate;
        await _player.PlayTracksAsync(songs, 0);
        var loads = _audio.Loads.Count;

        At(20);
        _player.CheckSection(); // B is being loaded: its section is still being read
        _player.CheckSection();
        _player.CheckSection();
        gate.SetResult(null);

        Assert.Equal("B", _player.Title);
        Assert.Equal(loads + 1, _audio.Loads.Count); // C was not loaded and skipped over
    }

    [Fact]
    public async Task Previous_goes_back_to_the_section_start_unless_it_is_only_a_moment_in()
    {
        var songs = await PlayAsync("A", "B");
        _store.Sections[songs[1].RecordingId] = Part(60, 80);
        await _player.NextCommand.ExecuteAsync(null);
        At(62); // 2 s into the section, 62 s into the song

        await _player.PreviousCommand.ExecuteAsync(null);
        Assert.Equal("A", _player.Title);
    }

    [Fact]
    public async Task Previous_restarts_the_section_when_it_is_well_into_it()
    {
        var songs = await PlayAsync("A", "B");
        _store.Sections[songs[1].RecordingId] = Part(60, 80);
        await _player.NextCommand.ExecuteAsync(null);
        At(70);

        await _player.PreviousCommand.ExecuteAsync(null);

        Assert.Equal("B", _player.Title);
        Assert.Equal(TimeSpan.FromSeconds(60), _audio.Position);
    }

    [Fact]
    public async Task A_section_is_set_on_validated_stored_toggled_and_cleared()
    {
        var song = (await PlayAsync("A"))[0];

        Assert.False(await _player.SetSectionAsync(TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(10.5))); // too short
        Assert.False(await _player.SetSectionAsync(TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(500))); // past the song
        Assert.Null(_player.Section);

        Assert.True(await _player.SetSectionAsync(TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(20)));
        Assert.Equal(Part(10, 20), _store.Sections[song.RecordingId]);

        await _player.ToggleSectionAsync();
        Assert.Equal(Part(10, 20, enabled: false), _store.Sections[song.RecordingId]);
        Assert.False(_player.IsSectionOn);

        await _player.ClearSectionAsync();
        Assert.False(_store.Sections.ContainsKey(song.RecordingId));
        Assert.False(_player.HasSection);
    }

    [Fact]
    public async Task A_section_can_be_set_while_off_and_stays_off()
    {
        var song = (await PlayAsync("A"))[0];

        Assert.True(await _player.SetSectionAsync(TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(20), enabled: false));

        Assert.Equal(Part(10, 20, enabled: false), _store.Sections[song.RecordingId]);
        Assert.False(_player.IsSectionOn);
    }

    [Fact]
    public async Task Marking_only_a_start_runs_to_the_songs_end_and_only_an_end_from_the_beginning()
    {
        await PlayAsync("A");

        Assert.True(await _player.SetSectionStartAsync(TimeSpan.FromSeconds(30)));
        Assert.Equal(Part(30, 120), _player.Section);

        await _player.ClearSectionAsync();
        Assert.True(await _player.SetSectionEndAsync(TimeSpan.FromSeconds(40)));
        Assert.Equal(Part(0, 40), _player.Section);
    }

    [Fact]
    public async Task A_start_after_the_end_is_refused_and_nothing_changes()
    {
        await PlayAsync("A");
        await _player.SetSectionAsync(TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(20));

        Assert.False(await _player.SetSectionStartAsync(TimeSpan.FromSeconds(25)));

        Assert.Equal(Part(10, 20), _player.Section);
    }

    [Fact]
    public async Task A_dropped_file_has_no_section_and_cannot_get_one()
    {
        var dropped = Track("A", PlayerViewModel.DroppedFileArtist);
        _store.Sections[dropped.RecordingId] = Part(10, 20);

        await _player.PlayTracksAsync([dropped], 0);

        Assert.False(_player.CanEditSection);
        Assert.False(_player.HasSection);
        Assert.False(await _player.SetSectionAsync(TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(20)));
    }

    [Fact]
    public async Task Removing_the_song_that_plays_drops_its_section_from_the_player()
    {
        var song = (await PlayAsync("A"))[0];
        await _player.SetSectionAsync(TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(20));

        _player.Forget([song.RecordingId]);

        Assert.False(_player.HasSection);
        Assert.False(_player.CanEditSection);
    }

    [Fact]
    public async Task Gapless_does_not_join_on_a_song_that_has_to_start_inside_itself()
    {
        var audio = new JoiningFake();
        var player = new PlayerViewModel(audio, new AppSettings { Gapless = true }) { SectionStore = _store };
        var songs = new[] { Track("A"), Track("B") };
        _store.Sections[songs[1].RecordingId] = Part(30, 50);

        await player.PlayTracksAsync(songs, 0);

        Assert.Null(audio.Next);

        await player.PlayTracksAsync([songs[0], Track("C")], 0); // a song with no section is joined on
        Assert.NotNull(audio.Next);
    }

    [Fact]
    public async Task Set_here_takes_the_position_to_ten_milliseconds_and_the_boxes_follow()
    {
        await PlayAsync("A");
        At(30.0049);
        await _player.SetSectionStartHereCommand.ExecuteAsync(null);
        At(70.5);
        await _player.SetSectionEndHereCommand.ExecuteAsync(null);

        Assert.Equal(new PlaybackSection(TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(70.5)), _player.Section);
        Assert.Equal(("0:30", "1:10.5"), (_player.SectionStartText, _player.SectionEndText));
        Assert.Null(_player.SectionMessage);
    }

    [Fact]
    public async Task Set_here_at_a_place_that_makes_no_section_says_so_and_changes_nothing()
    {
        await PlayAsync("A");
        await _player.SetSectionAsync(TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(20));

        At(25);
        await _player.SetSectionStartHereCommand.ExecuteAsync(null); // after the end

        Assert.Equal(Part(10, 20), _player.Section);
        Assert.NotNull(_player.SectionMessage);
    }

    [Fact]
    public async Task Typed_times_make_the_section_and_an_empty_box_means_the_songs_edge()
    {
        await PlayAsync("A");

        _player.SectionStartText = "1:05";
        _player.SectionEndText = "";
        await _player.ApplySectionTimesCommand.ExecuteAsync(null);
        Assert.Equal(Part(65, 120), _player.Section);

        _player.SectionStartText = "";
        _player.SectionEndText = "0:40.5";
        await _player.ApplySectionTimesCommand.ExecuteAsync(null);
        Assert.Equal(new PlaybackSection(TimeSpan.Zero, TimeSpan.FromSeconds(40.5)), _player.Section);
    }

    [Fact]
    public async Task Typed_times_that_are_not_times_or_not_a_section_are_refused_with_a_message()
    {
        await PlayAsync("A");
        await _player.SetSectionAsync(TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(20));

        _player.SectionStartText = "abc";
        await _player.ApplySectionTimesCommand.ExecuteAsync(null);
        Assert.NotNull(_player.SectionMessage);
        Assert.Equal(Part(10, 20), _player.Section);

        _player.SectionStartText = "0:30"; // after the end
        await _player.ApplySectionTimesCommand.ExecuteAsync(null);
        Assert.NotNull(_player.SectionMessage);
        Assert.Equal(Part(10, 20), _player.Section);
    }

    [Fact]
    public async Task Typed_times_keep_the_section_off_when_it_was_off_and_empty_boxes_do_nothing()
    {
        await PlayAsync("A");
        await _player.SetSectionAsync(TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(20), enabled: false);

        _player.SectionEndText = "0:25";
        await _player.ApplySectionTimesCommand.ExecuteAsync(null);
        Assert.Equal(Part(10, 25, enabled: false), _player.Section);

        await _player.ClearSectionCommand.ExecuteAsync(null);
        await _player.ApplySectionTimesCommand.ExecuteAsync(null); // both boxes empty
        Assert.Null(_player.Section);
    }

    private sealed class JoiningFake : FakeAudioPlayer, IPreloadingPlayer
    {
        public IMediaSource? Next { get; private set; }

        public event EventHandler<IMediaSource>? Advanced
        {
            add { }
            remove { }
        }

        public Task SetNextAsync(IMediaSource? source, TimeSpan crossfade = default, float gain = 1,
            CancellationToken cancellationToken = default)
        {
            Next = source;
            return Task.CompletedTask;
        }
    }

    private sealed class FakeSectionStore : ISectionStore
    {
        public Dictionary<Guid, PlaybackSection> Sections { get; } = [];

        /// <summary>Makes reading a song's section wait until the source is completed.</summary>
        public Dictionary<Guid, TaskCompletionSource<PlaybackSection?>> Gates { get; } = [];

        public Task<PlaybackSection?> GetSectionAsync(Guid recordingId, CancellationToken cancellationToken = default) =>
            Gates.TryGetValue(recordingId, out var gate)
                ? gate.Task
                : Task.FromResult(Sections.GetValueOrDefault(recordingId));

        public Task SetSectionAsync(Guid recordingId, PlaybackSection section, CancellationToken cancellationToken = default)
        {
            Sections[recordingId] = section;
            return Task.CompletedTask;
        }

        public Task ClearSectionAsync(Guid recordingId, CancellationToken cancellationToken = default)
        {
            Sections.Remove(recordingId);
            return Task.CompletedTask;
        }
    }
}