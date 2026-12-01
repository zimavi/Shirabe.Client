using Shirabe.Client.ViewModels;
using Shirabe.Core.Library;

using Xunit;

namespace Shirabe.Tests;

public class PlaylistActionsTests
{
    private readonly FakePlaylistStore _store = new();
    private readonly NotificationCenter _notifications = new();
    private readonly PlaylistActions _actions;
    private int _added;
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public PlaylistActionsTests()
    {
        SynchronizationContext.SetSynchronizationContext(null); // run UI-thread hops inline
        _actions = new PlaylistActions(_store, _notifications);
        _actions.Added += (_, _) => _added++;
    }

    [Fact]
    public async Task The_playlists_to_offer_follow_the_store()
    {
        Assert.Empty(_actions.Playlists);

        var id = await _store.CreateAsync("Mix", cancellationToken: Ct);
        Assert.Equal(["Mix"], _actions.Playlists.Select(p => p.Name));

        await _store.DeleteAsync(id, Ct);
        Assert.Empty(_actions.Playlists);
    }

    [Fact]
    public async Task Adding_new_songs_asks_nothing()
    {
        _store.Add("Mix", Song("One"));

        await Add(Song("Two"), Song("Three"));

        Assert.Equal(["One", "Two", "Three"], await Titles());
        Assert.Empty(_notifications.Items);
        Assert.Equal(1, _added);
    }

    [Fact]
    public async Task A_song_already_there_is_added_only_after_a_yes()
    {
        var one = Song("One");
        _store.Add("Mix", one);

        await Add(one);

        Assert.Equal(["One"], await Titles());
        Assert.Equal(0, _added);
        var question = Assert.Single(_notifications.Items);
        Assert.Equal("Mix", question.Title);
        Assert.True(question.HasAction);

        await question.Action!.ExecuteAsync(null);

        Assert.Equal(["One", "One"], await Titles());
        Assert.Empty(_notifications.Items);
        Assert.Equal(1, _added);
    }

    [Fact]
    public async Task Of_several_songs_the_new_ones_are_added_at_once_and_the_rest_asked_about()
    {
        var one = Song("One");
        var two = Song("Two");
        _store.Add("Mix", one);
        _store.Songs[two.RecordingId] = two;

        await Add(one, two);

        Assert.Equal(["One", "Two"], await Titles());
        await Assert.Single(_notifications.Items).Action!.ExecuteAsync(null);
        Assert.Equal(["One", "Two", "One"], await Titles());
    }

    [Fact]
    public async Task Dismissing_the_question_adds_nothing()
    {
        var one = Song("One");
        _store.Add("Mix", one);
        await Add(one);

        Assert.Single(_notifications.Items).DismissCommand.Execute(null);

        Assert.Equal(["One"], await Titles());
    }

    [Fact]
    public async Task A_failed_add_says_why()
    {
        _store.Add("Mix");
        await _store.CreateAsync("Other", cancellationToken: Ct); // loads the list
        var addition = new PlaylistAddition(_actions.Playlists[0], [Song("One")]);
        _store.Failure = new IOException("disk full");

        await _actions.AddCommand.ExecuteAsync(addition);

        Assert.Contains("disk full", Assert.Single(_notifications.Items).Message);
        Assert.Equal(0, _added);
    }

    [Fact]
    public async Task A_new_playlist_holds_the_chosen_songs()
    {
        var one = Song("One");
        _store.Songs[one.RecordingId] = one;
        PlaylistEditorViewModel? editor = null;
        _actions.EditorRequested += (_, e) => editor = e;

        _actions.NewCommand.Execute(new[] { one, one });
        editor!.Name = "Fresh";
        await editor.SaveCommand.ExecuteAsync(null);

        Assert.Equal("Fresh", Assert.Single(_actions.Playlists).Name);
        Assert.Equal(["One", "One"], await Titles());
        Assert.Equal(1, _added);
    }

    private async Task Add(params TrackSummary[] tracks)
    {
        foreach (var track in tracks) _store.Songs[track.RecordingId] = track;
        // The list is loaded when the store says it changed; Add() of the fake says nothing.
        var playlists = await _store.GetPlaylistsAsync(Ct);
        await _actions.AddCommand.ExecuteAsync(new PlaylistAddition(Assert.Single(playlists), tracks));
    }

    private async Task<IEnumerable<string>> Titles()
    {
        var playlist = Assert.Single(await _store.GetPlaylistsAsync(Ct));
        return (await _store.GetPlaylistAsync(playlist.Id, Ct))!.Entries.Select(e => e.Track.Title);
    }

    private static TrackSummary Song(string title) =>
        new(Guid.NewGuid(), title, null, null, null, $"file:///{title}.flac");
}