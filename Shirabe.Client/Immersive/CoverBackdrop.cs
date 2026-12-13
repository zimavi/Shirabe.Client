using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Immutable;

using Shirabe.Client.Services;
using Shirabe.Core.Playback;

using SkiaSharp;

namespace Shirabe.Client.Immersive;

/// <summary>
/// The background of immersive mode: the colours of the cover, flowing while the song plays and swelling
/// with its sound, one song's dissolving into the next one's. Without a cover, a still glow of the accent colour. Nothing moves with "Reduce motion"
/// on, and no frames are asked for while there is nothing to move.
/// </summary>
public sealed class CoverBackdrop : Control
{
    public static readonly StyledProperty<string?> ArtworkPathProperty =
        AvaloniaProperty.Register<CoverBackdrop, string?>(nameof(ArtworkPath));

    public static readonly StyledProperty<IBrush?> AccentProperty =
        AvaloniaProperty.Register<CoverBackdrop, IBrush?>(nameof(Accent));

    public static readonly StyledProperty<bool> IsActiveProperty =
        AvaloniaProperty.Register<CoverBackdrop, bool>(nameof(IsActive));

    public static readonly StyledProperty<bool> IsDriftingProperty =
        AvaloniaProperty.Register<CoverBackdrop, bool>(nameof(IsDrifting));

    public static readonly StyledProperty<IAudioLevels?> LevelsProperty =
        AvaloniaProperty.Register<CoverBackdrop, IAudioLevels?>(nameof(Levels));

    public static readonly StyledProperty<ImmersiveReaction> ReactionProperty =
        AvaloniaProperty.Register<CoverBackdrop, ImmersiveReaction>(nameof(Reaction));

    private const int PictureWidth = 64;
    private const double FadeSeconds = 0.8;

    // Slow movement does not need every display frame.
    private static readonly TimeSpan Step = TimeSpan.FromSeconds(1.0 / 30);
    private static readonly TimeSpan Tolerance = TimeSpan.FromMilliseconds(4); // display frames are not exact
    private static readonly TimeSpan LongestStep = TimeSpan.FromMilliseconds(100); // after a stall, no leap

    private static readonly IBrush Shade = new ImmutableSolidColorBrush(Colors.Black, 0.5);

    private static readonly IBrush Glow = new RadialGradientBrush
    {
        Center = new RelativePoint(0.25, 0.35, RelativeUnit.Relative),
        GradientOrigin = new RelativePoint(0.25, 0.35, RelativeUnit.Relative),
        RadiusX = new RelativeScalar(0.8, RelativeUnit.Relative),
        RadiusY = new RelativeScalar(0.8, RelativeUnit.Relative),
        GradientStops = [new GradientStop(Colors.Black, 0), new GradientStop(Colors.Transparent, 1)],
    }.ToImmutable();

    // shortcut: old pictures are left to the finalizer, so that none is disposed while the render thread draws it.
    private SKImage? _picture; // null: no cover
    private SKImage? _before; // dissolving away
    private string? _shownPath;
    private double _fade = 1; // how far the dissolve is
    private double _drifted; // seconds
    private BackdropReaction _swelling = new();
    private TopLevel? _topLevel;
    private TimeSpan? _lastStep;
    private bool _frameRequested;
    private bool _wasActive;

    public CoverBackdrop()
    {
        ClipToBounds = true;
        IsHitTestVisible = false;
    }

    public string? ArtworkPath
    {
        get => GetValue(ArtworkPathProperty);
        set => SetValue(ArtworkPathProperty, value);
    }

    /// <summary>The colour of the glow that stands in for a cover.</summary>
    public IBrush? Accent
    {
        get => GetValue(AccentProperty);
        set => SetValue(AccentProperty, value);
    }

    /// <summary>It can be seen. Until then it loads and moves nothing.</summary>
    public bool IsActive
    {
        get => GetValue(IsActiveProperty);
        set => SetValue(IsActiveProperty, value);
    }

    public bool IsDrifting
    {
        get => GetValue(IsDriftingProperty);
        set => SetValue(IsDriftingProperty, value);
    }

    /// <summary>Says how loud the song is. Null: nothing moves to the sound.</summary>
    public IAudioLevels? Levels
    {
        get => GetValue(LevelsProperty);
        set => SetValue(LevelsProperty, value);
    }

    public ImmersiveReaction Reaction
    {
        get => GetValue(ReactionProperty);
        set => SetValue(ReactionProperty, value);
    }

    private bool IsListening => IsDrifting && Levels is not null && Reaction != ImmersiveReaction.Off;

    private bool HasMotion => _topLevel?.Classes.Contains("motion") == true;

