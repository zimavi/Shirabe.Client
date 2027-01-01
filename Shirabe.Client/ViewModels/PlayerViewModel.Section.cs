using System.Data.Common;

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

using Shirabe.Client.Localization;
using Shirabe.Core.Library;
using Shirabe.Core.Playback;

namespace Shirabe.Client.ViewModels;

// The part of the loaded song that is played on its own. Kept apart from the rest of the player: it only reads the
// player's clock and, when the end comes, takes the same way on as a song that ended by itself.
public partial class PlayerViewModel
{
    private Guid? _sectionRecording; // the song the section belongs to; null: not in the library, nothing can be stored
    private bool _sectionEnding; // the end was reached and the way on is not finished: the next check must not repeat it

    /// <summary>Where sections are kept. Set once the library is open; null: no section can be saved.</summary>
    public ISectionStore? SectionStore { get; set; }

    /// <summary>The section of the loaded song, on or off; null when it has none.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSection), nameof(IsSectionOn))]
    public partial PlaybackSection? Section { get; set; }

    /// <summary>The start and end of the section as written in the menu's boxes; empty with no section.</summary>
    [ObservableProperty]
    public partial string SectionStartText { get; set; } = "";

    [ObservableProperty]
    public partial string SectionEndText { get; set; } = "";

    /// <summary>Why the last edit of the section was refused; null when it was not.</summary>
    [ObservableProperty]
    public partial string? SectionMessage { get; set; }

    partial void OnSectionChanged(PlaybackSection? value)
    {
        SectionStartText = value is null ? "" : SectionTime.Format(value.Start);
        SectionEndText = value is null ? "" : SectionTime.Format(value.End);
        SectionMessage = null;
    }

    public bool HasSection => Section is not null;

    public bool IsSectionOn => Section is { Enabled: true };

    /// <summary>The loaded song can have a section: it is in the library.</summary>
    public bool CanEditSection => SectionStore is not null && _sectionRecording is not null;

    // Where "start over" goes: the section's start while one is on.
    private TimeSpan SectionOrigin => Section is { Enabled: true } section ? section.Start : TimeSpan.Zero;

    // Songs of the library only; a dropped or removed file is not one.
    private bool IsInLibrary(TrackSummary track) =>
        track.Artist != DroppedFileArtist && !_removed.Contains(track.RecordingId) &&
        !track.MediaUri.StartsWith(RoomScheme, StringComparison.Ordinal);

    private async Task<PlaybackSection?> SectionOfAsync(TrackSummary track)
    {
        if (SectionStore is null || !IsInLibrary(track)) return null;

        try
        {
            return await SectionStore.GetSectionAsync(track.RecordingId);
        }
        catch (DbException)
        {
            return null; // a section that cannot be read must not stop the song
        }
    }

    // The section of a song that is now the loaded one.
    private void ApplySection(TrackSummary track, PlaybackSection? section)
    {
        _sectionRecording = _room is null && IsInLibrary(track) ? track.RecordingId : null;
        Section = section;
        OnPropertyChanged(nameof(CanEditSection));
    }

    // For a song that came in by itself (gapless): its section is not known until it is read.
    private async Task LoadSectionAsync(TrackSummary track)
    {
        ApplySection(track, null);
        var section = await SectionOfAsync(track);
        if (CurrentTrack == track) ApplySection(track, section); // not a late answer for a song that has gone
    }

    /// <summary>Marks the start of the section here. False when that makes no usable section.</summary>
    public Task<bool> SetSectionStartAsync(TimeSpan start) =>
        SetSectionAsync(start, Section?.End ?? _player.Duration ?? TimeSpan.Zero);

    /// <summary>Marks the end of the section here. False when that makes no usable section.</summary>
    public Task<bool> SetSectionEndAsync(TimeSpan end) => SetSectionAsync(Section?.Start ?? TimeSpan.Zero, end);

    /// <summary>Sets the section, on unless told otherwise. False (and nothing changes) when it is not usable.</summary>
    public async Task<bool> SetSectionAsync(TimeSpan start, TimeSpan end, bool enabled = true)
    {
        var section = new PlaybackSection(start, end, enabled);
        if (!CanEditSection || !section.IsValid(_player.Duration)) return false;

        Section = section;
        await StoreSectionAsync(section);
        return true;
    }

