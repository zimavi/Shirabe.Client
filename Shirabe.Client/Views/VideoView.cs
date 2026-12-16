using System.Runtime.InteropServices;

using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

using Shirabe.Core.Playback;

namespace Shirabe.Client.Views;

/// <summary>Draws the pictures of an <see cref="IVideoPlayer"/>, whole, with black bars around them.</summary>
public sealed class VideoView : Control
{
    public static readonly StyledProperty<IVideoPlayer?> PlayerProperty =
        AvaloniaProperty.Register<VideoView, IVideoPlayer?>(nameof(Player));

    public static readonly StyledProperty<bool> IsRunningProperty =
        AvaloniaProperty.Register<VideoView, bool>(nameof(IsRunning));

    private WriteableBitmap? _picture;
    private byte[] _pixels = [];
    private bool _frameRequested;

    public IVideoPlayer? Player
    {
        get => GetValue(PlayerProperty);
        set => SetValue(PlayerProperty, value);
    }

    /// <summary>Pictures are fetched once per frame of the display. Stopping forgets the last one.</summary>
    public bool IsRunning
    {
        get => GetValue(IsRunningProperty);
        set => SetValue(IsRunningProperty, value);
    }

    /// <summary>The largest rectangle of the picture's shape inside the area, in its middle.</summary>
    public static Rect Fit(Size picture, Size area)
    {
        if (picture.Width <= 0 || picture.Height <= 0) return default;

        var size = picture * Math.Min(area.Width / picture.Width, area.Height / picture.Height);
        return new Rect((area.Width - size.Width) / 2, (area.Height - size.Height) / 2, size.Width, size.Height);
    }

    public override void Render(DrawingContext context)
    {
        context.FillRectangle(Brushes.Black, new Rect(Bounds.Size));
        if (_picture is not { } picture || Player?.Video is not { } video) return;

        var shape = new Size(picture.PixelSize.Width * video.PixelAspect, picture.PixelSize.Height);
        context.DrawImage(picture, new Rect(picture.Size), Fit(shape, Bounds.Size));
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property != IsRunningProperty && change.Property != PlayerProperty) return;

        if (!IsRunning) Forget(); // the next video must not start with this one's picture
        RequestFrame();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        RequestFrame();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        Forget();
    }

    private void RequestFrame()
    {
        if (_frameRequested || !IsRunning || TopLevel.GetTopLevel(this) is not { } top) return;

        _frameRequested = true;
        top.RequestAnimationFrame(OnFrame);
    }

    private void OnFrame(TimeSpan time)
    {
        _frameRequested = false;
        if (!IsRunning || TopLevel.GetTopLevel(this) is null) return;

        TakeFrame();
        RequestFrame();
    }

    /// <summary>Takes the picture that is due, if there is a newer one.</summary>
    public void TakeFrame()
    {
        using var frame = Player?.TryGetFrame();
        if (frame is null) return;

        var size = new PixelSize(frame.Width, frame.Height);
        if (_picture?.PixelSize != size)
        {
            Forget();
            _picture = new WriteableBitmap(size, new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Opaque);
        }

        // By way of a buffer of our own: a span cannot be copied to the bitmap's address without unsafe code.
        var length = frame.Stride * frame.Height;
        if (_pixels.Length < length) _pixels = new byte[length];
        frame.Pixels[..length].CopyTo(_pixels);

        using (var locked = _picture.Lock())
        {
            for (var row = 0; row < frame.Height; row++)
                Marshal.Copy(_pixels, row * frame.Stride, locked.Address + row * locked.RowBytes, frame.Width * 4);
        }

        InvalidateVisual();
    }

    private void Forget()
    {
        _picture?.Dispose();
        _picture = null;
        _pixels = [];
        InvalidateVisual();
    }
}