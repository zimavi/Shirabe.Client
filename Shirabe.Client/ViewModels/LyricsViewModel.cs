using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

using Shirabe.Client.Localization;
using Shirabe.Client.Services;
using Shirabe.Core.Lyrics;

namespace Shirabe.Client.ViewModels;

/// <summary>
/// Where the glow of a word is, in fractions of the word (0 is its start, 1 its end): at <see cref="Front"/> it is full and it
/// fades out towards <see cref="Tail"/>. The front can be past 1 and the tail below 0: once the word is over, the trail keeps
/// sliding off its end.
/// </summary>
public readonly record struct GlowTrail(double Tail, double Front);

/// <summary>One word of a line that is sung word by word.</summary>
public sealed partial class LyricWordViewModel(LyricWord word) : ObservableObject
{
    public LyricWord Word { get; } = word;

    public string Text => Word.Text;

    public bool SpaceAfter => Word.SpaceAfter;

    /// <summary>The word has started (only kept up to date while its line is the current one).</summary>
    [ObservableProperty]
    public partial bool IsSung { get; set; }

    /// <summary>How much of the word has been sung, 0 to 1: the view fills the word in as this grows (karaoke).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStarted), nameof(IsComplete))]
    public partial double Progress { get; set; }

    private const double TrailMs = 450; // how far behind the sung edge the glow reaches, in time
    private const double MinWordMs = 20; // a word shorter than this (or with no length) is treated as this long
    private const double StretchRiseMs = 120;
    private const double StretchFallMs = 380;

    /// <summary>The glow around the word: bright at the sung edge, fading behind it. Null when there is none.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsGlowing))]
    public partial GlowTrail? Trail { get; set; }

    public bool IsGlowing => Trail is not null;

    /// <summary>
    /// A slight stretch of the word to the right as it starts, 0 to 1 to 0: out quickly, back gently. Only a function of the
    /// position, so a seek shows the right state.
    /// </summary>
    [ObservableProperty]
    public partial double Stretch { get; set; }

    /// <summary>The bright copy of the word is shown (whole when <see cref="IsComplete"/>, otherwise as far as <see cref="Progress"/>).</summary>
    public bool HasStarted => Progress > 0;

    /// <summary>The word has been sung to its end: only the bright copy is drawn.</summary>
    public bool IsComplete => Progress >= 1;

    /// <summary>Brings the word up to the song's position.</summary>
    public void Update(TimeSpan position)
    {
        IsSung = Word.Start <= position;
        var length = Word.End - Word.Start;
        Progress = length <= TimeSpan.Zero
            ? (IsSung ? 1 : 0)
            : Math.Clamp((position - Word.Start) / length, 0, 1);
        Trail = TrailAt(position);
        Stretch = StretchAt(position);
    }

    private GlowTrail? TrailAt(TimeSpan position)
    {
        var since = (position - Word.Start).TotalMilliseconds;
        if (since < 0) return null;

        var length = Math.Max((Word.End - Word.Start).TotalMilliseconds, MinWordMs);
        var front = since / length;
        var tail = front - TrailMs / length;
        return tail >= 1 ? null : new GlowTrail(tail, front);
    }

    private double StretchAt(TimeSpan position)
    {
        var since = (position - Word.Start).TotalMilliseconds;
        if (since <= 0 || since >= StretchRiseMs + StretchFallMs) return 0;
        return since < StretchRiseMs
            ? Math.Sin(since / StretchRiseMs * Math.PI / 2)
            : 0.5 * (1 + Math.Cos(Math.PI * (since - StretchRiseMs) / StretchFallMs));
    }

    public void Reset()
    {
        IsSung = false;
        Progress = 0;
        Trail = null;
        Stretch = 0;
    }
}

/// <summary>
/// What a caption shows of timed lyrics at one moment. A break before the next line is one pause line; after the last
/// line there is nothing.
/// </summary>
public sealed record LyricCaption(IReadOnlyList<LyricLineViewModel> Lines)
{
    public bool HasLines => Lines.Count > 0;

