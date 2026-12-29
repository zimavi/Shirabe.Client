using System.Globalization;

using Avalonia.Media;

using Shirabe.Client.Converters;
using Shirabe.Client.Services;
using Shirabe.Client.ViewModels;
using Shirabe.Core.Library;
using Shirabe.Core.Lyrics;
using Shirabe.Core.Playback;

using Xunit;

namespace Shirabe.Tests;

public class LyricsViewModelTests
{
    private readonly FakeAudioPlayer _audio = new();
    private readonly PlayerViewModel _player;
    private readonly FakeLyrics _source = new();
    private readonly LyricsViewModel _lyrics;
    private readonly AppSettings _settings = new();

    public LyricsViewModelTests()
    {
        SynchronizationContext.SetSynchronizationContext(null);
        _player = new PlayerViewModel(_audio);
        _lyrics = new LyricsViewModel(_player, _source, _settings);
    }

    private sealed class FakeLyrics : ILyricsSource
    {
        public List<string> Asked { get; } = [];

        public Dictionary<string, TaskCompletionSource<SongLyrics?>> Answers { get; } = [];

        public Task<SongLyrics?> FindAsync(TrackSummary track, CancellationToken cancellationToken = default)
        {
            var mediaUri = track.MediaUri;
            Asked.Add(mediaUri);
            if (!Answers.TryGetValue(mediaUri, out var answer)) Answers[mediaUri] = answer = new();
            return answer.Task;
        }

        public void Answer(TrackSummary track, SongLyrics? lyrics)
        {
            if (!Answers.TryGetValue(track.MediaUri, out var answer)) Answers[track.MediaUri] = answer = new();
            answer.SetResult(lyrics);
        }
    }

    private static TrackSummary Song(string title) =>
        new(Guid.NewGuid(), title, "Artist", null, null,
            new Uri(Path.Combine(Path.GetTempPath(), title + ".mp3")).AbsoluteUri);

    private static SongLyrics Timed(params (double Seconds, string Text)[] lines) =>
        SongLyrics.Of([.. lines.Select(l => new LyricLine(TimeSpan.FromSeconds(l.Seconds), null, l.Text))],
            "beside the song: a.lrc")!;

    private static SongLyrics Plain(params string[] lines) =>
        SongLyrics.Of([.. lines.Select(l => new LyricLine(null, null, l))], "in the file's tags")!;

    private static async Task Settle() => await Task.Yield();

    // While a song plays the view calls Tick on every frame, which reads the engine's clock.
    private void At(double seconds)
    {
        _audio.Position = TimeSpan.FromSeconds(seconds);
        _lyrics.Tick();
    }

    [Fact]
    public async Task The_neighbourhood_is_the_current_line_between_the_lines_with_words_around_it()
    {
        var song = Song("A");
        _lyrics.IsActive = true;
        await _player.PlayAsync(song);
        _source.Answer(song, Timed((5, "one"), (10, "two"), (15, ""), (20, "three")));
        await Settle();

        string Shown() => _lyrics.Neighbourhood is { } n
            ? $"{n.Previous?.Text}|{string.Join("+", n.Current.Select(l => l.IsPause ? "..." : l.Text))}|{n.Next?.Text}"
            : "";

        At(1);
        Assert.Equal("||one", Shown()); // before the first line only what comes
        At(6);
        Assert.Equal("|one|two", Shown());
        At(11);
        Assert.Equal("one|two|three", Shown());
        At(16);
        Assert.Equal("two|...|three", Shown()); // a break
        At(25);
        Assert.Equal("two|three|", Shown());
        At(6); // a seek back
        Assert.Equal("|one|two", Shown());
    }

    [Fact]
    public async Task Lyrics_without_times_have_no_neighbourhood()
    {
        var song = Song("A");
        _lyrics.IsActive = true;
        await _player.PlayAsync(song);
        _source.Answer(song, Plain("alpha", "beta"));
        await Settle();

        Assert.Null(_lyrics.Neighbourhood);
    }

    [Fact]
    public async Task Nothing_is_looked_up_while_the_panel_is_closed_and_opening_it_looks_up_the_song_that_is_loaded()
    {
        var a = Song("A");
        await _player.PlayAsync(a);
        Assert.Empty(_source.Asked);

        _lyrics.IsActive = true;
        _source.Answer(a, Timed((1, "one")));
        await Settle();

        Assert.Equal([a.MediaUri], _source.Asked);
        Assert.Equal(["one"], _lyrics.Lines.Select(l => l.Text));
        Assert.Equal("Lyrics beside the song: a.lrc", _lyrics.SourceText);
        Assert.True(_lyrics.HasLyrics);
    }

    [Fact]
    public async Task While_open_a_new_song_is_looked_up_and_a_late_answer_for_the_old_one_is_dropped()
    {
        var a = Song("A");
        var b = Song("B");
        _lyrics.IsActive = true;
        await _player.PlayAsync(a); // asks for A, no answer yet
        await _player.PlayAsync(b); // asks for B

        _source.Answer(b, Timed((1, "B line")));
        await Settle();
        _source.Answer(a, Timed((1, "A line"))); // arrives late
        await Settle();

        Assert.Equal(["B line"], _lyrics.Lines.Select(l => l.Text));
    }

