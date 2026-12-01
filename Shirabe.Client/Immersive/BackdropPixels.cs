namespace Shirabe.Client.Immersive;

/// <summary>
/// Makes a small copy of a cover into the colours behind immersive mode. All on tightly packed 4-byte pixels, blue
/// first. The picture is a few dozen pixels wide: stretched over the window, what is smooth at that size stays smooth.
/// </summary>
public static class BackdropPixels
{
    // The brightest a colour gets, as a share of white, so that white text stays readable on it (the view darkens it further).
    private const double MaxLuma = 0.6;

    private const int BlurPasses = 3; // three box blurs look like a Gaussian one

    /// <summary>Opaque, blurred and held down in brightness.</summary>
    /// <param name="bgra">Straight alpha; what is transparent counts as black.</param>
    public static byte[] Soften(ReadOnlySpan<byte> bgra, int width, int height)
    {
        var pixels = new byte[bgra.Length];
        for (var i = 0; i < bgra.Length; i += 4)
        {
            var alpha = bgra[i + 3] / 255.0;
            for (var channel = 0; channel < 3; channel++)
                pixels[i + channel] = (byte)Math.Round(bgra[i + channel] * alpha);
            pixels[i + 3] = 255;
        }

        var radius = Math.Max(1, Math.Max(width, height) / 8);
        for (var pass = 0; pass < BlurPasses; pass++)
        {
            for (var row = 0; row < height; row++) BlurLine(pixels, row * width * 4, 4, width, radius);
            for (var column = 0; column < width; column++) BlurLine(pixels, column * 4, width * 4, height, radius);
        }

        Dim(pixels);
        return pixels;
    }

    /// <summary>
    /// The same picture fading out from its middle to nothing at its edges, as a soft patch of colour. The colours are
    /// multiplied by the alpha, as drawing wants them.
    /// </summary>
    public static byte[] Feather(ReadOnlySpan<byte> opaque, int width, int height)
    {
        var pixels = opaque.ToArray();
        for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
            {
                // 0 in the middle, 1 on the circle that touches the edges
                var dx = (x + 0.5) / width * 2 - 1;
                var dy = (y + 0.5) / height * 2 - 1;
                var inside = Math.Clamp(1 - Math.Sqrt(dx * dx + dy * dy), 0, 1);
                var alpha = inside * inside * (3 - 2 * inside); // no visible rim, no point in the middle

                var i = (y * width + x) * 4;
                for (var channel = 0; channel < 4; channel++)
                    pixels[i + channel] = (byte)Math.Round(pixels[i + channel] * alpha);
            }

        return pixels;
    }

    // One row or column, each pixel becoming the mean of those within the radius; past an end, the end pixel repeats.
    private static void BlurLine(byte[] pixels, int start, int step, int count, int radius)
    {
        Span<byte> line = stackalloc byte[count];
        for (var channel = 0; channel < 3; channel++)
        {
            for (var i = 0; i < count; i++) line[i] = pixels[start + i * step + channel];

            var sum = 0;
            for (var i = -radius; i <= radius; i++) sum += line[Math.Clamp(i, 0, count - 1)];
            for (var i = 0; i < count; i++)
            {
                pixels[start + i * step + channel] = (byte)((sum + radius) / (2 * radius + 1));
                sum += line[Math.Min(i + radius + 1, count - 1)] - line[Math.Max(i - radius, 0)];
            }
        }
    }

    private static void Dim(byte[] pixels)
    {
        for (var i = 0; i < pixels.Length; i += 4)
        {
            var luma = (0.0722 * pixels[i] + 0.7152 * pixels[i + 1] + 0.2126 * pixels[i + 2]) / 255;
            if (luma <= MaxLuma) continue;

            for (var channel = 0; channel < 3; channel++)
                pixels[i + channel] = (byte)(pixels[i + channel] * MaxLuma / luma);
        }
    }
}