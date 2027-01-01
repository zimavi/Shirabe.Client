using Shirabe.Client.Services;
using Shirabe.Client.ViewModels;
using Shirabe.Core.Library;
using Shirabe.Core.Media;

using Xunit;

namespace Shirabe.Tests;

public class PlayRecorderTests
{
    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.FromUnixTimeSeconds(1_700_000_000);

        public override DateTimeOffset GetUtcNow() => Now;

        public override TimeZoneInfo LocalTimeZone { get; } =
            TimeZoneInfo.CreateCustomTimeZone("test", TimeSpan.FromHours(3), "test", "test");
    }

    internal sealed class History : IPlayHistory
    {
        public List<Play> Plays { get; } = [];
        public int Updates { get; private set; }

        public Task AddAsync(Play play, CancellationToken cancellationToken = default)
        {
            Plays.Add(play);
            return Task.CompletedTask;
        }

        public Task UpdateAsync(Guid playId, TimeSpan listened, TimeSpan heard,
            CancellationToken cancellationToken = default)
        {
            var at = Plays.FindIndex(p => p.Id == playId);
            Plays[at] = Plays[at] with { Listened = listened, Heard = heard };
            Updates++;
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<Play>> GetPlaysAsync(DateTimeOffset since,
            CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<Play>>(Plays);

        public Task<IReadOnlyList<Guid>> GetRecentlyPlayedAsync(int count,
            CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<Guid>>(
            [.. Plays.OrderByDescending(p => p.StartedAt).Select(p => p.RecordingId).OfType<Guid>().Distinct().Take(count)]);

        public Exception? ClearFailure { get; set; }

        public Task ClearAsync(CancellationToken cancellationToken = default)
        {
            if (ClearFailure is not null) return Task.FromException(ClearFailure);
            Plays.Clear();
            return Task.CompletedTask;
        }
    }

    /// <summary>A recorder over the fake player, whose songs are 120 s long.</summary>
    private sealed class Rig
    {
        public FakeAudioPlayer Engine { get; } = new();
        public Clock Clock { get; } = new();
        public AppSettings Settings { get; } = new();
        public History History { get; } = new();
        public PlayerViewModel Player { get; }
        public PlayRecorder Recorder { get; }

        public Rig()
        {
            Player = new PlayerViewModel(Engine, Settings);
            Recorder = new PlayRecorder(Player, Settings, History, Clock);
        }

        /// <summary>Lets the song play on, a second of real time at a time, to this position.</summary>
        public async Task PlayToAsync(int second, double speed = 1)
        {
            while (Engine.Position < TimeSpan.FromSeconds(second))
            {
                Engine.Position += TimeSpan.FromSeconds(speed);
                Clock.Now += TimeSpan.FromSeconds(1);
                await Recorder.TickAsync();
            }
        }
    }

    private static TrackSummary Track() =>
        new(Guid.NewGuid(), "Song", "Artist", "Album", TimeSpan.FromSeconds(120), "file:///Music/01.flac");

    [Fact]
    public async Task A_song_sent_into_a_room_is_counted_without_a_library_song()
    {
        var rig = new Rig();
        rig.Player.MemorySources = _ => new LocalFileSource("sent.flac");
        await rig.Player.PlayTracksAsync([Track() with { MediaUri = "room:1" }], 0);

        await rig.PlayToAsync(70);

        Assert.Null(Assert.Single(rig.History.Plays).RecordingId);
    }

    [Fact]
    public async Task A_play_is_added_once_it_counts_and_its_times_kept_up_to_date()
    {
        var rig = new Rig();
        var track = Track();
        await rig.Player.PlayAsync(track);

        await rig.PlayToAsync(59);
        Assert.Empty(rig.History.Plays);

        await rig.PlayToAsync(100);
        var play = Assert.Single(rig.History.Plays);
        Assert.Equal((track.RecordingId, "Song", "Artist", "Album"),
            (play.RecordingId, play.Title, play.Artist, play.Album));
        Assert.Equal(TimeSpan.FromHours(3), play.StartedAt.Offset);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1_700_000_000), play.StartedAt);
        Assert.Equal(TimeSpan.FromSeconds(90), play.Listened); // written every half minute after it counted
        Assert.Equal(1, rig.History.Updates);

        rig.Player.Pause();
        await rig.Recorder.TickAsync();
        await rig.Recorder.TickAsync();
        Assert.Equal(TimeSpan.FromSeconds(100), rig.History.Plays[0].Heard);
        Assert.Equal(2, rig.History.Updates); // once per pause, not once per tick
    }

    [Fact]
    public async Task The_next_song_and_a_song_started_over_close_the_play_before()
    {
        var rig = new Rig();
        await rig.Player.PlayAsync(Track());
        await rig.PlayToAsync(70);

        await rig.Player.PlayAsync(Track());
        rig.Engine.Position = TimeSpan.Zero;
        await rig.PlayToAsync(65);
        rig.Player.SeekTo(TimeSpan.Zero);
        await rig.PlayToAsync(62);
        rig.Player.Pause();
        await rig.Recorder.TickAsync();

        Assert.Equal([70, 65, 62], rig.History.Plays.Select(p => p.Listened.TotalSeconds));
    }

    [Fact]
    public async Task At_another_speed_listening_takes_another_time_than_the_song()
    {
        var rig = new Rig();
        rig.Settings.PlaybackSpeedControl = true;
        rig.Settings.PlaybackSpeed = 2;
        await rig.Player.PlayAsync(Track());

        await rig.PlayToAsync(60, speed: 2);

        var play = Assert.Single(rig.History.Plays);
        Assert.Equal((30, 60), (play.Listened.TotalSeconds, play.Heard.TotalSeconds));
    }

    [Fact]
    public async Task Nothing_is_written_while_switched_off()
    {
        var rig = new Rig();
        rig.Settings.KeepPlayHistory = false;
        await rig.Player.PlayAsync(Track());
        await rig.PlayToAsync(120);
        Assert.Empty(rig.History.Plays);

        rig.Settings.KeepPlayHistory = true;
        await rig.Player.PlayAsync(Track());
        rig.Engine.Position = TimeSpan.Zero;
        await rig.PlayToAsync(60);
        rig.Settings.KeepPlayHistory = false; // switched off mid-song: what is there stays, and grows no further
        await rig.PlayToAsync(120);

        Assert.Equal(60, Assert.Single(rig.History.Plays).Listened.TotalSeconds);
        Assert.Equal(0, rig.History.Updates);
    }
}