    [Fact]
    public async Task A_slow_search_takes_the_lyrics_of_the_last_song_down_without_saying_there_are_none()
    {
        var a = Song("A");
        var b = Song("B");
        _lyrics.IsActive = true;
        await _player.PlayAsync(a);
        _source.Answer(a, Timed((1, "A line")));
        await Settle();
        Assert.Equal(["A line"], _lyrics.Lines.Select(l => l.Text));

        await _player.PlayAsync(b); // B's answer is slow
        await Task.Delay(500, TestContext.Current.CancellationToken);

        Assert.Empty(_lyrics.Lines);
        Assert.False(_lyrics.IsMissing);
        Assert.Null(_lyrics.SourceText);

        _source.Answer(b, Timed((1, "B line")));
        await Settle();
        Assert.Equal(["B line"], _lyrics.Lines.Select(l => l.Text));
    }

    [Fact]
    public async Task The_current_line_follows_the_position_including_after_a_seek_back()
    {
        var a = Song("A");
        await _player.PlayAsync(a);
        _lyrics.IsActive = true;
        _source.Answer(a, Timed((5, "one"), (10, "two"), (20, "three")));
        await Settle();
        Assert.Equal(-1, _lyrics.CurrentIndex); // before the first line

        At(12);
        Assert.Equal(1, _lyrics.CurrentIndex);
        Assert.Equal([false, true, false], _lyrics.Lines.Select(l => l.IsCurrent));

        At(25);
        Assert.Equal([false, false, true], _lyrics.Lines.Select(l => l.IsCurrent));

        At(6); // seek back
        Assert.Equal(0, _lyrics.CurrentIndex);
        Assert.Equal([true, false, false], _lyrics.Lines.Select(l => l.IsCurrent));

        At(0);
        Assert.Equal(-1, _lyrics.CurrentIndex);
        Assert.All(_lyrics.Lines, l => Assert.False(l.IsCurrent));
    }

    private static SongLyrics Worded() => SongLyrics.Of(
    [
        new LyricLine(TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(6), "one two three",
        [
            new LyricWord(TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(3), "one", true),
            new LyricWord(TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(4), "two", true),
            new LyricWord(TimeSpan.FromSeconds(4), TimeSpan.FromSeconds(6), "three"),
        ]),
        new LyricLine(TimeSpan.FromSeconds(10), null, "next"),
    ], "beside the song: a.ttml")!;

    [Fact]
    public async Task Words_light_up_as_they_start_in_the_current_line_and_reset_when_it_is_left()
    {
        var a = Song("A");
        await _player.PlayAsync(a);
        _lyrics.IsActive = true;
        _source.Answer(a, Worded());
        await Settle();
        var words = _lyrics.Lines[0].Words;
        Assert.True(_lyrics.Lines[0].HasWords);
        Assert.True(_lyrics.Lines[1].HasNoWords);

        At(1);
        Assert.All(words, w => Assert.False(w.IsSung));

        At(3.5);
        Assert.Equal([true, true, false], words.Select(w => w.IsSung));

        At(5);
        Assert.Equal([true, true, true], words.Select(w => w.IsSung));

        At(3.2); // seek back inside the line
        Assert.Equal([true, true, false], words.Select(w => w.IsSung));

        At(11); // the next line is current: this one starts over
        Assert.All(words, w => Assert.False(w.IsSung));
    }

    [Fact]
    public async Task A_word_fills_in_over_its_own_length_and_starts_over_when_the_line_is_left()
    {
        var a = Song("A");
        await _player.PlayAsync(a);
        _lyrics.IsActive = true;
        _source.Answer(a, Worded());
        await Settle();
        var words = _lyrics.Lines[0].Words;

        At(1.9);
        Assert.Equal([0, 0, 0], words.Select(w => w.Progress)); // the line has not started

        At(2.5); // "one" 2-3 s halfway
        Assert.Equal([0.5, 0, 0], words.Select(w => w.Progress));
        // the bright copy is drawn from the start of the word, the dim copy until it is complete
        Assert.Equal([true, false, false], words.Select(w => w.HasStarted));
        Assert.Equal([false, false, false], words.Select(w => w.IsComplete));

        At(3.5); // "two" 3-4 s halfway, "one" done
        Assert.Equal([1, 0.5, 0], words.Select(w => w.Progress));
        Assert.Equal([true, false, false], words.Select(w => w.IsComplete));

        At(5); // "three" 4-6 s halfway
        Assert.Equal([1, 1, 0.5], words.Select(w => w.Progress));

        At(2.25); // a seek back: later words empty again
        Assert.Equal([0.25, 0, 0], words.Select(w => w.Progress));

        At(11); // the next line is current
        Assert.Equal([0, 0, 0], words.Select(w => w.Progress));
    }

    [Fact]
    public void A_word_with_no_length_is_either_empty_or_full()
    {
        var word = new LyricWordViewModel(new LyricWord(TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(3), "blip"));

        word.Update(TimeSpan.FromSeconds(2.9));
        Assert.Equal(0, word.Progress);

        word.Update(TimeSpan.FromSeconds(3));
        Assert.Equal(1, word.Progress);
    }

