using System.Runtime.InteropServices;

using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Media.Immutable;
using Avalonia.Platform;

using Shirabe.Client.Services;

namespace Shirabe.Client.Immersive;

/// <summary>
/// The background of immersive mode: the colours of the cover, drifting slowly while the song plays, one song's
/// dissolving into the next one's. Without a cover, a still glow of the accent colour. Nothing moves with "Reduce motion"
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

    private const int PictureWidth = 64;
    private const double FadeSeconds = 0.8;

    // Slow movement does not need every display frame.
    private static readonly TimeSpan Step = TimeSpan.FromSeconds(1.0 / 30);
    private static readonly TimeSpan Tolerance = TimeSpan.FromMilliseconds(4); // display frames are not exact
    private static readonly TimeSpan LongestStep = TimeSpan.FromMilliseconds(100); // after a stall, no leap

    // The patches over the base: how large and how far from the middle (shares of the window's diagonal), how long a
    // round takes (negative goes the other way) and where it starts, in turns.
    private static readonly (double Size, double Orbit, double Seconds, double Start)[] Patches =
    [
        (0.85, 0.22, 47, 0.55),
        (0.65, 0.28, -34, 0.05),
    ];

    private const double BaseSeconds = 90;

    private static readonly IBrush Shade = new ImmutableSolidColorBrush(Colors.Black, 0.5);

    private static readonly IBrush Glow = new RadialGradientBrush
    {
        Center = new RelativePoint(0.25, 0.35, RelativeUnit.Relative),
        GradientOrigin = new RelativePoint(0.25, 0.35, RelativeUnit.Relative),
        RadiusX = new RelativeScalar(0.8, RelativeUnit.Relative),
        RadiusY = new RelativeScalar(0.8, RelativeUnit.Relative),
        GradientStops = [new GradientStop(Colors.Black, 0), new GradientStop(Colors.Transparent, 1)],
    }.ToImmutable();

    private Picture? _picture; // null: no cover
    private Picture? _before; // dissolving away
    private string? _shownPath;
    private double _fade = 1; // how far the dissolve is
    private double _drifted; // seconds
    private TopLevel? _topLevel;
    private TimeSpan? _lastStep;
    private bool _frameRequested;
    private bool _wasActive;

    public CoverBackdrop()
    {
        ClipToBounds = true;
        IsHitTestVisible = false;
        RenderOptions.SetBitmapInterpolationMode(this, BitmapInterpolationMode.MediumQuality);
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

    private bool HasMotion => _topLevel?.Classes.Contains("motion") == true;

    /// <summary>Something is moving that can be seen.</summary>
    public bool NeedsFrames =>
        IsActive && HasMotion && (_fade < 1 || (IsDrifting && _picture is not null))
        && _topLevel is { IsVisible: true } and not Window { WindowState: WindowState.Minimized };

    public override void Render(DrawingContext context)
    {
        var bounds = new Rect(Bounds.Size);
        var shown = _picture is null ? 0 : _fade; // how much of the window the new picture covers
        var left = _before is null ? 0 : _picture is null ? 1 - _fade : 1;

        // The glow is behind: it shows where no picture is, or not wholly.
        if (Math.Max(shown, left) < 1 && Accent is { } accent)
            using (context.PushOpacity((1 - Math.Max(shown, left)) * 0.3))
            using (context.PushOpacityMask(Glow, bounds))
                context.FillRectangle(accent, bounds);

        if (_before is not null) Draw(context, _before, left);
        if (_picture is not null) Draw(context, _picture, shown);

        if (Math.Max(shown, left) is > 0 and var covered)
            using (context.PushOpacity(covered))
                context.FillRectangle(Shade, bounds);
    }

    private void Draw(DrawingContext context, Picture picture, double opacity)
    {
        var middle = new Point(Bounds.Width / 2, Bounds.Height / 2);
        // A square as wide as the diagonal covers the window however it is turned.
        var diagonal = Math.Sqrt(Bounds.Width * Bounds.Width + Bounds.Height * Bounds.Height);

        using var _ = context.PushOpacity(opacity);
        Place(context, picture.Base, middle, diagonal, _drifted / BaseSeconds);
        foreach (var (size, orbit, seconds, start) in Patches)
        {
            var turn = start + _drifted / seconds;
            var angle = turn * Math.Tau;
            var centre = middle + new Point(Math.Cos(angle), Math.Sin(angle)) * (orbit * diagonal);
            Place(context, picture.Patch, centre, size * diagonal, -turn);
        }
    }

    private static void Place(DrawingContext context, Bitmap bitmap, Point centre, double side, double turns)
    {
        using var _ = context.PushTransform(Matrix.CreateRotation(turns * Math.Tau) *
                                            Matrix.CreateTranslation(centre.X, centre.Y));
        context.DrawImage(bitmap, new Rect(-side / 2, -side / 2, side, side));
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
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ArtworkPathProperty || change.Property == IsActiveProperty
                                                   || change.Property == IsDriftingProperty)
            Update();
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
            _before?.Dispose();
            _before = _picture;
            _picture = Picture.Load(ArtworkPath);

            // A dissolve only from something the person was looking at.
            _fade = _wasActive && HasMotion ? 0 : 1;
            if (_fade >= 1) DropBefore();
            InvalidateVisual();
        }

        _wasActive = IsActive;
        RequestFrame();
    }

    private void DropBefore()
    {
        _before?.Dispose();
        _before = null;
    }

    // Frames come from the display, as for the snow; none are asked for while nothing moves.
    private void RequestFrame()
    {
        if (!NeedsFrames)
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
                if (IsDrifting) _drifted += seconds;
                _fade = Math.Min(1, _fade + seconds / FadeSeconds);
                if (_fade >= 1) DropBefore();
                InvalidateVisual();
            }
        }

        RequestFrame();
    }

    private sealed record Picture(Bitmap Base, Bitmap Patch) : IDisposable
    {
        public static Picture? Load(string? path)
        {
            if (ArtworkBitmaps.Load(path, PictureWidth) is not { } cover) return null;

            var size = cover.PixelSize;
            var soft = BackdropPixels.Soften(BitmapPixels.CopyBgra(cover), size.Width, size.Height);
            return new Picture(ToBitmap(soft, size),
                ToBitmap(BackdropPixels.Feather(soft, size.Width, size.Height), size));
        }

        public void Dispose()
        {
            Base.Dispose();
            Patch.Dispose();
        }

        private static WriteableBitmap ToBitmap(byte[] bgra, PixelSize size)
        {
            var bitmap = new WriteableBitmap(size, new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
            using var frame = bitmap.Lock();
            for (var row = 0; row < size.Height; row++)
                Marshal.Copy(bgra, row * size.Width * 4, frame.Address + row * frame.RowBytes, size.Width * 4);

            return bitmap;
        }
    }
}