    public bool IsBreak => Lines is [{ IsPause: true }];
}

/// <summary>
/// What the desktop lyrics show at one moment: the line being sung (several when they overlap, a pause during a break,
/// none before the first line) between the lines with words before and after it.
/// </summary>
public sealed record LyricNeighbourhood(
    LyricLineViewModel? Previous,
    IReadOnlyList<LyricLineViewModel> Current,
    LyricLineViewModel? Next);

/// <summary>One row of the lyrics panel.</summary>
public sealed partial class LyricLineViewModel : ObservableObject
{
    /// <param name="until">When the line is over: its own end, or the start of the next line. Only a pause needs it.</param>
    public LyricLineViewModel(LyricLine line, TimeSpan? until = null)
    {
        Line = line;
        _until = line.End ?? until;
        Words = line.Words is { Count: > 0 } words ? [.. words.Select(w => new LyricWordViewModel(w))] : [];
        BackgroundWords = line.BackgroundWords is { Count: > 0 } sung
            ? [.. sung.Select(w => new LyricWordViewModel(w))]
            : [];
        RomanizationWords = line.RomanizationWords is { Count: > 0 } roman
            ? [.. roman.Select(w => new LyricWordViewModel(w))]
            : [];
    }

    private readonly TimeSpan? _until;

    public LyricLine Line { get; }

    /// <summary>The line's text, without its background vocal when that is switched off.</summary>
    public string Text => ShowBackground || Line.Background is null ||
                          !Line.Text.EndsWith(Line.Background, StringComparison.Ordinal)
        ? Line.Text
        : Line.Text[..^Line.Background.Length].TrimEnd();

    /// <summary>False hides the row (pause markers that are switched off).</summary>
    [ObservableProperty]
    public partial bool IsShown { get; set; } = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Text), nameof(BackgroundTextVisible), nameof(BackgroundWordsVisible))]
    public partial bool ShowBackground { get; set; } = true;

    /// <summary>A timed line with no text is an instrumental break, shown as three dots that fill in as it passes.</summary>
    public bool IsPause => Line.Text.Length == 0 && Line.Start is not null;

    /// <summary>The row shows text (and not the dots of a pause) when the file does not time its words.</summary>
    public bool ShowsText => Words.Count == 0 && !IsPause;

    /// <summary>How far through the break we are, 0 to 1; only moves while the pause is the current line.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Dot1), nameof(Dot2), nameof(Dot3))]
    public partial double PauseProgress { get; set; }

    // Each dot fills in over its own third of the break: dim at 0, full at 1.
    public double Dot1 => DotOpacity(0);

    public double Dot2 => DotOpacity(1);

    public double Dot3 => DotOpacity(2);

    private double DotOpacity(int index) => 0.35 + 0.65 * Math.Clamp(PauseProgress * 3 - index, 0, 1);

    /// <summary>Sung by the second singer of a duet: shown on the right.</summary>
    public bool IsSecondVoice => Line.Voice == LyricVoice.Second;

    /// <summary>Sung by everyone together (harmony): shown in the middle.</summary>
    public bool IsGroupVoice => Line.Voice == LyricVoice.Group;

    /// <summary>The words, when the file times them; empty otherwise (the line is then shown as text).</summary>
    public IReadOnlyList<LyricWordViewModel> Words { get; }

    public bool HasWords => Words.Count > 0;

    public bool HasNoWords => Words.Count == 0;

    /// <summary>The background vocal, shown after the words: as text, or as words of its own when the file times them.</summary>
    public string? Background => Line.Background;

    public IReadOnlyList<LyricWordViewModel> BackgroundWords { get; }

    public bool HasBackgroundWords => BackgroundWords.Count > 0;

    public bool HasBackgroundText => Background is not null && BackgroundWords.Count == 0;

    public bool BackgroundTextVisible => ShowBackground && HasBackgroundText;

    public bool BackgroundWordsVisible => ShowBackground && HasBackgroundWords;

    public string? Translation => Line.Translation;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TranslationVisible))]
    public partial bool ShowTranslation { get; set; } = true;

    public bool TranslationVisible => ShowTranslation && Translation is not null;

    /// <summary>The line in Latin letters: as words of its own when the file times them, otherwise as text.</summary>
    public string? Romanization => Line.Romanization;

    public IReadOnlyList<LyricWordViewModel> RomanizationWords { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RomanizationVisible))]
    public partial bool ShowRomanization { get; set; } = true;

    public bool RomanizationVisible => ShowRomanization && Romanization is not null;

    public bool HasRomanizationText => RomanizationWords.Count == 0;

    public bool HasRomanizationWords => RomanizationWords.Count > 0;

    /// <summary>A pause between lines (an empty line) is shown as a gap and cannot be clicked.</summary>
    public bool IsGap => Line.Text.Length == 0;

    /// <summary>The line being sung now; only ever true in timed lyrics.</summary>
    [ObservableProperty]
    public partial bool IsCurrent { get; set; }

    private IEnumerable<LyricWordViewModel> AllWords => Words.Concat(BackgroundWords).Concat(RomanizationWords);

    /// <summary>The song has moved on past this line: the view blurs it.</summary>
    [ObservableProperty]
    public partial bool IsPassed { get; set; }

    /// <summary>Marks the words that have started at <paramref name="position"/>.</summary>
    public void UpdateWords(TimeSpan position)
    {
        foreach (var word in AllWords) word.Update(position);

        if (IsPause && _until is { } until && Line.Start is { } start && until > start)
            PauseProgress = Math.Clamp((position - start) / (until - start), 0, 1);
    }

    public void ResetWords()
    {
        foreach (var word in AllWords) word.Reset();
        PauseProgress = 0;
    }
}