    [Fact]
    public async Task A_background_vocal_lights_up_by_its_own_word_times_inside_the_current_line()
    {
        var a = Song("A");
        await _player.PlayAsync(a);
        _lyrics.IsActive = true;
        _source.Answer(a, SongLyrics.Of(
        [
            new LyricLine(TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(8), "lead (ooh aah)",
                [new LyricWord(TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(3), "lead")], "(ooh aah)",
                [
                    new LyricWord(TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(6), "(ooh", true),
                    new LyricWord(TimeSpan.FromSeconds(6), TimeSpan.FromSeconds(7), "aah)")
                ]),
        ], "x"));
        await Settle();
        var line = _lyrics.Lines[0];
        Assert.True(line.HasBackgroundWords);
        Assert.False(line.HasBackgroundText);

        At(5.5);
        Assert.Equal([true, false], line.BackgroundWords.Select(w => w.IsSung));

        At(6.5);
        Assert.Equal([true, true], line.BackgroundWords.Select(w => w.IsSung));

        At(0.5); // before the line: starts over
        Assert.All(line.BackgroundWords, w => Assert.False(w.IsSung));
    }

    [Fact]
    public async Task A_background_vocal_without_word_times_is_shown_as_text()
    {
        var a = Song("A");
        await _player.PlayAsync(a);
        _lyrics.IsActive = true;
        _source.Answer(a,
            SongLyrics.Of([new LyricLine(TimeSpan.FromSeconds(1), null, "lead (ooh)", null, "(ooh)")], "x"));
        await Settle();

        Assert.True(_lyrics.Lines[0].HasBackgroundText);
        Assert.False(_lyrics.Lines[0].HasBackgroundWords);
    }

    [Fact]
    public async Task A_timed_line_with_no_text_is_a_pause_marker_but_a_stanza_break_in_plain_lyrics_is_not()
    {
        var a = Song("A");
        await _player.PlayAsync(a);
        _lyrics.IsActive = true;
        _source.Answer(a, SongLyrics.Of(
        [
            new LyricLine(TimeSpan.Zero, TimeSpan.FromSeconds(9), ""),
            new LyricLine(TimeSpan.FromSeconds(9), null, "first line", null, null, null, LyricVoice.Second),
            new LyricLine(TimeSpan.FromSeconds(12), null, "together", null, null, null, LyricVoice.Group)
        ], "x"));
        await Settle();

        Assert.True(_lyrics.Lines[0].IsPause);
        Assert.False(_lyrics.Lines[0].ShowsText);
        Assert.True(_lyrics.Lines[1].ShowsText);
        Assert.False(_lyrics.Lines[0].IsSecondVoice);
        Assert.True(_lyrics.Lines[1].IsSecondVoice);
        Assert.False(_lyrics.Lines[1].IsGroupVoice);
        Assert.True(_lyrics.Lines[2].IsGroupVoice);
        Assert.False(_lyrics.Lines[2].IsSecondVoice);
        At(1);
        Assert.Equal(0, _lyrics.CurrentIndex); // the pause is the current line during the break

        var stanzaBreak = new LyricLineViewModel(new LyricLine(null, null, ""));
        Assert.False(stanzaBreak.IsPause);
    }

    [Fact]
    public async Task The_dots_of_a_pause_fill_in_over_its_length_and_start_over_when_it_is_left()
    {
        var a = Song("A");
        await _player.PlayAsync(a);
        _lyrics.IsActive = true;
        // The break has no end of its own (like an empty line in LRC): it lasts until the next line.
        _source.Answer(a, SongLyrics.Of(
            [new LyricLine(TimeSpan.FromSeconds(10), null, ""), new LyricLine(TimeSpan.FromSeconds(20), null, "next")],
            "x"));
        await Settle();
        var pause = _lyrics.Lines[0];

        At(10);
        Assert.Equal(0, pause.PauseProgress);
        Assert.Equal([0.35, 0.35, 0.35], [pause.Dot1, pause.Dot2, pause.Dot3], new DotComparer());

        At(15); // halfway: the first dot is full, the second half way, the third not started
        Assert.Equal(0.5, pause.PauseProgress, precision: 3);
        Assert.Equal([1.0, 0.675, 0.35], [pause.Dot1, pause.Dot2, pause.Dot3], new DotComparer());

        At(19.99);
        Assert.Equal([1.0, 1.0, 1.0], [pause.Dot1, pause.Dot2, pause.Dot3], new DotComparer(0.01));

        At(21); // the next line is current: the dots start over
        Assert.Equal(0, pause.PauseProgress);

        At(12); // a seek back into the break
        Assert.Equal(0.2, pause.PauseProgress, precision: 3);
    }

    private sealed class DotComparer(double tolerance = 0.001) : IEqualityComparer<double>
    {
        public bool Equals(double x, double y) => Math.Abs(x - y) <= tolerance;

        public int GetHashCode(double value) => 0;
    }

    [Fact]
    public async Task A_line_can_start_and_end_a_section_the_end_being_where_the_next_line_starts()
    {
        var store = new FakeSectionStore();
        _player.SectionStore = store;
        var a = Song("A");
        await _player.PlayAsync(a);
        _lyrics.IsActive = true;
        _source.Answer(a, Timed((5, "one"), (10, "two"), (20, "three"), (30, "four")));
        await Settle();

        await _lyrics.StartSectionAtLineCommand.ExecuteAsync(_lyrics.Lines[1]);
        await _lyrics.EndSectionAtLineCommand.ExecuteAsync(_lyrics.Lines[2]);

        Assert.Equal(new PlaybackSection(TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(30)), _player.Section);
        Assert.Equal(_player.Section, store.Sections[a.RecordingId]);
    }

