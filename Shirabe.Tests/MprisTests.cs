using Shirabe.Client.Services;
using Shirabe.Client.ViewModels;
using Shirabe.Core.Library;
using Shirabe.Core.Playback;
using Shirabe.Metadata;

using Tmds.DBus;

using Xunit;

namespace Shirabe.Tests;

public class MprisTests
{
    private static readonly TrackSummary Song = new(Guid.NewGuid(), "Song", "A feat. B", "Album",
        TimeSpan.FromSeconds(120), new Uri(Path.GetFullPath("song.flac")).AbsoluteUri,
        CoverUrl: "https://example.com/c.jpg")
    {
        Artists = [new CreditedArtist("A", ""), new CreditedArtist("B", "")],
    };

    private readonly FakeAudioPlayer _engine = new();
    private readonly AppSettings _settings = new();
    private readonly PlayerViewModel _player;
    private readonly Queue<Action> _later = new();
    private readonly Mpris _mpris;

    public MprisTests()
    {
        _player = new PlayerViewModel(_engine, _settings);
        _mpris = new Mpris(_player, _settings, "shirabe", () => { }, () => { }, _later.Enqueue);
    }

    private IMprisPlayer Bus => _mpris;

    private void Flush()
    {
        while (_later.TryDequeue(out var action)) action();
    }

    private async Task<IDictionary<string, object>> Metadata() =>
        (IDictionary<string, object>)await Bus.GetAsync("Metadata");

    [Fact]
    public async Task Nothing_loaded_is_stopped_without_metadata_or_controls()
    {
        var all = await Bus.GetAllAsync();

        Assert.Equal("Stopped", all["PlaybackStatus"]);
        Assert.Empty((IDictionary<string, object>)all["Metadata"]);
        Assert.Equal(false, all["CanPlay"]);
        await Bus.PlayAsync();
        Assert.Equal(PlaybackState.Stopped, _engine.State);
    }

    [Fact]
    public async Task Metadata_names_each_artist_and_the_length_in_microseconds()
    {
        await _player.PlayAsync(Song);

        var metadata = await Metadata();

        Assert.Equal("Song", metadata["xesam:title"]);
        Assert.Equal(["A", "B"], (string[])metadata["xesam:artist"]);
        Assert.Equal("Album", metadata["xesam:album"]);
        Assert.Equal(120_000_000L, metadata["mpris:length"]);
        Assert.Equal(Song.MediaUri, metadata["xesam:url"]);
        Assert.Equal("https://example.com/c.jpg", metadata["mpris:artUrl"]);
    }

    [Fact]
    public async Task The_cached_cover_wins_over_the_address()
    {
        var cover = Path.GetFullPath("cover.jpg");
        await _player.PlayAsync(Song with { ArtworkPath = cover });

        Assert.Equal(new Uri(cover).AbsoluteUri, (await Metadata())["mpris:artUrl"]);
    }

    [Fact]
    public async Task A_dropped_file_has_no_artist()
    {
        await _player.OpenAsync("song.flac");

        Assert.False((await Metadata()).ContainsKey("xesam:artist"));
    }

    [Fact]
    public async Task Changes_are_sent_once_the_player_is_done_changing()
    {
        var sent = new List<IReadOnlyList<string>>();
        var seeks = new List<long>();
        await Bus.WatchPropertiesAsync(changes => sent.Add([.. changes.Changed.Select(c => c.Key)]));
        await _mpris.WatchSeekedAsync(seeks.Add);

        await _player.PlayAsync(Song);
        Assert.Empty(sent);
        Flush();

        Assert.Contains("Metadata", Assert.Single(sent));
        Assert.Contains("PlaybackStatus", sent[0]);
        Assert.DoesNotContain("Position", sent[0]);
        Assert.Equal([0L], seeks);

        // Played again nothing looks different, but the position went back.
        await _player.PlayAsync(Song);
        Flush();
        Assert.Single(sent);
        Assert.Equal(2, seeks.Count);
    }

    [Fact]
    public async Task Stop_while_paused_is_announced()
    {
        await _player.PlayAsync(Song);
        await Bus.PauseAsync();
        Flush();
        object? status = null;
        await Bus.WatchPropertiesAsync(changes => status = changes.Changed.Single(c => c.Key == "PlaybackStatus").Value);

        await Bus.StopAsync();
        Flush();

        Assert.Equal("Stopped", status);
    }

