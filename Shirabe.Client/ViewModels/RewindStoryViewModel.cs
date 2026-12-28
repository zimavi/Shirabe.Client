using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

using Shirabe.Client.Localization;
using Shirabe.Client.Services;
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

    private readonly string _fileName;
    private readonly IFilePicker? _files;
    private readonly IFolderPicker? _folders;

    /// <param name="slides">At least one.</param>
    /// <param name="autoAdvance">False with reduced motion: the slides then change only when asked to.</param>
    /// <param name="fileName">What the saved pictures are called, without number and extension.</param>
    public RewindStoryViewModel(IReadOnlyList<RewindSlide> slides, bool autoAdvance, string fileName = "Rewind",
        IFilePicker? files = null, IFolderPicker? folders = null)
    {
        _fileName = fileName;
        _files = files;
        _folders = folders;
        Slides = slides;
        CanAutoAdvance = autoAdvance;
        Segments = [.. slides.Select(_ => new RewindSegment())];
        Show(0);
    }

    public IReadOnlyList<RewindSlide> Slides { get; }

    public IReadOnlyList<RewindSegment> Segments { get; }

    public bool CanAutoAdvance { get; }

    /// <summary>How the last save went, or null.</summary>
    [ObservableProperty]
    public partial string? SaveMessage { get; private set; }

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

    /// <summary>Asks where, then has <paramref name="write"/> make the picture of the slide on screen there.</summary>
    public Task SaveSlideAsync(Action<RewindSlide, string> write) => SaveAsync(async () =>
    {
        var (slide, number) = (Current, Index + 1);
        if (_files is null) return null;

        var path = await _files.PickSaveAsync(Loc.Get("Rewind_SaveSlide"), FileName(number),
            Loc.Get("Rewind_ImageType"), "*.png");
        if (path is null) return null;

        write(slide, path);
        return path;
    });

    /// <summary>Asks for a folder and writes every slide into it, replacing nothing that is there.</summary>
    public Task SaveAllAsync(Action<RewindSlide, string> write) => SaveAsync(async () =>
    {
        if (_folders is null || await _folders.PickFolderAsync() is not { } folder) return null;

        // shortcut: renders on the UI thread, about a dozen pictures; show progress if that is ever felt
        for (var i = 0; i < Slides.Count; i++)
        {
            var path = Path.Combine(folder, FileName(i + 1));
            for (var copy = 2; File.Exists(path); copy++)
                path = Path.Combine(folder, $"{Path.GetFileNameWithoutExtension(FileName(i + 1))} ({copy}).png");
            write(Slides[i], path);
        }

        return folder;
    });

    private string FileName(int number) => $"{_fileName} - {number:00}.png";

    // The slides wait while the dialog is open. <paramref name="save"/> returns where it wrote, null when cancelled.
    private async Task SaveAsync(Func<Task<string?>> save)
    {
        var paused = IsPaused;
        IsPaused = true;
        SaveMessage = null;
        try
        {
            if (await save() is { } where) SaveMessage = Loc.Get("Rewind_Saved", where);
        }
        catch (Exception ex)
        {
            SaveMessage = Loc.Get("Rewind_SaveFailed", ex.Message);
        }
        finally
        {
            IsPaused = paused;
        }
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