    [Fact]
    public async Task A_line_followed_by_a_break_ends_the_section_where_the_break_starts()
    {
        _player.SectionStore = new FakeSectionStore();
        var a = Song("A");
        await _player.PlayAsync(a);
        _lyrics.IsActive = true;
        _source.Answer(a, SongLyrics.Of(
        [
            new LyricLine(TimeSpan.FromSeconds(5), null, "one"), new LyricLine(TimeSpan.FromSeconds(20), null, ""),
            new LyricLine(TimeSpan.FromSeconds(40), null, "three")
        ], "x"));
        await Settle();

        await _lyrics.EndSectionAtLineCommand.ExecuteAsync(_lyrics.Lines[0]);

        Assert.Equal(TimeSpan.FromSeconds(20), _player.Section?.End);
    }

    [Fact]
    public async Task The_last_line_ends_a_section_at_the_end_of_the_song()
    {
        _player.SectionStore = new FakeSectionStore();
        var a = Song("A");
        await _player.PlayAsync(a); // the fake player's songs are 120 s long
        _lyrics.IsActive = true;
        _source.Answer(a, Timed((5, "one"), (10, "two")));
        await Settle();

        await _lyrics.EndSectionAtLineCommand.ExecuteAsync(_lyrics.Lines[1]);

        Assert.Equal(new PlaybackSection(TimeSpan.Zero, TimeSpan.FromSeconds(120)), _player.Section);
    }

    [Fact]
    public async Task A_line_that_makes_no_section_says_so_in_the_player_bar_and_changes_nothing()
    {
        _player.SectionStore = new FakeSectionStore();
        var a = Song("A");
        await _player.PlayAsync(a);
        _lyrics.IsActive = true;
        _source.Answer(a, Timed((5, "one"), (10, "two"), (20, "three")));
        await Settle();
        await _player.SetSectionAsync(TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(10));
        _player.ErrorMessage = null;

        await _lyrics.StartSectionAtLineCommand.ExecuteAsync(_lyrics.Lines[2]); // after the end

        Assert.Equal(new PlaybackSection(TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(10)), _player.Section);
        Assert.NotNull(_player.ErrorMessage);
    }

    [Fact]
    public async Task Plain_lyrics_gaps_and_songs_outside_the_library_cannot_mark_a_section()
    {
        _player.SectionStore = new FakeSectionStore();
        var a = Song("A");
        await _player.PlayAsync(a);
        _lyrics.IsActive = true;
        _source.Answer(a, SongLyrics.Of(
        [
            new LyricLine(TimeSpan.FromSeconds(5), null, "one"), new LyricLine(TimeSpan.FromSeconds(10), null, ""),
            new LyricLine(TimeSpan.FromSeconds(20), null, "three")
        ], "x"));
        await Settle();

        await _lyrics.StartSectionAtLineCommand.ExecuteAsync(_lyrics.Lines[1]); // a gap
        await _lyrics.StartSectionAtLineCommand.ExecuteAsync(null);
        Assert.Null(_player.Section);

        await _player.PlayAsync(Song("B") with { Artist = PlayerViewModel.DroppedFileArtist });
        Assert.False(_lyrics.CanMarkSection);
    }

    [Fact]
    public async Task Plain_lyrics_have_no_times_to_mark_a_section_by()
    {
        _player.SectionStore = new FakeSectionStore();
        var a = Song("A");
        await _player.PlayAsync(a);
        _lyrics.IsActive = true;
        _source.Answer(a, Plain("one", "two"));
        await Settle();

        await _lyrics.StartSectionAtLineCommand.ExecuteAsync(_lyrics.Lines[0]);

        Assert.False(_lyrics.CanMarkSection);
        Assert.Null(_player.Section);
    }

    [Fact]
    public async Task Clicking_a_timed_line_moves_playback_to_its_start_but_plain_lines_and_gaps_do_nothing()
    {
        var a = Song("A");
        await _player.PlayAsync(a);
        _lyrics.IsActive = true;
        _source.Answer(a, SongLyrics.Of(
        [
            new LyricLine(TimeSpan.FromSeconds(5), null, "one"), new LyricLine(TimeSpan.FromSeconds(10), null, ""),
            new LyricLine(TimeSpan.FromSeconds(20), null, "three")
        ], "x"));
        await Settle();

        _lyrics.SeekToLineCommand.Execute(_lyrics.Lines[2]);
        Assert.Equal(20, _player.PositionSeconds);
        Assert.Equal(TimeSpan.FromSeconds(20), _audio.Seeks[^1]); // the engine really moved

        _lyrics.SeekToLineCommand.Execute(_lyrics.Lines[1]); // a pause between lines
        Assert.Equal(20, _player.PositionSeconds);

        _lyrics.SeekToLineCommand.Execute(null);
        Assert.Equal(20, _player.PositionSeconds);
    }

    [Fact]
    public async Task Clicking_a_plain_line_does_nothing()
    {
        var a = Song("A");
        await _player.PlayAsync(a);
        _lyrics.IsActive = true;
        _source.Answer(a, Plain("words", "more"));
        await Settle();
        _player.PositionSeconds = 7;

        _lyrics.SeekToLineCommand.Execute(_lyrics.Lines[1]);

        Assert.Equal(7, _player.PositionSeconds);
    }