    [Fact]
    public async Task Seeking_stays_inside_the_song_and_ignores_requests_for_another_one()
    {
        await _player.PlayAsync(Song);
        var id = (ObjectPath)(await Metadata())["mpris:trackid"];

        await Bus.SetPositionAsync(id, 30_000_000);
        Assert.Equal(TimeSpan.FromSeconds(30), _engine.Position);

        await Bus.SetPositionAsync(new ObjectPath("/app/shirabe/track/other"), 50_000_000);
        await Bus.SetPositionAsync(id, 500_000_000);
        await Bus.SetPositionAsync(id, -1);
        Assert.Equal(TimeSpan.FromSeconds(30), _engine.Position);

        await Bus.SeekAsync(-100_000_000);
        Assert.Equal(TimeSpan.Zero, _engine.Position);
    }

    [Fact]
    public async Task Volume_repeat_and_shuffle_can_be_set_but_not_the_speed()
    {
        await Bus.SetAsync("Volume", 0.25);
        await Bus.SetAsync("Volume", double.NaN);
        await Bus.SetAsync("LoopStatus", "Track");
        await Bus.SetAsync("Shuffle", true);
        await Bus.SetAsync("Rate", 1.5);

        Assert.Equal(0.25, _player.Volume);
        Assert.Equal(RepeatMode.One, _player.Repeat);
        Assert.True(_player.IsShuffleOn);
        Assert.Equal(1, _engine.Speed);

        await Bus.SetAsync("Volume", 7.0);
        Assert.Equal(1, _player.Volume);
    }

    [Theory]
    [InlineData("https://example.com/song.flac")]
    [InlineData("file://server/share/song.flac")]
    [InlineData("song.flac")]
    public async Task Only_local_file_addresses_are_opened(string address)
    {
        await Bus.OpenUriAsync(address);

        Assert.Empty(_engine.Loads);
    }

    [Fact]
    public async Task A_file_address_is_played()
    {
        await Bus.OpenUriAsync(new Uri(Path.GetFullPath("my song #1.flac")).AbsoluteUri);

        Assert.Equal("my song #1", _player.Title);
        Assert.Equal(PlaybackState.Playing, _engine.State);
    }

    // Needs a Linux session bus, e.g. dbus-run-session -- dotnet test ...
    [Fact]
    public async Task Over_a_real_bus_the_player_can_be_read_and_controlled()
    {
        Assert.SkipUnless(
            OperatingSystem.IsLinux() && Environment.GetEnvironmentVariable("DBUS_SESSION_BUS_ADDRESS") is { Length: > 0 },
            "No Linux session bus");

        await _player.PlayAsync(Song);
        var entry = $"shirabeTest{Environment.ProcessId}";
        await new Mpris(_player, _settings, entry, () => { }, () => { }, action => action()).StartAsync();

        using var client = new Connection(Address.Session!);
        await client.ConnectAsync();
        var name = "org.mpris.MediaPlayer2." + entry;
        var root = client.CreateProxy<IMprisRoot>(name, "/org/mpris/MediaPlayer2");
        var player = client.CreateProxy<IMprisPlayer>(name, "/org/mpris/MediaPlayer2");
        var changed = new TaskCompletionSource<object>(TaskCreationOptions.RunContinuationsAsynchronously);
        var seeked = new TaskCompletionSource<long>(TaskCreationOptions.RunContinuationsAsynchronously);
        await player.WatchPropertiesAsync(changes =>
        {
            foreach (var change in changes.Changed)
                if (change.Key == "PlaybackStatus")
                    changed.TrySetResult(change.Value);
        });
        await player.WatchSeekedAsync(position => seeked.TrySetResult(position));

        Assert.Equal("Shirabe", (await root.GetAllAsync())["Identity"]);
        var metadata = (IDictionary<string, object>)(await player.GetAllAsync())["Metadata"];
        Assert.Equal(["A", "B"], (string[])metadata["xesam:artist"]);

        await player.PlayPauseAsync();
        var timeout = TimeSpan.FromSeconds(10);
        Assert.Equal("Paused", await changed.Task.WaitAsync(timeout, TestContext.Current.CancellationToken));

        await player.SetPositionAsync((ObjectPath)metadata["mpris:trackid"], 5_000_000);
        Assert.Equal(5_000_000, await seeked.Task.WaitAsync(timeout, TestContext.Current.CancellationToken));

        await player.SetAsync("Volume", 0.5);
        Assert.Equal(0.5, await player.GetAsync("Volume"));
    }
}