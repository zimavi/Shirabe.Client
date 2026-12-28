using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

using Shirabe.Core.Library;

namespace Shirabe.Client.ViewModels;

/// <summary>A number or a short fact beside a slide's headline.</summary>
public sealed record RewindFact(string Label, string Value);

/// <summary>One 16:9 picture of the recap: the headline on the left, what goes with it on the right.</summary>
/// <param name="Tone">Which of the four backgrounds it has.</param>
public sealed record RewindSlide(int Tone, string Heading, string Big)
{
    public string? Caption { get; init; }

    /// <summary>It is about something with a cover, shown even as a placeholder.</summary>
    public bool HasCover { get; init; }

    public string? ArtworkPath { get; init; }

    public IReadOnlyList<RewindFact> Facts { get; init; } = [];

    public string? RowsTitle { get; init; }

    public IReadOnlyList<RewindItem>? Rows { get; init; }

    public string? MoreRowsTitle { get; init; }

    public IReadOnlyList<RewindItem>? MoreRows { get; init; }

    public string? BarsTitle { get; init; }

    public IReadOnlyList<RewindBar>? Bars { get; init; }

    /// <summary>Covers faintly behind everything.</summary>
    public IReadOnlyList<string> Collage { get; init; } = [];

    public bool IsTone1 => Tone == 1;

    public bool IsTone2 => Tone == 2;

    public bool IsTone3 => Tone == 3;

    /// <summary>Names are far longer than numbers.</summary>
    public double BigSize => Big.Length <= 5 ? 96 : Big.Length <= 16 ? 48 : 32;
}

/// <summary>How much of one slide's progress bar is filled, 0 to 1.</summary>
public sealed partial class RewindSegment : ObservableObject
{
    [ObservableProperty]
    public partial double Fill { get; set; }
}

/// <summary>The slides of a recap being watched. The view calls <see cref="Tick"/> as time passes.</summary>
public partial class RewindStoryViewModel : ViewModelBase
{
    private static readonly TimeSpan SlideTime = TimeSpan.FromSeconds(8);

    private TimeSpan _shown;

    /// <param name="slides">At least one.</param>
    /// <param name="autoAdvance">False with reduced motion: the slides then change only when asked to.</param>
    public RewindStoryViewModel(IReadOnlyList<RewindSlide> slides, bool autoAdvance)
    {
        Slides = slides;
        CanAutoAdvance = autoAdvance;
        Segments = [.. slides.Select(_ => new RewindSegment())];
        Show(0);
    }

    public IReadOnlyList<RewindSlide> Slides { get; }

    public IReadOnlyList<RewindSegment> Segments { get; }

    public bool CanAutoAdvance { get; }

    public event EventHandler? Closed;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Current))]
    [NotifyCanExecuteChangedFor(nameof(NextCommand), nameof(PreviousCommand))]
    public partial int Index { get; private set; }

    public RewindSlide Current => Slides[Index];

    [ObservableProperty]
    public partial bool IsPaused { get; set; }

    public void Tick(TimeSpan elapsed)
    {
        if (!CanAutoAdvance || IsPaused || Segments[Index].Fill >= 1) return;

        _shown += elapsed;
        Segments[Index].Fill = Math.Min(1, _shown / SlideTime);
        if (_shown >= SlideTime && Index < Slides.Count - 1) Show(Index + 1); // the last one stays
    }

    private void Show(int index)
    {
        _shown = TimeSpan.Zero;
        Index = index;
        for (var i = 0; i < Segments.Count; i++)
            Segments[i].Fill = i < index || (i == index && !CanAutoAdvance) ? 1 : 0;
    }

    private bool HasNext => Index < Slides.Count - 1;

    private bool HasPrevious => Index > 0;

    [RelayCommand(CanExecute = nameof(HasNext))]
    private void Next() => Show(Index + 1);

    [RelayCommand(CanExecute = nameof(HasPrevious))]
    private void Previous() => Show(Index - 1);

    [RelayCommand]
    private void Close() => Closed?.Invoke(this, EventArgs.Empty);
}