    [Fact]
    public async Task Frames_are_needed_only_for_timed_lyrics_of_a_song_that_is_playing_with_the_panel_open()
    {
        var a = Song("A");
        await _player.PlayAsync(a);
        Assert.False(_lyrics.NeedsFrames); // panel closed

        _lyrics.IsActive = true;
        _source.Answer(a, Timed((1, "one")));
        await Settle();
        Assert.True(_lyrics.NeedsFrames);

        _audio.Pause();
        Assert.False(_lyrics.NeedsFrames);

        _audio.Play();
        _lyrics.IsActive = false;
        Assert.False(_lyrics.NeedsFrames);
    }

    [Fact]
    public async Task Paused_a_seek_still_moves_the_current_line_through_the_position_the_slider_reports()
    {
        var a = Song("A");
        await _player.PlayAsync(a);
        _audio.Pause();
        _lyrics.IsActive = true;
        _source.Answer(a, Timed((5, "one"), (10, "two")));
        await Settle();

        _player.PositionSeconds = 12;

        Assert.Equal(1, _lyrics.CurrentIndex);
    }

    [Fact]
    public async Task
        While_playing_the_engine_clock_decides_and_a_stale_copy_of_the_position_cannot_move_the_line_back()
    {
        var a = Song("A");
        await _player.PlayAsync(a);
        _lyrics.IsActive = true;
        _source.Answer(a, Timed((5, "one"), (10, "two")));
        await Settle();
        At(10.02);
        Assert.Equal(1, _lyrics.CurrentIndex);

        _audio.Position = TimeSpan.FromSeconds(9.95); // the 100 ms copy lags behind the clock the frames just read
        _player.RefreshPosition();

        Assert.Equal(1, _lyrics.CurrentIndex);
    }

    [Fact]
    public async Task The_highlight_delay_moves_the_lines_later_or_earlier_and_a_change_applies_at_once()
    {
        var a = Song("A");
        await _player.PlayAsync(a);
        _lyrics.IsActive = true;
        _source.Answer(a, Timed((10, "one"), (20, "two")));
        await Settle();

        _settings.LyricsDelayMs = 300; // later: at 10.2 s the sound of the 10 s line has not left the speakers yet
        At(10.2);
        Assert.Equal(-1, _lyrics.CurrentIndex);
        At(10.4);
        Assert.Equal(0, _lyrics.CurrentIndex);

        _settings.LyricsDelayMs =
            -500; // earlier: the line at 20 s is current from 19.5 s, and the change shows without waiting for a frame
        At(19.0);
        Assert.Equal(0, _lyrics.CurrentIndex);
        _audio.Position = TimeSpan.FromSeconds(19.6);
        _settings.LyricsDelayMs = -400;
        Assert.Equal(1, _lyrics.CurrentIndex);
    }

    [Theory]
    [InlineData(17, 17)]
    [InlineData(5, 12)]
    [InlineData(500, 32)]
    public void The_text_size_follows_the_setting_within_a_readable_range(double setting, double expected)
    {
        var changed = new List<string?>();
        _lyrics.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        _settings.LyricsTextSize = setting;

        Assert.Equal(expected, _lyrics.FontSize);
        Assert.Equal(expected * 0.82, _lyrics.AsideFontSize, precision: 6);
        if (setting != 17) Assert.Contains(nameof(LyricsViewModel.FontSize), changed);
    }

    [Fact]
    public async Task Break_markers_can_be_switched_off_and_on_without_losing_the_place()
    {
        var a = Song("A");
        await _player.PlayAsync(a);
        _lyrics.IsActive = true;
        _source.Answer(a, SongLyrics.Of(
        [
            new LyricLine(TimeSpan.Zero, TimeSpan.FromSeconds(9), ""),
            new LyricLine(TimeSpan.FromSeconds(9), null, "words")
        ], "x"));
        await Settle();
        Assert.All(_lyrics.Lines, l => Assert.True(l.IsShown));

        _settings.ShowPauseMarkers = false;
        Assert.Equal([false, true], _lyrics.Lines.Select(l => l.IsShown));

        At(1);
        Assert.Equal(0, _lyrics.CurrentIndex); // the indexes of the lines did not change

        _settings.ShowPauseMarkers = true;
        Assert.All(_lyrics.Lines, l => Assert.True(l.IsShown));
    }

    [Fact]
    public async Task Background_vocals_can_be_switched_off_and_the_line_loses_them_from_its_text_too()
    {
        var a = Song("A");
        await _player.PlayAsync(a);
        _lyrics.IsActive = true;
        _source.Answer(a, SongLyrics.Of(
        [
            new LyricLine(TimeSpan.FromSeconds(1), null, "lead (ooh)", null, "(ooh)"),
            new LyricLine(TimeSpan.FromSeconds(5), null, "sung (aah)",
                [new LyricWord(TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(6), "sung")], "(aah)",
                [new LyricWord(TimeSpan.FromSeconds(6), TimeSpan.FromSeconds(7), "(aah)")]),
        ], "x"));
        await Settle();
        var (plain, worded) = (_lyrics.Lines[0], _lyrics.Lines[1]);
        Assert.Equal(("lead (ooh)", true, true),
            (plain.Text, plain.BackgroundTextVisible, worded.BackgroundWordsVisible));

        _settings.ShowBackgroundVocals = false;

        Assert.Equal(("lead", false, false), (plain.Text, plain.BackgroundTextVisible, worded.BackgroundWordsVisible));

        _settings.ShowBackgroundVocals = true;
        Assert.Equal(("lead (ooh)", true, true),
            (plain.Text, plain.BackgroundTextVisible, worded.BackgroundWordsVisible));
    }

