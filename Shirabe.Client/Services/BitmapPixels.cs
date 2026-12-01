using System.Runtime.InteropServices;

using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace Shirabe.Client.Services;

/// <summary>Gets at the pixels of a picture.</summary>
public static class BitmapPixels
{
    /// <summary>Tightly packed 4-byte pixels, blue first, colours not multiplied by the alpha.</summary>
    public static byte[] CopyBgra(Bitmap bitmap)
    {
        using var copy = new WriteableBitmap(bitmap.PixelSize, new Vector(96, 96), PixelFormat.Bgra8888,
            AlphaFormat.Unpremul);
        using var frame = copy.Lock();
        bitmap.CopyPixels(frame);

        var width = bitmap.PixelSize.Width * 4;
        var pixels = new byte[width * bitmap.PixelSize.Height];
        for (var row = 0; row < bitmap.PixelSize.Height; row++)
            Marshal.Copy(frame.Address + row * frame.RowBytes, pixels, row * width, width);

        return pixels;
    }
}