/// <summary>
/// The content of a lyrics panel: the lyrics of the song that is loaded, and which line is current. Lyrics are looked up
/// only while <see cref="IsActive"/> (and once more when it becomes so), so a listener who never opens the panel pays nothing.
/// </summary>
public partial class LyricsViewModel : ViewModelBase
{
    private readonly PlayerViewModel _player;
    private readonly ILyricsSource? _source;
    private CancellationTokenSource? _loading;

    private static readonly TimeSpan SlowSearch = TimeSpan.FromMilliseconds(250);
    private TrackKey? _loadedFor;
    private IReadOnlyList<LyricLine> _timeline = [];
    private readonly HashSet<int> _active = []; // rows being sung now (see LyricsTimeline.Active)
    private readonly List<int> _sungNow = [];
    private readonly List<int> _captioned = [];
    private List<int> _captionRows = [];
    private readonly AppSettings _settings;

    private readonly bool _immersive;

    // The song the lyrics were looked up for, so a late answer for the previous song is recognised and dropped.
    private readonly record struct TrackKey(Guid RecordingId, string MediaUri);

    /// <param name="settings">Null: the defaults (tests).</param>
    /// <param name="immersive">The panel of immersive mode, which has settings of its own for size and blur.</param>
    public LyricsViewModel(PlayerViewModel player, ILyricsSource? source, AppSettings? settings = null,
        bool immersive = false)
    {
        _immersive = immersive;
        _player = player;
        _source = source;
        _settings = settings ?? new AppSettings();
        _settings.PropertyChanged += (_, e) => OnSettingChanged(e.PropertyName);
        _player.TrackLoaded += (_, _) => _ = RefreshAsync();
        _player.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(PlayerViewModel.PositionSeconds))
            {
                // While frames drive the lines (playing), the 100 ms copy of the position would only fight them.
                if (!NeedsFrames) UpdateCurrent(TimeSpan.FromSeconds(_player.PositionSeconds));
            }