    [Fact]
    public async Task Translation_and_romanization_have_a_toggle_each_when_the_lyrics_carry_them()
    {
        var a = Song("A");
        await _player.PlayAsync(a);
        _lyrics.IsActive = true;
        _source.Answer(a, SongLyrics.Of(
        [
            new LyricLine(TimeSpan.FromSeconds(1), null, "一", Translation: "one", Romanization: "ichi",
                RomanizationWords: [new LyricWord(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(3), "ichi")]),
            new LyricLine(TimeSpan.FromSeconds(5), null, "two"),
        ], "x"));
        await Settle();
        var (with, without) = (_lyrics.Lines[0], _lyrics.Lines[1]);
        Assert.True(_lyrics is { HasTranslation: true, HasRomanization: true, HasToggles: true });
        Assert.Equal((true, true), (with.TranslationVisible, with.RomanizationVisible));
        Assert.Equal((false, false), (without.TranslationVisible, without.RomanizationVisible));

        At(2);
        Assert.Equal(0.5, Assert.Single(with.RomanizationWords).Progress);
        At(6);
        Assert.Equal(0, with.RomanizationWords[0].Progress); // starts over when the line is left

        _lyrics.ToggleTranslationCommand.Execute(null);
        Assert.Equal((false, false, true),
            (_settings.ShowLyricsTranslation, with.TranslationVisible, with.RomanizationVisible));
        _lyrics.ToggleRomanizationCommand.Execute(null);
        Assert.Equal((false, false), (_lyrics.IsRomanizationOn, with.RomanizationVisible));
        Assert.True(_lyrics.HasToggles); // switched off, the buttons stay

        // The choice holds for the next song, which has neither and so shows no buttons.
        var b = Song("B");
        await _player.PlayAsync(b);
        _source.Answer(b, Plain("only words"));
        await Settle();
        Assert.False(_lyrics.HasToggles);
        Assert.False(_lyrics.IsTranslationOn);
    }

    [Theory]
    [InlineData(2.0, -0.45, 0.0)] // starts: a point of glow at the front, a trail of 450 ms behind it
    [InlineData(2.5, 0.05, 0.5)] // halfway
    [InlineData(3.0, 0.55, 1.0)] // the word ends, the trail still covers its second half
    [InlineData(3.2, 0.75, 1.2)] // the trail slides off the end
    public void The_glow_of_a_word_is_a_trail_behind_the_sung_edge(double seconds, double tail, double front)
    {
        var word = new LyricWordViewModel(
            new LyricWord(TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(3), "one"));

        word.Update(TimeSpan.FromSeconds(seconds));

        Assert.Equal(tail, word.Trail!.Value.Tail, precision: 6);
        Assert.Equal(front, word.Trail.Value.Front, precision: 6);
    }

    [Theory]
    [InlineData(1.9)] // not started
    [InlineData(3.45)] // the tail has left the word
    [InlineData(5)]
    public void A_word_has_no_glow_before_it_and_after_its_trail(double seconds)
    {
        var word = new LyricWordViewModel(
            new LyricWord(TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(3), "one"));

        word.Update(TimeSpan.FromSeconds(seconds));

        Assert.False(word.IsGlowing);
    }

    [Fact]
    public void A_very_short_word_still_leaves_a_trail_and_a_seek_back_clears_it()
    {
        var word = new LyricWordViewModel(
            new LyricWord(TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(2.05), "a"));

        word.Update(TimeSpan.FromSeconds(2.2));
        Assert.True(word.IsGlowing);

        word.Update(TimeSpan.FromSeconds(1)); // seeking back before the word
        Assert.False(word.IsGlowing);
        Assert.Equal(0, word.Stretch);

        word.Update(TimeSpan.FromSeconds(2.05));
        word.Reset();
        Assert.False(word.IsGlowing);
    }

    [Theory]
    [InlineData(1.9, 0)]
    [InlineData(2, 0)]
    [InlineData(2.12, 1)] // fully out after 120 ms
    [InlineData(2.31, 0.5)] // half way back
    [InlineData(2.5, 0)] // settled, though the word goes on until 4 s
    [InlineData(3.5, 0)]
    public void The_word_being_sung_stretches_a_little_as_it_starts(double seconds, double stretch)
    {
        var word = new LyricWordViewModel(
            new LyricWord(TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(4), "one"));

        word.Update(TimeSpan.FromSeconds(seconds));

        Assert.Equal(stretch, word.Stretch, precision: 6);
    }

    [Fact]
    public void The_glow_mask_is_full_at_the_edge_fades_behind_it_and_is_empty_ahead_of_it()
    {
        var trail = new GlowTrail(0.1, 0.6);

        Assert.Equal(1, GlowTrailConverter.AlphaAt(trail, 0.6), precision: 6);
        Assert.Equal(0.5, GlowTrailConverter.AlphaAt(trail, 0.35), precision: 6);
        Assert.Equal(0, GlowTrailConverter.AlphaAt(trail, 0.05), precision: 6);
        Assert.Equal(0, GlowTrailConverter.AlphaAt(trail, 0.8), precision: 6);

        var brush = Assert.IsType<LinearGradientBrush>(
            GlowTrailConverter.Instance.Convert(trail, typeof(IBrush), null, CultureInfo.InvariantCulture));
        Assert.True(brush.GradientStops.Zip(brush.GradientStops.Skip(1), (x, y) => x.Offset <= y.Offset).All(ordered => ordered));
        Assert.Null(GlowTrailConverter.Instance.Convert(null, typeof(IBrush), null, CultureInfo.InvariantCulture));
    }

