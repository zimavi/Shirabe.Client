using Shirabe.Client.Services;
using Shirabe.Client.ViewModels;
using Shirabe.Core.Library;
using Shirabe.Core.Playback;
using Shirabe.Metadata;

using Xunit;

namespace Shirabe.Tests;

public class MediaSessionTests
{
    private static readonly TrackSummary Song = new(Guid.NewGuid(), "Song", "A feat. B", "Album",
        TimeSpan.FromSeconds(120), new Uri(Path.GetFullPath("song.flac")).AbsoluteUri)
    {
        Artists = [new CreditedArtist("A", ""), new CreditedArtist("B", "")],
    };

    private readonly FakeAudioPlayer _engine = new();
    private readonly AppSettings _settings = new();
    private readonly FakeCentre _centre = new();
    private readonly Queue<Action> _later = new();
    private readonly PlayerViewModel _player;

    public MediaSessionTests()
    {
        _player = new PlayerViewModel(_engine, _settings);
        _ = new MediaSession(_player, _settings, _centre, _later.Enqueue);
    }

    private void Flush()
    {
        while (_later.TryDequeue(out var action)) action();
    }

    private void Press(MediaCommand command, double seconds = 0)
    {
        _centre.Handler!(command, seconds);
        Flush();
    }

    [Fact]
    public async Task The_finished_state_of_the_player_is_shown_once()
    {
        Flush();
        Assert.Null(Assert.Single(_centre.Shown));

        await _player.PlayAsync(Song);
        Flush();

        Assert.Equal(2, _centre.Shown.Count);
        var shown = _centre.Shown[^1]!;
        Assert.Equal("Song", shown.Title);
        Assert.Equal(["A", "B"], shown.Artists);
        Assert.Equal("Album", shown.Album);
        Assert.Equal(120, shown.Duration);
        Assert.True(shown.IsPlaying);
    }

    [Fact]
    public async Task The_buttons_work_the_player_and_what_is_shown_follows()
    {
        await _player.PlayAsync(Song);
        Flush();

        Press(MediaCommand.Pause);
        Assert.Equal(PlaybackState.Paused, _engine.State);
        Assert.False(_centre.Shown[^1]!.IsPlaying);

        Press(MediaCommand.Toggle);
        Assert.Equal(PlaybackState.Playing, _engine.State);

        Press(MediaCommand.Seek, 500); // past the end
        Assert.Equal(TimeSpan.FromSeconds(120), _engine.Seeks[^1]);
        Assert.Equal(120, _centre.Shown[^1]!.Position);
    }

    private sealed class FakeCentre : IMediaCentre
    {
        public Action<MediaCommand, double>? Handler { get; private set; }

        public List<NowPlaying?> Shown { get; } = [];

        public void Listen(Action<MediaCommand, double> handler) => Handler = handler;

        public void Show(NowPlaying? song) => Shown.Add(song);
    }
}