            if (e.PropertyName == nameof(PlayerViewModel.IsPlaying)) OnPropertyChanged(nameof(NeedsFrames));
        };
    }

    /// <summary>The panel can be seen; whoever shows it says so.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NeedsFrames))]
    public partial bool IsActive { get; set; }

    partial void OnIsActiveChanged(bool value) => _ = RefreshAsync();

    partial void OnIsSyncedChanged(bool value) => OnPropertyChanged(nameof(NeedsFrames));

    /// <summary>The size of the lyrics text; the rows inherit it. Kept in a range that stays readable whatever the settings file says.</summary>
    public double FontSize => FittedFontSize is { } fitted
        ? fitted * _settings.ImmersiveLyricsSize / 100
        : Math.Clamp(_settings.LyricsTextSize, 12, 32);

    /// <summary>
    /// A size that fits the panel, said by the view of a panel that grows. The text is then
    /// <see cref="AppSettings.ImmersiveLyricsSize"/> percent of it, in place of the size setting.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FontSize), nameof(AsideFontSize), nameof(RomanizationFontSize),
        nameof(TranslationFontSize))]
    public partial double? FittedFontSize { get; set; }

    /// <summary>Background vocals and the like are a little smaller than the lead.</summary>
    public double AsideFontSize => FontSize * 0.82;

    public double RomanizationFontSize => FontSize * 0.7;

    public double TranslationFontSize => FontSize * 0.75;

    /// <summary>The song's lyrics have a translation, so its toggle is shown.</summary>
    public bool HasTranslation => Lines.Any(l => l.Translation is not null);

    public bool HasRomanization => Lines.Any(l => l.Romanization is not null);

    /// <summary>The bar with the toggles is only there when one of them is.</summary>
    public bool HasToggles => HasTranslation || HasRomanization;

    public bool IsTranslationOn => _settings.ShowLyricsTranslation;

    public bool IsRomanizationOn => _settings.ShowLyricsRomanization;

    [RelayCommand]
    private void ToggleTranslation() => _settings.ShowLyricsTranslation = !_settings.ShowLyricsTranslation;

    [RelayCommand]
    private void ToggleRomanization() => _settings.ShowLyricsRomanization = !_settings.ShowLyricsRomanization;

    public bool BlurPassed => BlurRadius > 0;

    /// <summary>The blur of passed lines in pixels: a tenth of the strength in percent.</summary>
    public double BlurRadius => (_immersive ? _settings.ImmersiveLyricsBlur : _settings.LyricsBlur) / 10;

    public bool EnlargeCurrent => _settings.EnlargeCurrentLyric;

    /// <summary>How far down the panel the current line is kept: 0 is the top, 1 the bottom.</summary>
    public double LinePosition => Math.Clamp(_settings.LyricsLinePosition, 20, 60) / 100;

    // Later than the player's clock by this much (the sound leaves the device after the position the player reports).
    private TimeSpan Delay => TimeSpan.FromMilliseconds(Math.Clamp(_settings.LyricsDelayMs, -1000, 1000));

    private void OnSettingChanged(string? name)
    {
        switch (name)
        {
            case nameof(AppSettings.LyricsTextSize) or nameof(AppSettings.ImmersiveLyricsSize):
                OnPropertyChanged(nameof(FontSize));
                OnPropertyChanged(nameof(AsideFontSize));
                OnPropertyChanged(nameof(RomanizationFontSize));
                OnPropertyChanged(nameof(TranslationFontSize));
                break;
            case nameof(AppSettings.ShowBackgroundVocals) or nameof(AppSettings.ShowPauseMarkers):
                ApplyDisplaySettings();
                break;
            case nameof(AppSettings.LyricsBlur) or nameof(AppSettings.ImmersiveLyricsBlur):
                OnPropertyChanged(nameof(BlurRadius));
                OnPropertyChanged(nameof(BlurPassed));
                break;
            case nameof(AppSettings.EnlargeCurrentLyric):
                OnPropertyChanged(nameof(EnlargeCurrent));
                break;
            case nameof(AppSettings.LyricsLinePosition):
                OnPropertyChanged(nameof(LinePosition));
                break;
            case nameof(AppSettings.ShowLyricsTranslation):
                OnPropertyChanged(nameof(IsTranslationOn));
                ApplyDisplaySettings();
                break;
            case nameof(AppSettings.ShowLyricsRomanization):
                OnPropertyChanged(nameof(IsRomanizationOn));
                ApplyDisplaySettings();
                break;
            case nameof(AppSettings.LyricsDelayMs):
                UpdateCurrent(_player.EnginePosition);
                break;
        }
    }

    private void ApplyDisplaySettings()
    {
        foreach (var line in Lines)
        {
            line.ShowBackground = _settings.ShowBackgroundVocals;
            line.IsShown = _settings.ShowPauseMarkers || !line.IsPause;
            line.ShowTranslation = _settings.ShowLyricsTranslation;
            line.ShowRomanization = _settings.ShowLyricsRomanization;
        }
    }

    /// <summary>
    /// The panel is open, the lyrics are timed and the song is playing: the view then calls <see cref="Tick"/> on every
    /// frame, so lines and words change at the right moment instead of at the next 100 ms step (a word can last less).
    /// Paused, nothing moves except by a seek, which <see cref="PlayerViewModel.PositionSeconds"/> reports.
    /// </summary>
    public bool NeedsFrames => IsSynced && IsActive && _player.IsPlaying;

    /// <summary>Brings the current line and words up to the engine's clock. Called by the view on every frame.</summary>
    public void Tick() => UpdateCurrent(_player.EnginePosition);

    /// <summary>The rows; empty when there are no lyrics.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasLyrics), nameof(HasNoLyrics))]
    [NotifyPropertyChangedFor(nameof(HasTranslation), nameof(HasRomanization), nameof(HasToggles))]
    public partial IReadOnlyList<LyricLineViewModel> Lines { get; set; } = [];

    /// <summary>
    /// The row the view keeps in place: the earliest one still being sung, so a line that runs on over the next ones holds
    /// the scrolling until it ends. -1 before the first line of timed lyrics and for plain ones.
    /// </summary>
    [ObservableProperty]
    public partial int CurrentIndex { get; set; } = -1;

    /// <summary>The last row that has started; the same as <see cref="CurrentIndex"/> unless lines overlap.</summary>
    [ObservableProperty]
    public partial int LatestIndex { get; set; } = -1;

    /// <summary>For a caption over a video; null without timed lyrics.</summary>
    [ObservableProperty]
    public partial LyricCaption? Caption { get; private set; }

    /// <summary>For the desktop lyrics; null without timed lyrics.</summary>
    [ObservableProperty]
    public partial LyricNeighbourhood? Neighbourhood { get; private set; }

    /// <summary>Timed lyrics follow the song; plain ones are only text.</summary>
    [ObservableProperty]
    public partial bool IsSynced { get; set; }

    /// <summary>Where the lyrics were found, as a sentence ("beside the song: song.lrc").</summary>
    [ObservableProperty]
    public partial string? SourceText { get; set; }

    /// <summary>
    /// The person has scrolled the lyrics by hand: the view stops following the song (and stops blurring) until they ask
    /// it to resume, click a line, or the lyrics change.
    /// </summary>
    [ObservableProperty]
    public partial bool IsBrowsing { get; set; }

    [RelayCommand]
    private void ResumeAutoScroll() => IsBrowsing = false;

    /// <summary>
    /// A look up found nothing. Unlike <see cref="HasNoLyrics"/> it is false until there has been an answer.
    /// </summary>
    [ObservableProperty]
    public partial bool IsMissing { get; private set; }

    public bool HasLyrics => Lines.Count > 0;

    public bool HasNoLyrics => Lines.Count == 0;

    public string NoLyricsText =>
        Loc.Get(_player.CurrentTrack is null ? "LyricsPanel_NothingPlaying" : "LyricsPanel_NoLyrics");

    public string NoLyricsHint =>
        Loc.Get(_player.CurrentTrack is null ? "LyricsPanel_PlayHint" : "LyricsPanel_AddHint");

    private async Task RefreshAsync()
    {
        _loading?.Cancel();

        if (!IsActive) return; // looked up when the panel opens

        var track = _player.CurrentTrack;
        var key = track is null ? (TrackKey?)null : new TrackKey(track.RecordingId, track.MediaUri);
        if (key is not null && key == _loadedFor && HasLyrics) return; // opened again for the same song

        _loading = new CancellationTokenSource();
        var token = _loading.Token;
        SongLyrics? lyrics = null;
        if (track is not null && _source is not null)
        {
            try
            {
                var search = _source.FindAsync(track, token);
                // A provider on the internet can take seconds: the lyrics of the last song must not stay up (and be followed) meanwhile.
                if (await Task.WhenAny(search, Task.Delay(SlowSearch, token)) != search) ClearWhileSearching(token);
                lyrics = await search;
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }

        // The song may have changed, or the panel closed, while the files were being read.
        if (token.IsCancellationRequested) return;

        _loadedFor = key;
        Show(lyrics);
    }

    private void ClearWhileSearching(CancellationToken token)
    {
        if (token.IsCancellationRequested) return;
        IsSynced = false;
        SourceText = null;
        CurrentIndex = -1;
        LatestIndex = -1;
        _timeline = [];
        _active.Clear();
        Caption = null;
        Neighbourhood = null;
        Lines = [];
        IsMissing = false; // not "no lyrics": the answer is not in yet
    }

    private void Show(SongLyrics? lyrics)
    {
        IsBrowsing = false;
        IsSynced = lyrics?.IsSynced ?? false;
        SourceText = lyrics is null ? null : $"Lyrics {lyrics.Source}";
        CurrentIndex = -1;
        LatestIndex = -1;
        _timeline = lyrics?.Lines ?? [];
        _active.Clear();
        Lines = lyrics is null
            ? []
            :
            [
                .. lyrics.Lines.Select((l, i) =>
                    new LyricLineViewModel(l, i + 1 < lyrics.Lines.Count ? lyrics.Lines[i + 1].Start : null))
            ];
        ApplyDisplaySettings();
        Caption = null;
        Neighbourhood = null;
        IsMissing = lyrics is null;
        OnPropertyChanged(nameof(NoLyricsText));
        OnPropertyChanged(nameof(NoLyricsHint));
        UpdateCurrent(_player.EnginePosition);
    }

    // A pure function of the position (LyricsTimeline), so seeking, looping and a restored session all land on the right line.
    private void UpdateCurrent(TimeSpan clock)
    {
        if (!IsSynced || Lines.Count == 0) return;

        var position = clock - Delay;
        LyricsTimeline.Active(_timeline, position, _sungNow);

        // A line that is no longer sung starts over; every line sung now (more than one when lines overlap) is brought up to date.
        _active.RemoveWhere(row =>
        {
            if (_sungNow.Contains(row)) return false;
            Lines[row].IsCurrent = false;
            Lines[row].ResetWords();
            return true;
        });

        foreach (var row in _sungNow)
        {
            if (_active.Add(row)) Lines[row].IsCurrent = true;
            Lines[row].UpdateWords(position);
        }

        // The latest line comes first in the list, the earliest still sung last.
        LatestIndex = _sungNow.Count > 0 ? _sungNow[0] : -1;
        CurrentIndex = _sungNow.Count > 0 ? _sungNow[^1] : -1;

        for (var row = 0; row < Lines.Count; row++)
            Lines[row].IsPassed = row < LatestIndex && !_active.Contains(row);

        UpdateNeighbourhood();

        // A new one only when other lines are shown: the view fades from one to the next.
        LyricsTimeline.Captioned(_timeline, _sungNow, position, _captioned);
        var current = LatestIndex;
        // A break is known by the line it leads up to, kept as its complement among the rows.
        if (_captioned.Count == 0 && NextWithText(current) is { } next) _captioned.Add(~next);
        if (Caption is null || !_captioned.SequenceEqual(_captionRows))
        {
            _captionRows = [.. _captioned];
            Caption = new LyricCaption([.. _captioned.Select(row => row >= 0 ? Lines[row] : Break(current, ~row))]);
        }

        if (Caption.IsBreak) Caption.Lines[0].UpdateWords(position); // fills the dots
    }

    // A new one only when other lines are shown, as with the caption.
    private void UpdateNeighbourhood()
    {
        var current = new List<LyricLineViewModel>();
        for (var i = _sungNow.Count - 1; i >= 0; i--)
            if (_timeline[_sungNow[i]].Text.Length > 0)
                current.Add(Lines[_sungNow[i]]);
        if (current.Count == 0 && LatestIndex >= 0) current.Add(Lines[LatestIndex]); // a break: its dots

        var previous = CurrentIndex - 1;
        while (previous >= 0 && _timeline[previous].Text.Length == 0) previous--;

        var before = previous >= 0 ? Lines[previous] : null;
        var after = NextWithText(LatestIndex) is { } next ? Lines[next] : null;
        if (Neighbourhood is { } shown && shown.Previous == before && shown.Next == after
            && shown.Current.SequenceEqual(current)) return;

        Neighbourhood = new LyricNeighbourhood(before, current, after);
    }

    private int? NextWithText(int after)
    {
        for (var row = after + 1; row < _timeline.Count; row++)
            if (_timeline[row].Text.Length > 0) return row;
        return null;
    }

    // The dots of a caption: from when the line before has left it until the next one is put up.
    private LyricLineViewModel Break(int current, int next)
    {
        var line = current < 0 ? null : _timeline[current];
        var from = line is null ? TimeSpan.Zero
            : line is { Text.Length: > 0, End: { } end } ? end + LyricsTimeline.CaptionHold
            : line.Start ?? TimeSpan.Zero;
        var until = _timeline[next].Start - LyricsTimeline.CaptionLead;
        return new LyricLineViewModel(new LyricLine(from, null, ""), until)
        { IsShown = _settings.ShowPauseMarkers };
    }

    /// <summary>The song can have a section, so a line may start or end one.</summary>
    public bool CanMarkSection => IsSynced && _player.CanEditSection;

    /// <summary>Starts the section where a line starts. Plain lyrics have no times and gaps are not lines, so nothing happens.</summary>
    [RelayCommand]
    private async Task StartSectionAtLineAsync(LyricLineViewModel? line)
    {
        if (CanMarkSection && line is { IsGap: false, Line.Start: { } start })
            await _player.MarkSectionAsync(start: true, start);
    }

    /// <summary>Ends the section where the line ends: where the next line starts, or at the end of the song after the last.</summary>
    [RelayCommand]
    private async Task EndSectionAtLineAsync(LyricLineViewModel? line)
    {
        if (!CanMarkSection || line is not { IsGap: false, Line.Start: not null }) return;

        TimeSpan? end = null;
        var after = false;
        foreach (var other in Lines)
        {
            if (after && other.Line.Start is { } next)
            {
                end = next;
                break;
            }

            after |= other == line;
        }

        end ??= _player.DurationSeconds > 0 ? TimeSpan.FromSeconds(_player.DurationSeconds) : null;
        if (end is { } at) await _player.MarkSectionAsync(start: false, at);
    }

    /// <summary>Moves playback to the start of a line. Plain lyrics have no times and gaps are not lines, so nothing happens.</summary>
    [RelayCommand]
    private void SeekToLine(LyricLineViewModel? line)
    {
        if (line is not { IsGap: false, Line.Start: { } start } || !IsSynced) return;

        _player.PositionSeconds = start.TotalSeconds;
        IsBrowsing = false;
    }
}