    /// <summary>Turns the section on or off; it is kept either way.</summary>
    [RelayCommand]
    public async Task ToggleSectionAsync()
    {
        if (Section is not { } section) return;

        Section = section with { Enabled = !section.Enabled };
        await StoreSectionAsync(Section);
    }

    /// <summary>Forgets the section.</summary>
    [RelayCommand]
    public async Task ClearSectionAsync()
    {
        Section = null;
        await StoreSectionAsync(null);
    }

    /// <summary>
    /// Marks the start or the end for a caller outside the section menu (the lyrics). When that makes no usable section it
    /// says so in the player bar, as the menu is not open to say it.
    /// </summary>
    public async Task MarkSectionAsync(bool start, TimeSpan at)
    {
        if (!await (start ? SetSectionStartAsync(at) : SetSectionEndAsync(at))) ErrorMessage = Loc.Get("Section_NotUsable");
    }

    /// <summary>Marks the start or the end of the section at the position now; see <see cref="MarkSectionAsync"/>.</summary>
    public Task MarkSectionHereAsync(bool start) => MarkSectionAsync(start, Rounded(_player.Position));

    [RelayCommand]
    private async Task SetSectionStartHereAsync() =>
        SectionMessage = await SetSectionStartAsync(Rounded(_player.Position)) ? null : Loc.Get("Section_NotUsable");

    [RelayCommand]
    private async Task SetSectionEndHereAsync() =>
        SectionMessage = await SetSectionEndAsync(Rounded(_player.Position)) ? null : Loc.Get("Section_NotUsable");

    /// <summary>Takes the times typed in the menu: an empty start is the beginning, an empty end is the song's end.</summary>
    [RelayCommand]
    private async Task ApplySectionTimesAsync()
    {
        if (SectionStartText.Trim() == "" && SectionEndText.Trim() == "") return; // clearing is the Clear button's job

        var start = SectionStartText.Trim() == "" ? TimeSpan.Zero : SectionTime.Parse(SectionStartText);
        var end = SectionEndText.Trim() == "" ? _player.Duration : SectionTime.Parse(SectionEndText);
        if (start is null || end is null)
        {
            SectionMessage = Loc.Get("Section_BadTime");
            return;
        }

        if (Section is { } same && same.Start == start && same.End == end) return; // only written differently

        SectionMessage = await SetSectionAsync(start.Value, end.Value, Section?.Enabled ?? true)
            ? null
            : Loc.Get("Section_NotUsable");
    }

    // The boxes show 10 ms; a position read from the engine has more digits than anyone can place.
    private static TimeSpan Rounded(TimeSpan time) => TimeSpan.FromMilliseconds(Math.Round(time.TotalMilliseconds / 10) * 10);

    private async Task StoreSectionAsync(PlaybackSection? section)
    {
        if (SectionStore is null || _sectionRecording is not { } id) return;

        try
        {
            if (section is null) await SectionStore.ClearSectionAsync(id);
            else await SectionStore.SetSectionAsync(id, section);
        }
        catch (DbException ex)
        {
            ErrorMessage = Loc.Get("Section_CouldNotSave", ex.Message);
        }
    }

    /// <summary>
    /// Ends the section when playback is at or past its end. Called often (about every 20 ms) while a section is on,
    /// by the view's timer; does nothing otherwise.
    /// </summary>
    public void CheckSection()
    {
        if (_sectionEnding || Section is not { Enabled: true } section || _player.State != PlaybackState.Playing) return;
        if (section.EndsWithSong(_player.Duration)) return; // the song's own end does the same, and keeps gapless
        if (!section.IsOver(_player.Position)) return;

        if (_queue.Repeat == RepeatMode.One)
        {
            LoopSection(section);
            return;
        }

        _sectionEnding = true; // cleared when OnEnded has finished
        OnEnded();
    }

    // Back to the start, on the same file: no reload, so no gap.
    private void LoopSection(PlaybackSection section)
    {
        SeekTo(section.Start);
        if (_player.State != PlaybackState.Playing) _player.Play(); // after the song's own end the player is stopped
    }
}