using Shirabe.Client.Services;
using Shirabe.Client.ViewModels;

using Xunit;

namespace Shirabe.Tests;

public class CompactWindowsTests
{
    private readonly PlayerViewModel _player = new(new FakeAudioPlayer());
    private readonly AppSettings _settings = new() { MiniPlayerOnMinimize = true };
    private bool _mainShown = true;
    private int _broughtBack;

    private CompactWindows Create() => new(_player, _settings, () => _mainShown, () => _broughtBack++);

    [Fact]
    public void MinimizeOpensTheCompactPlayerOnlyWhenAskedFor()
    {
        var windows = Create();
        _settings.MiniPlayerOnMinimize = false;
        windows.MainMinimized();
        Assert.False(_player.IsMiniPlayerOpen);

        _settings.MiniPlayerOnMinimize = true;
        windows.MainMinimized();
        Assert.True(_player.IsMiniPlayerOpen);
    }

    [Fact]
    public void RestoringClosesOnlyWhatMinimizeOpened()
    {
        var windows = Create();
        windows.MainMinimized();
        windows.MainRestored();
        Assert.False(_player.IsMiniPlayerOpen);

        _player.IsMiniPlayerOpen = true; // by hand
        windows.MainMinimized();
        windows.MainRestored();
        Assert.True(_player.IsMiniPlayerOpen);
    }

    [Fact]
    public void ReopeningByHandForgetsThatMinimizeOpenedIt()
    {
        var windows = Create();
        windows.MainMinimized();
        _player.IsMiniPlayerOpen = false;
        _player.IsMiniPlayerOpen = true;
        windows.MainRestored();
        Assert.True(_player.IsMiniPlayerOpen);
    }

    [Fact]
    public void ClosingTheCompactPlayerBringsBackAMainWindowThatIsAway()
    {
        var windows = Create();
        _player.IsMiniPlayerOpen = true;
        windows.MiniClosedByUser();
        Assert.Equal(0, _broughtBack);

        _mainShown = false;
        _player.IsMiniPlayerOpen = true;
        windows.MiniClosedByUser();
        Assert.Equal(1, _broughtBack);
        Assert.False(windows.HasOpenWindow);
    }

    [Fact]
    public void ClosingLyricsBringsTheMainWindowBackOnlyWhenNothingElseIsShown()
    {
        var windows = Create();
        _mainShown = false;
        _player.IsMiniPlayerOpen = _player.IsDesktopLyricsOpen = true;
        windows.LyricsClosedByUser();
        Assert.Equal(0, _broughtBack);
        Assert.False(_player.IsDesktopLyricsOpen);

        _player.IsMiniPlayerOpen = false;
        _player.IsDesktopLyricsOpen = true;
        windows.LyricsClosedByUser();
        Assert.Equal(1, _broughtBack);
    }

    [Fact]
    public void AnArtistPressedBringsTheMainWindowForward()
    {
        Create();
        _player.ShowArtistCommand.Execute("Someone");
        Assert.Equal(1, _broughtBack);
    }

    [Fact]
    public void ExpandShowsTheMainWindowAndClosesTheCompactPlayer()
    {
        var windows = Create();
        _player.IsMiniPlayerOpen = true;
        windows.Expand();
        Assert.Equal(1, _broughtBack);
        Assert.False(_player.IsMiniPlayerOpen);
    }
}