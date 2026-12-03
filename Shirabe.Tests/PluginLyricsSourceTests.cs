using Shirabe.Client.Plugins;
using Shirabe.Core.Library;
using Shirabe.Core.Lyrics;
using Shirabe.Plugins;

using Xunit;

namespace Shirabe.Tests;

public sealed class PluginLyricsSourceTests : PluginHostTestBase
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static TrackSummary Track() => new(Guid.NewGuid(), "Song", "Artist", "Album", null, "file:///music/song.flac");

    [Fact]
    public async Task A_running_plugin_with_the_permission_supplies_lyrics_and_is_named()
    {
        var manager = await InstalledAndRunning();

        var lyrics = await new PluginLyricsSource(manager).FindAsync(Track(), Ct);

        Assert.NotNull(lyrics);
        Assert.StartsWith("Song|", lyrics.Lines[0].Text); // the plugin's text, read as plain lyrics
        Assert.Equal("from Test plugin", lyrics.Source);
        Assert.False(lyrics.IsSynced);
    }

    [Fact]
    public async Task Without_the_permission_the_plugin_is_not_asked()
    {
        var manager = await InstalledAndRunning();
        manager.SetPermission(Id, PluginPermissions.LyricsProvide, false);

        Assert.Null(await new PluginLyricsSource(manager).FindAsync(Track(), Ct));
    }

    [Fact]
    public async Task A_plugin_that_throws_has_no_lyrics_and_nothing_escapes()
    {
        var manager = await InstalledAndRunning();
        Behave("lyrics-throw");

        Assert.Null(await new PluginLyricsSource(manager).FindAsync(Track(), Ct));
    }

    [Fact]
    public async Task No_plugin_means_no_lyrics()
    {
        Assert.Null(await new PluginLyricsSource(NewManager()).FindAsync(Track(), Ct));
    }
}

public sealed class FirstLyricsSourceTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static TrackSummary Track() => new(Guid.NewGuid(), "Song", null, null, null, "file:///music/song.flac");

    private sealed class Fixed(SongLyrics? lyrics) : ILyricsSource
    {
        public int Asked { get; private set; }

        public Task<SongLyrics?> FindAsync(TrackSummary track, CancellationToken cancellationToken = default)
        {
            Asked++;
            return Task.FromResult(lyrics);
        }
    }

    [Fact]
    public async Task The_first_source_with_lyrics_wins_and_later_ones_are_not_asked()
    {
        var local = new Fixed(null);
        var first = new Fixed(SongLyrics.FromText("one", "first"));
        var last = new Fixed(SongLyrics.FromText("two", "last"));

        var lyrics = await new FirstLyricsSource([local, first, last]).FindAsync(Track(), Ct);

        Assert.Equal("first", lyrics!.Source);
        Assert.Equal(0, last.Asked);
    }

    [Fact]
    public async Task Without_any_lyrics_the_answer_is_none()
    {
        Assert.Null(await new FirstLyricsSource([new Fixed(null), new Fixed(null)]).FindAsync(Track(), Ct));
        Assert.Null(await new FirstLyricsSource([]).FindAsync(Track(), Ct));
    }

    [Fact]
    public void The_content_decides_between_timed_and_plain_and_ttml()
    {
        Assert.True(SongLyrics.FromText("[00:01.00]hello\n[00:02.00]world", "x")!.IsSynced);
        Assert.False(SongLyrics.FromText("just words", "x")!.IsSynced);
        Assert.NotNull(SongLyrics.FromText("<tt xmlns=\"http://www.w3.org/ns/ttml\"><body><div><p begin=\"1s\" end=\"2s\">hi</p></div></body></tt>", "x"));
        Assert.Null(SongLyrics.FromText("<tt><broken", "x"));
        Assert.Null(SongLyrics.FromText("", "x"));
    }
}