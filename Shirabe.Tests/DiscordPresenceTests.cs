using System.Text;
using System.Text.Json;

using DiscordRPC;

using Shirabe.Client.Services;

using Xunit;

namespace Shirabe.Tests;

public class DiscordPresenceTests
{
    private static readonly DateTime Now = new(2026, 11, 22, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void Card_shows_title_artist_album_and_a_progress_bar_from_the_position()
    {
        var presence = DiscordPresence.Build("Силуети", "СТРУКТУРА ЩАСТЯ", "Неонова мрія", "https://example.com/c.jpg",
            true, false, false,
            TimeSpan.FromSeconds(16), TimeSpan.FromSeconds(177), Now);

        Assert.Equal(ActivityType.Listening, presence.Type);
        Assert.Equal("Силуети", presence.Details);
        Assert.Equal("СТРУКТУРА ЩАСТЯ", presence.State);
        Assert.Equal("Неонова мрія", presence.Assets.LargeImageText);
        Assert.Equal("https://example.com/c.jpg", presence.Assets.LargeImageKey);
        Assert.Equal(Now.AddSeconds(-16), presence.Timestamps.Start);
        Assert.Equal(Now.AddSeconds(161), presence.Timestamps.End);
    }

    [Fact]
    public void Unknown_duration_has_no_end_and_no_cover_falls_back_to_the_main_image()
    {
        var presence = DiscordPresence.Build("Song", null, null, null, true, false, false, TimeSpan.Zero, TimeSpan.Zero,
            Now);

        Assert.Null(presence.Timestamps.End);
        Assert.Null(presence.State);
        Assert.Equal("main", presence.Assets.LargeImageKey);
        Assert.Null(presence.Assets.LargeImageText);
    }

    [Fact]
    public void An_image_address_too_long_for_discord_falls_back_to_the_main_image()
    {
        var presence = DiscordPresence.Build("Song", null, null, "https://example.com/" + new string('a', 300), true,
            false, false, TimeSpan.Zero, TimeSpan.Zero, Now);

        Assert.Equal("main", presence.Assets.LargeImageKey);
    }

    [Fact]
    public void A_room_takes_the_place_of_the_link_button()
    {
        var presence = DiscordPresence.Build("Song", null, null, null, true, false, false, TimeSpan.Zero, TimeSpan.Zero,
            Now, "https://example.com/story", "The story");

        DiscordPresence.Offer(presence, new DiscordRoom("party", "secret", 2, 5));

        Assert.Null(presence.Buttons);
        Assert.Equal("secret", presence.Secrets.JoinSecret);
        Assert.Equal(("party", 2, 5), (presence.Party.ID, presence.Party.Size, presence.Party.Max));
    }

    [Fact]
    public void Fields_discord_would_reject_are_fitted()
    {
        var presence = DiscordPresence.Build(new string('я', 200), null, "A", null, true, false, false, TimeSpan.Zero,
            TimeSpan.Zero, Now);

        Assert.True(Encoding.UTF8.GetByteCount(presence.Details) <= 128);
        Assert.True(presence.Assets.LargeImageText.Length >= 2);
    }

    [Fact]
    public void A_link_from_the_metadata_becomes_the_cards_button()
    {
        var presence = DiscordPresence.Build("Song", null, null, null, true, false, false, TimeSpan.Zero, TimeSpan.Zero,
            Now,
            "https://example.com/story", "The story");

        var button = Assert.Single(presence.Buttons);
        Assert.Equal(("The story", "https://example.com/story"), (button.Label, button.Url));
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("https://example.com/story", null)] // a link says nothing without its label
    [InlineData(null, "The story")]
    public void Without_a_whole_link_there_is_no_button(string? url, string? label)
    {
        var presence = DiscordPresence.Build("Song", null, null, null, true, false, false, TimeSpan.Zero, TimeSpan.Zero,
            Now, url, label);

        Assert.Null(presence.Buttons);
    }

    [Fact]
    public void A_label_is_fitted_and_an_address_discord_would_reject_is_left_out()
    {
        var long_label = DiscordPresence.Build("Song", null, null, null, true, false, false, TimeSpan.Zero,
            TimeSpan.Zero, Now,
            "https://example.com/story", new string('я', 40));
        var long_url = DiscordPresence.Build("Song", null, null, null, true, false, false, TimeSpan.Zero, TimeSpan.Zero,
            Now,
            "https://example.com/" + new string('a', 600), "The story");

        Assert.True(Encoding.UTF8.GetByteCount(Assert.Single(long_label.Buttons).Label) <= 31);
        Assert.Null(long_url.Buttons);
    }

    private const string Response = """
                                    {"results":[
                                      {"collectionName":"Discovery (Deluxe)","artistName":"Someone Else","artworkUrl100":"https://x/wrong/100x100bb.jpg"},
                                      {"collectionName":"Discovery - Single","artistName":"Daft Punk","artworkUrl100":"https://x/right/100x100bb.jpg"}]}
                                    """;

    [Fact]
    public void Cover_lookup_takes_the_first_result_matching_album_and_artist_at_512_px()
    {
        var json = JsonDocument.Parse(Response).RootElement;

        Assert.Equal("https://x/right/512x512bb.jpg", CoverLookup.PickCover(json, "Daft Punk", "Discovery"));
        Assert.Null(CoverLookup.PickCover(json, "Daft Punk", "Homework"));
    }
}