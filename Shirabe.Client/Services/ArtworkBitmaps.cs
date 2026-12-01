using Avalonia.Media.Imaging;

namespace Shirabe.Client.Services;

/// <summary>
/// Loads cover images from the artwork cache, decoded at the size they are shown at (a 3000 px cover would
/// otherwise cost tens of megabytes per row). UI thread only: it is called from controls and not thread safe.
/// </summary>
public static class ArtworkBitmaps
{
    private const int MaxCached = 300;

    // Full-window covers take megabytes each, so they are kept apart and only a few of them.
    private const int LargeWidth = 512;
    private const int MaxCachedLarge = 2;

    private static readonly Dictionary<(string Path, int Width), Bitmap?> Cache = [];
    private static readonly Dictionary<(string Path, int Width), Bitmap?> LargeCache = [];

    /// <returns>The image, or null when there is no path, or the file is missing or not a readable image.</returns>
    public static Bitmap? Load(string? path, int width)
    {
        if (path is null) return null;

        var key = (path, width);
        var (cache, limit) = width > LargeWidth ? (LargeCache, MaxCachedLarge) : (Cache, MaxCached);
        if (cache.TryGetValue(key, out var cached)) return cached;

        Bitmap? bitmap = null;
        try
        {
            using var stream = File.OpenRead(path);
            bitmap = Bitmap.DecodeToWidth(stream, width, BitmapInterpolationMode.HighQuality);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException
                                       or NotSupportedException)
        {
            // A cover that is gone or damaged just means "no cover".
        }

        // Simple bound on memory. Bitmaps still shown stay alive through their controls.
        if (cache.Count >= limit) cache.Clear();
        cache[key] = bitmap;
        return bitmap;
    }
}