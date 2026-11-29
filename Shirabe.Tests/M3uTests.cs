using System.Text;

using Shirabe.Core.Playlists;

using Xunit;

namespace Shirabe.Tests;

public class M3uTests
{
    [Fact]
    public void A_plain_list_of_locations_is_a_playlist()
    {
        var playlist = M3u.Parse("a.mp3\r\n\r\n  b/c.flac  \nhttp://example.com/d.mp3\r");

        Assert.Null(playlist.Name);
        Assert.Equal(["a.mp3", "b/c.flac", "http://example.com/d.mp3"], playlist.Entries.Select(e => e.Location));
        Assert.All(playlist.Entries, e => Assert.Equal((null, null), (e.Title, e.Duration)));
    }

    [Fact]
    public void Extended_lines_give_the_name_titles_and_durations()
    {
        var playlist = M3u.Parse("""
            #EXTM3U
            #PLAYLIST: Road
            #EXTINF:215,Artist - One, Two
            one.mp3
            # a comment
            #EXTINF:-1 tvg-id="x",Stream
            #EXTVLCOPT:network-caching=1000
            two.mp3
            three.mp3
            """);

        Assert.Equal("Road", playlist.Name);
        Assert.Equal(
            [
                new M3uEntry("one.mp3", "Artist - One, Two", TimeSpan.FromSeconds(215)),
                new M3uEntry("two.mp3", "Stream"),
                new M3uEntry("three.mp3"),
            ],
            playlist.Entries);
    }

    [Fact]
    public void Text_is_read_as_utf8_with_or_without_a_mark_and_else_as_latin1()
    {
        Assert.Equal("Ірис.mp3", M3u.Decode(Encoding.UTF8.GetBytes("Ірис.mp3")));
        Assert.Equal("Ірис.mp3", M3u.Decode([.. Encoding.UTF8.Preamble, .. Encoding.UTF8.GetBytes("Ірис.mp3")]));
        Assert.Equal("Éclair.mp3", M3u.Decode(Encoding.Latin1.GetBytes("Éclair.mp3")));
    }

    [Fact]
    public void What_is_written_reads_back()
    {
        var written = new M3uPlaylist("Mix", [
            new M3uEntry("a b/Ірис.flac", "Artist - Ірис", TimeSpan.FromSeconds(61)),
            new M3uEntry("#1.mp3", "Two\nlines"),
        ]);

        var text = M3u.Write(written);
        var read = M3u.Parse(text);

        Assert.StartsWith("#EXTM3U\n#PLAYLIST:Mix\n#EXTINF:61,Artist - Ірис\n", text);
        Assert.Equal("Mix", read.Name);
        Assert.Equal(written.Entries[0], read.Entries[0]);
        Assert.Equal(new M3uEntry("./#1.mp3", "Two lines"), read.Entries[1]);
    }

    [Fact]
    public void The_description_stays_on_one_line_and_reads_back_with_its_line_breaks_and_backslashes()
    {
        var written = new M3uPlaylist("Mix", [new M3uEntry("a.mp3")], "One\r\nTwo \\n is not a break\\",
            "https://example.com/a.png");

        var text = M3u.Write(written);
        var read = M3u.Parse(text);

        Assert.Contains("\n#SHIRABE-DESCRIPTION:One\\nTwo \\\\n is not a break\\\\\n", text);
        Assert.Contains("\n#SHIRABE-COVER:https://example.com/a.png\n", text);
        Assert.Equal("One\nTwo \\n is not a break\\", read.Description);
        Assert.Equal("https://example.com/a.png", read.Cover);
        Assert.Single(read.Entries);
    }

    [Fact]
    public void A_backslash_written_by_hand_stays()
    {
        Assert.Equal(@"AC\DC\", M3u.Parse(@"#SHIRABE-DESCRIPTION:AC\DC\").Description);
    }

    [Fact]
    public void A_location_with_a_line_break_cannot_be_written()
    {
        Assert.Throws<ArgumentException>(() => M3u.Write(new M3uPlaylist(null, [new M3uEntry("a\nb.mp3")])));
    }
}