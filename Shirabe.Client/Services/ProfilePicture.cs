using System.Buffers.Binary;

using Avalonia;
using Avalonia.Media.Imaging;

using Shirabe.Rooms;

namespace Shirabe.Client.Services;

/// <summary>The small square picture shown to friends in a room: a PNG of at most 256×256.</summary>
public static class ProfilePicture
{
    public const int Side = 256;

    /// <summary>The middle square of an image file, scaled; null when it cannot be read or stays too big.</summary>
    public static byte[]? Make(string path)
    {
        try
        {
            using var source = new Bitmap(path);
            var (width, height) = (source.Size.Width, source.Size.Height);
            var side = Math.Min(width, height);
            using var target = new RenderTargetBitmap(new PixelSize(Side, Side));
            using (var drawing = target.CreateDrawingContext())
                drawing.DrawImage(source, new Rect((width - side) / 2, (height - side) / 2, side, side),
                    new Rect(0, 0, Side, Side));

            using var png = new MemoryStream();
            target.Save(png, new PngBitmapEncoderOptions());
            return png.Length <= RoomLimits.MaxPictureBytes ? png.ToArray() : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException
                                       or NotSupportedException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>
    /// A PNG no bigger than ours. Pictures come from other computers, and a small file can claim an enormous size
    /// that takes all memory to decode, so this is asked before decoding.
    /// </summary>
    public static bool IsSafe(ReadOnlySpan<byte> image) =>
        image.Length >= 24 && image[..8].SequenceEqual((ReadOnlySpan<byte>)[0x89, 0x50, 0x4E, 0x47, 13, 10, 26, 10]) &&
        BinaryPrimitives.ReadUInt32BigEndian(image[16..]) is > 0 and <= Side &&
        BinaryPrimitives.ReadUInt32BigEndian(image[20..]) is > 0 and <= Side;

    public static Bitmap? Load(byte[]? image)
    {
        if (image is null || !IsSafe(image)) return null;

        try
        {
            using var stream = new MemoryStream(image);
            return new Bitmap(stream);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or InvalidOperationException)
        {
            return null;
        }
    }
}