    [Fact]
    public async Task Lines_the_song_has_passed_are_marked_but_not_one_that_is_still_sung()
    {
        var a = Song("A");
        await _player.PlayAsync(a);
        _lyrics.IsActive = true;
        _source.Answer(a, Overlapping());
        await Settle();

        At(17); // the second line has started, the first is still sung
        Assert.Equal([false, false, false], _lyrics.Lines.Select(l => l.IsPassed));

        At(22);
        Assert.Equal([true, false, false], _lyrics.Lines.Select(l => l.IsPassed));

        At(41);
        Assert.Equal([true, true, false], _lyrics.Lines.Select(l => l.IsPassed));

        At(0); // seek back before the first line
        Assert.All(_lyrics.Lines, l => Assert.False(l.IsPassed));
    }

    [Fact]
    public async Task Browsing_ends_by_resuming_by_clicking_a_line_or_with_the_next_song()
    {
        var a = Song("A");
        await _player.PlayAsync(a);
        _lyrics.IsActive = true;
        _source.Answer(a, Timed((1, "one"), (5, "two")));
        await Settle();

        _lyrics.IsBrowsing = true;
        At(6); // the song moving on does not end it
        Assert.True(_lyrics.IsBrowsing);
        _lyrics.ResumeAutoScrollCommand.Execute(null);
        Assert.False(_lyrics.IsBrowsing);

        _lyrics.IsBrowsing = true;
        _lyrics.SeekToLineCommand.Execute(_lyrics.Lines[0]);
        Assert.False(_lyrics.IsBrowsing);

        _lyrics.IsBrowsing = true;
        var b = Song("B");
        await _player.PlayAsync(b);
        _source.Answer(b, Timed((1, "other")));
        await Settle();
        Assert.False(_lyrics.IsBrowsing);
    }

    [Theory]
    [InlineData(35, 0.35)]
    [InlineData(0, 0.2)]
    [InlineData(95, 0.6)]
    public void The_line_position_follows_the_setting_between_20_and_60_percent(double setting, double expected)
    {
        _settings.LyricsLinePosition = setting;

        Assert.Equal(expected, _lyrics.LinePosition, precision: 6);
    }

    [Fact]
    public void Blur_and_emphasis_follow_their_settings_at_once()
    {
        var changed = new List<string?>();
        _lyrics.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        Assert.Equal((true, true), (_lyrics.BlurPassed, _lyrics.EnlargeCurrent));

        _settings.LyricsBlur = 0;
        _settings.EnlargeCurrentLyric = false;

        Assert.Equal((false, false), (_lyrics.BlurPassed, _lyrics.EnlargeCurrent));
        Assert.Equal(
            [nameof(LyricsViewModel.BlurRadius), nameof(LyricsViewModel.BlurPassed),
                nameof(LyricsViewModel.EnlargeCurrent)], changed);
    }

    [Fact]
    public void Immersive_mode_has_a_blur_and_a_size_of_its_own()
    {
        var immersive = new LyricsViewModel(_player, null, _settings, immersive: true) { FittedFontSize = 40 };

        _settings.LyricsBlur = 0;
        _settings.ImmersiveLyricsBlur = 80;
        _settings.ImmersiveLyricsSize = 150;

        Assert.False(_lyrics.BlurPassed);
        Assert.Equal((8, 60), (immersive.BlurRadius, immersive.FontSize));
        Assert.Equal(17, _lyrics.FontSize);
    }

    // "I Don't Know (C.Y.T. Remix)": a line starts (24.85 s) while the one before it is still being sung (until 26.18 s).
    private static SongLyrics Overlapping() => SongLyrics.Of(
    [
        new LyricLine(TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(20), "lead",
        [
            new LyricWord(TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(15), "one", true),
            new LyricWord(TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(20), "two"),
        ]),
        new LyricLine(TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(25), "echo",
        [
            new LyricWord(TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(20), "three", true),
            new LyricWord(TimeSpan.FromSeconds(20), TimeSpan.FromSeconds(25), "four"),
        ]),
        new LyricLine(TimeSpan.FromSeconds(40), null, "after"),
    ], "x")!;

    [Fact]
    public async Task A_line_that_starts_while_the_previous_one_is_still_sung_leaves_both_current_and_both_filling()
    {
        var a = Song("A");
        await _player.PlayAsync(a);
        _lyrics.IsActive = true;
        _source.Answer(a, Overlapping());
        await Settle();
        var (lead, echo) = (_lyrics.Lines[0], _lyrics.Lines[1]);

        At(12.5);
        Assert.Equal([true, false], [lead.IsCurrent, echo.IsCurrent]);

        At(17.5); // the echo has started; the lead is still in its second word
        Assert.Equal([true, true], [lead.IsCurrent, echo.IsCurrent]);
        Assert.Equal((0, 1), (_lyrics.CurrentIndex, _lyrics.LatestIndex)); // the view stays on the line still sung
        Assert.Equal([1.0, 0.5], lead.Words.Select(w => w.Progress));
        Assert.Equal([0.5, 0.0], echo.Words.Select(w => w.Progress));

        At(22.5); // the lead ended at 20 s: only the echo goes on
        Assert.Equal([false, true], [lead.IsCurrent, echo.IsCurrent]);
        Assert.All(lead.Words, w => Assert.Equal(0, w.Progress)); // and it starts over, ready for a seek back
        Assert.Equal([1.0, 0.5], echo.Words.Select(w => w.Progress));

        Assert.Equal((1, 1), (_lyrics.CurrentIndex, _lyrics.LatestIndex)); // and now moves on

        At(30); // after everything the echo stays current until the next line starts
        Assert.Equal([false, true], [lead.IsCurrent, echo.IsCurrent]);

        At(41);
        Assert.All(_lyrics.Lines.Take(2), l => Assert.False(l.IsCurrent));
        Assert.True(_lyrics.Lines[2].IsCurrent);
    }