    /// <summary>Something is moving that can be seen.</summary>
    public bool NeedsFrames =>
        IsActive && HasMotion
        && (_fade < 1 || !_swelling.IsSettled || IsListening || (IsDrifting && _picture is not null))
        && _topLevel is { IsVisible: true } and not Window { WindowState: WindowState.Minimized };

    public override void Render(DrawingContext context)
    {
        var bounds = new Rect(Bounds.Size);
        var shown = _picture is null ? 0 : _fade; // how much of the window the new picture covers
        var left = _before is null ? 0 : _picture is null ? 1 - _fade : 1;

        // The glow is behind: it shows where no picture is, or not wholly.
        if (Math.Max(shown, left) < 1 && Accent is { } accent)
            using (context.PushOpacity((1 - Math.Max(shown, left)) * (0.3 + 0.15 * _swelling.Swell.Bass)))
            using (context.PushOpacityMask(Glow, bounds))
                context.FillRectangle(accent, bounds);

        if (_before is not null) context.Custom(FluidBackdrop.Operation(bounds, _before, _drifted, _swelling.Swell, left));
        if (_picture is not null) context.Custom(FluidBackdrop.Operation(bounds, _picture, _drifted, _swelling.Swell, shown));

        if (Math.Max(shown, left) is > 0 and var covered)
            using (context.PushOpacity(covered))
                context.FillRectangle(Shade, bounds);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _topLevel = TopLevel.GetTopLevel(this);
        if (_topLevel is not null) _topLevel.PropertyChanged += OnTopLevelChanged;
        Update();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        if (_topLevel is not null) _topLevel.PropertyChanged -= OnTopLevelChanged;
        _topLevel = null;
        if (Levels is { } levels) levels.Metering = false;
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ArtworkPathProperty || change.Property == IsActiveProperty
                                                   || change.Property == IsDriftingProperty
                                                   || change.Property == ReactionProperty)
            Update();
        else if (change.Property == LevelsProperty)
        {
            if (change.OldValue is IAudioLevels before) before.Metering = false;
            Update();
        }
        else if (change.Property == AccentProperty) InvalidateVisual();
    }

    private void OnTopLevelChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == IsVisibleProperty || e.Property == Window.WindowStateProperty) RequestFrame();
    }

    private void Update()
    {
        if (IsActive && ArtworkPath != _shownPath)
        {
            _shownPath = ArtworkPath;
            _before = _picture;
            _picture = Load(ArtworkPath);

            // A dissolve only from something the person was looking at.
            _fade = _wasActive && HasMotion ? 0 : 1;
            if (_fade >= 1) _before = null;
            InvalidateVisual();
        }

        _wasActive = IsActive;
        if (!IsActive) _swelling = new BackdropReaction(); // no old swell when it is seen again
        RequestFrame();
    }

    // Frames come from the display, as for the snow; none are asked for while nothing moves.
    private void RequestFrame()
    {
        var needed = NeedsFrames;
        // Measured only while something moves to it.
        if (Levels is { } levels) levels.Metering = needed && IsListening;

        if (!needed)
        {
            _lastStep = null;
            return;
        }

        if (_frameRequested) return;

        _frameRequested = true;
        _topLevel!.RequestAnimationFrame(OnFrame);
    }

    private void OnFrame(TimeSpan time)
    {
        _frameRequested = false;
        if (NeedsFrames)
        {
            var elapsed = time - (_lastStep ?? time);
            if (_lastStep is null || elapsed >= Step - Tolerance)
            {
                _lastStep = time;
                var seconds = (elapsed < LongestStep ? elapsed : LongestStep).TotalSeconds;
                _swelling.Advance(Levels?.TakeLevels() ?? default, seconds, Reaction);
                // The middle of the sound hurries the flow; added up, so that a change of pace never jumps.
                if (IsDrifting) _drifted += seconds * (1 + 1.5 * _swelling.Swell.Mid);
                _fade = Math.Min(1, _fade + seconds / FadeSeconds);
                if (_fade >= 1) _before = null;
                InvalidateVisual();
            }
        }

        RequestFrame();
    }

    private static SKImage? Load(string? path)
    {
        // Not disposed: the cache owns it and hands the same one out again.
        if (ArtworkBitmaps.Load(path, PictureWidth) is not { } cover) return null;

        var size = cover.PixelSize;
        var soft = BackdropPixels.Soften(BitmapPixels.CopyBgra(cover), size.Width, size.Height);
        return SKImage.FromPixelCopy(new SKImageInfo(size.Width, size.Height, SKColorType.Bgra8888, SKAlphaType.Premul),
            soft);
    }
}