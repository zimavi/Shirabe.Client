using System.Text.Json;

using Shirabe.Core.Library;
using Shirabe.Core.Playlists;
using Shirabe.Metadata;

using Xunit;

namespace Shirabe.Tests;

public class SmartPlaylistTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 29, 12, 0, 0, TimeSpan.FromHours(2));

    private static SmartSong Song(string title, int minutes = 3, string? artist = null, int plays = 0,
        DateTimeOffset? lastPlayed = null, int? year = null) =>
        new(new TrackSummary(Guid.NewGuid(), title, artist, null, TimeSpan.FromMinutes(minutes), "file:///a.mp3"),
            year, plays, lastPlayed);

    private static SmartRules Rules(params SmartRule[] rules) => new(true, [new SmartRuleGroup(true, rules)]);

    private static string[] Titles(SmartRules rules, SmartSong[] library, Guid[]? pinned = null,
        Guid[]? excluded = null, FieldDefinition[]? definitions = null) =>
    [
        .. SmartPlaylist.Songs(rules, library, definitions ?? [], pinned ?? [], (excluded ?? []).ToHashSet(), Now)
            .Select(s => s.Track.Title),
    ];

    [Fact]
    public void Groups_are_combined_by_the_top_switch()
    {
        SmartSong[] library = [Song("a", year: 1999), Song("b", plays: 5), Song("c", year: 1999, plays: 5)];
        var groups = new[]
        {
            new SmartRuleGroup(true, [new SmartRule(RuleField.Year, RuleOperator.Is, "1999")]),
            new SmartRuleGroup(true, [new SmartRule(RuleField.PlayCount, RuleOperator.More, "0")]),
        };

        Assert.Equal(["c"], Titles(new SmartRules(true, groups), library));
        Assert.Equal(["a", "b", "c"], Titles(new SmartRules(false, groups), library));
    }

    [Fact]
    public void Any_credited_artist_matches_and_is_not_means_none()
    {
        var both = Song("both", artist: "A feat. B");
        both = both with
        {
            Track = both.Track with { Artists = [new CreditedArtist("A", "artist"), new CreditedArtist("B", "featured")] },
        };
        SmartSong[] library = [both, Song("other", artist: "C")];

        Assert.Equal(["both"], Titles(Rules(new SmartRule(RuleField.Artist, RuleOperator.Is, "b")), library));
        Assert.Equal(["other"], Titles(Rules(new SmartRule(RuleField.Artist, RuleOperator.IsNot, "b")), library));
    }

    [Fact]
    public void A_never_played_song_was_not_played_in_the_last_days()
    {
        SmartSong[] library = [Song("never"), Song("old", lastPlayed: Now.AddDays(-31)), Song("new", lastPlayed: Now)];

        Assert.Equal(["never", "old"],
            Titles(Rules(new SmartRule(RuleField.LastPlayed, RuleOperator.NotInLast, "30")), library));
        Assert.Equal(["new"], Titles(Rules(new SmartRule(RuleField.LastPlayed, RuleOperator.InLast, "30")), library));
    }

    [Fact]
    public void A_time_limit_stops_before_the_song_that_would_pass_it_and_leaves_out_unknown_lengths()
    {
        var unknown = Song("0");
        unknown = unknown with { Track = unknown.Track with { Duration = null } };
        SmartSong[] library = [unknown, Song("a", 4), Song("b", 4), Song("c", 1)];

        Assert.Equal(["a"], Titles(Rules() with { MaxDuration = TimeSpan.FromMinutes(6) }, library));
    }

    [Fact]
    public void Pins_lead_count_towards_the_limit_and_are_never_cut()
    {
        SmartSong[] library = [Song("a"), Song("b"), Song("y"), Song("z") with { IsAvailable = false }];
        Guid[] pins = [library[3].Track.RecordingId, library[2].Track.RecordingId];

        Assert.Equal(["z", "y", "a"], Titles(Rules() with { MaxCount = 3 }, library, pins));
        Assert.Equal(["z", "y"], Titles(Rules() with { MaxCount = 1 }, library, pins));
        Assert.Equal(["y", "a", "b"], Titles(Rules(), library, pins, [library[3].Track.RecordingId]));
    }

    [Fact]
    public void Songs_without_the_sorted_value_come_last_in_both_directions()
    {
        SmartSong[] library = [Song("none"), Song("old", year: 1990), Song("new", year: 2000)];

        Assert.Equal(["old", "new", "none"], Titles(Rules() with { Sort = SmartSort.Year }, library));
        Assert.Equal(["new", "old", "none"],
            Titles(Rules() with { Sort = SmartSort.Year, Descending = true }, library));
    }

    [Fact]
    public void Custom_lists_can_be_tested_and_broken_rules_never_widen_to_the_whole_library()
    {
        var tagged = Song("tagged") with
        {
            Fields = new Dictionary<string, JsonElement>
            {
                ["local:mood"] = JsonSerializer.SerializeToElement(new[] { "calm", "dark" }),
            },
        };
        SmartSong[] library = [tagged, Song("plain")];
        var has = new SmartRule(RuleField.Custom, RuleOperator.Is, "Dark", Key: "local:mood");
        FieldDefinition[] definitions = [new("local:mood", FieldType.Text, true)];
        var gone = has with { Key = "local:gone" };

        Assert.Equal(["tagged"], Titles(Rules(has, gone), library, definitions: definitions));
        Assert.Empty(Titles(Rules(has), library));
        Assert.Equal(["plain"], Titles(Rules(gone), library, [library[1].Track.RecordingId]));
    }

    [Fact]
    public void Rules_survive_json_and_other_text_is_refused()
    {
        var rules = Rules(new SmartRule(RuleField.Year, RuleOperator.Between, "1990", "1999"))
            with
        { Sort = SmartSort.Random, MaxCount = 25, MaxDuration = TimeSpan.FromHours(1) };

        Assert.Equal(rules.ToJson(), SmartRules.FromJson(rules.ToJson()).ToJson());
        Assert.Throws<InvalidDataException>(() => SmartRules.FromJson("{}"));
        Assert.Throws<InvalidDataException>(() => SmartRules.FromJson(rules.ToJson().Replace("\"Version\":1", "\"Version\":2")));
    }
}