    [Fact]
    public async Task A_seek_back_into_an_overlap_brings_both_lines_back_and_a_seek_before_it_clears_them()
    {
        var a = Song("A");
        await _player.PlayAsync(a);
        _lyrics.IsActive = true;
        _source.Answer(a, Overlapping());
        await Settle();
        var (lead, echo) = (_lyrics.Lines[0], _lyrics.Lines[1]);
        At(45);

        At(18);
        Assert.Equal([true, true], [lead.IsCurrent, echo.IsCurrent]);
        Assert.Equal([1.0, 0.6], lead.Words.Select(w => w.Progress), new DotComparer());

        At(5);
        Assert.Equal([false, false], [lead.IsCurrent, echo.IsCurrent]);
        Assert.Equal(-1, _lyrics.CurrentIndex);
    }

    // "Last Christmas", 3:52: a background vocal keeps one line going while the next two come and go.
    [Fact]
    public async Task A_line_still_sung_over_the_next_two_holds_the_view_until_it_ends()
    {
        static LyricLine Line(double start, double end) =>
            new(TimeSpan.FromSeconds(start), TimeSpan.FromSeconds(end), "x");
        var a = Song("A");
        await _player.PlayAsync(a);
        _lyrics.IsActive = true;
        _source.Answer(a, SongLyrics.Of([Line(10, 23), Line(14, 18), Line(19, 21), Line(24, 28)], "x"));
        await Settle();

        foreach (var (seconds, held, latest) in new[]
                     { (12.0, 0, 0), (15.0, 0, 1), (18.5, 0, 1), (20.0, 0, 2), (23.5, 2, 2), (25.0, 3, 3) })
        {
            At(seconds);
            Assert.Equal((held, latest), (_lyrics.CurrentIndex, _lyrics.LatestIndex));
        }

        At(18.5); // the second line is over, though nothing newer has started
        Assert.True(_lyrics.Lines[0].IsCurrent);
        Assert.False(_lyrics.Lines[0].IsPassed);
    }

    [Fact]
    public async Task Plain_lyrics_have_no_current_line()
    {
        var a = Song("A");
        await _player.PlayAsync(a);
        _lyrics.IsActive = true;
        _source.Answer(a, Plain("words", "more words"));
        await Settle();

        _player.PositionSeconds = 30;

        Assert.False(_lyrics.IsSynced);
        Assert.Equal(-1, _lyrics.CurrentIndex);
        Assert.Equal(2, _lyrics.Lines.Count);
    }

    [Fact]
    public async Task A_song_without_lyrics_and_no_song_at_all_say_so()
    {
        _lyrics.IsActive = true;
        await Settle();
        Assert.True(_lyrics.HasNoLyrics);
        Assert.Equal("Nothing is playing", _lyrics.NoLyricsText);

        var a = Song("A");
        await _player.PlayAsync(a);
        _source.Answer(a, null);
        await Settle();

        Assert.True(_lyrics.HasNoLyrics);
        Assert.Equal("No lyrics for this song", _lyrics.NoLyricsText);
        Assert.Contains(".lrc", _lyrics.NoLyricsHint);
        Assert.Null(_lyrics.SourceText);
    }

    [Fact]
    public async Task Without_a_source_the_panel_just_has_no_lyrics()
    {
        var lyrics = new LyricsViewModel(_player, null) { IsActive = true };
        await _player.PlayAsync(Song("A"));
        await Settle();

        Assert.True(lyrics.HasNoLyrics);
    }

    [Fact]
    public async Task Closing_the_panel_drops_a_look_up_still_running()
    {
        var a = Song("A");
        await _player.PlayAsync(a);
        _lyrics.IsActive = true;
        _lyrics.IsActive = false;

        _source.Answer(a, Timed((1, "too late")));
        await Settle();

        Assert.True(_lyrics.HasNoLyrics);
    }

    [Fact]
    public void Opening_the_lyrics_closes_the_queue_and_the_other_way_round()
    {
        _player.IsQueueOpen = true;

        _player.ToggleLyricsCommand.Execute(null);
        Assert.True(_player.IsLyricsOpen);
        Assert.False(_player.IsQueueOpen);

        _player.ToggleQueueCommand.Execute(null);
        Assert.True(_player.IsQueueOpen);
        Assert.False(_player.IsLyricsOpen);
    }

    [Fact]
    public void The_shell_has_a_lyrics_panel_when_it_has_a_player()
    {
        Assert.NotNull(new MainViewModel(_player, null, null).Lyrics);
        Assert.Null(new MainViewModel(null, null, "no audio engine").Lyrics);
    }
}