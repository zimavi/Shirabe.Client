using Avalonia;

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

    private int _hidden;

    private CompactWindows Create() => new(_player, _settings, () => _mainShown, () =>
    {
        _broughtBack++;
        _mainShown = true;
    }, () =>
    {
        _hidden++;
        _mainShown = false;
    });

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
    public void TheCompactPlayerTakesTheMainWindowsPlaceAndGivesItBack()
    {
        Create();
        _player.IsMiniPlayerOpen = true;
        Assert.Equal(1, _hidden);
        Assert.Equal(0, _broughtBack);

        _player.IsMiniPlayerOpen = false; // from the tray, the shortcut or its X alike
        Assert.Equal(1, _broughtBack);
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
    public void OnlyPlaybackShortcutsWorkInASmallWindow()
    {
        Assert.True(CompactWindows.IsPlaybackShortcut(ShortcutAction.PlayPause));
        Assert.True(CompactWindows.IsPlaybackShortcut(ShortcutAction.VolumeDown));
        Assert.False(CompactWindows.IsPlaybackShortcut(ShortcutAction.Songs));
        Assert.False(CompactWindows.IsPlaybackShortcut(ShortcutAction.Immersive));
    }

    [Fact]
    public void APositionOnNoScreenIsNotUsed()
    {
        PixelRect[] screens = [new(0, 0, 1920, 1040)];
        Assert.True(CompactWindows.IsOnScreen(new PixelPoint(1500, 900), screens));
        Assert.True(CompactWindows.IsOnScreen(new PixelPoint(-50, 0), screens)); // partly off, still draggable
        Assert.False(CompactWindows.IsOnScreen(new PixelPoint(2500, 100), screens)); // the second monitor is gone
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