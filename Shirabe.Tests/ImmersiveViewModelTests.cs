using Shirabe.Client.Immersive;
using Shirabe.Client.Services;
using Shirabe.Client.ViewModels;
using Shirabe.Core.Library;
using Shirabe.Metadata;

using Xunit;

namespace Shirabe.Tests;

public class ImmersiveViewModelTests
{
    private readonly PlayerViewModel _player;
    private readonly MainViewModel _shell;
    private readonly ImmersiveViewModel _immersive;

    public ImmersiveViewModelTests()
    {
        SynchronizationContext.SetSynchronizationContext(null); // run UI-thread hops inline
        _player = new PlayerViewModel(new FakeAudioPlayer());
        _shell = new MainViewModel(_player, null, null);
        _immersive = _shell.Immersive!;
    }

    private static TrackSummary Song(string title) =>
        new(Guid.NewGuid(), title, "Someone", "An album", null,
            new Uri(Path.Combine(Path.GetTempPath(), title + ".mp3")).AbsoluteUri, title + ".png");

    [Fact]
    public async Task It_opens_only_once_there_is_a_song()
    {
        Assert.False(_immersive.ToggleCommand.CanExecute(null));
        Assert.True(_shell.Run(ShortcutAction.Immersive));
        Assert.False(_immersive.IsOpen);

        await _player.PlayAsync(Song("A"));
        _shell.Run(ShortcutAction.Immersive);
        Assert.True(_immersive.IsOpen);

        _shell.Run(ShortcutAction.Immersive);
        Assert.False(_immersive.IsOpen);
    }

    [Fact]
    public async Task What_it_shows_follows_the_song()
    {
        await _player.PlayAsync(Song("A"));
        await _player.PlayAsync(Song("B") with { Artists = [new CreditedArtist("Someone", "main")] });

        var shown = _immersive.Presentation;
        Assert.Equal(("B", "An album", "B.png"), (shown.Title, shown.Album, shown.ArtworkPath));
        Assert.True(shown.HasArtists);
    }

    [Fact]
    public async Task Escape_leaves_it_before_it_closes_the_panel_underneath()
    {
        await _player.PlayAsync(Song("A"));
        _player.IsQueueOpen = true;
        _shell.Run(ShortcutAction.Immersive);

        Assert.True(_shell.GoBack());
        Assert.False(_immersive.IsOpen);
        Assert.True(_player.IsQueueOpen);

        Assert.True(_shell.GoBack());
        Assert.False(_player.IsQueueOpen);
    }

    [Fact]
    public async Task Panel_keys_do_nothing_under_it_and_page_keys_leave_it()
    {
        await _player.PlayAsync(Song("A"));
        _shell.Run(ShortcutAction.Immersive);

        Assert.True(_shell.Run(ShortcutAction.Queue));
        Assert.True(_shell.Run(ShortcutAction.Lyrics));
        Assert.False(_player.IsQueueOpen);
        Assert.False(_player.IsLyricsOpen);
        Assert.True(_immersive.IsOpen);

        _shell.Run(ShortcutAction.Settings);
        Assert.False(_immersive.IsOpen);
        Assert.True(_shell.IsSettingsSelected);
    }

    [Fact]
    public async Task The_full_screen_key_belongs_to_it_alone()
    {
        await _player.PlayAsync(Song("A"));
        Assert.False(_shell.Run(ShortcutAction.FullScreen));
        Assert.False(_immersive.IsFullScreen);

        _shell.Run(ShortcutAction.Immersive);
        Assert.True(_shell.Run(ShortcutAction.FullScreen));
        Assert.True(_immersive.IsFullScreen);
    }
}