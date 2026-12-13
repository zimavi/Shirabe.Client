using Shirabe.Client.Immersive;

using SkiaSharp;

using Xunit;

namespace Shirabe.Tests;

public class FluidBackdropTests
{
    // Red on the left, blue on the right.
    private static SKImage Cover()
    {
        using var bitmap = new SKBitmap(64, 64);
        using (var canvas = new SKCanvas(bitmap))
        {
            canvas.Clear(SKColors.Blue);
            using var red = new SKPaint { Color = SKColors.Red };
            canvas.DrawRect(0, 0, 32, 64, red);
        }

        return SKImage.FromBitmap(bitmap);
    }

    private static SKColor[] Paint(double time, double opacity = 1)
    {
        using var cover = Cover();
        using var bitmap = new SKBitmap(640, 360);
        using (var canvas = new SKCanvas(bitmap))
        {
            canvas.Clear(SKColors.Black);
            FluidBackdrop.Paint(canvas, null, cover, 640, 360, time, opacity);
        }

        return bitmap.Pixels;
    }

    [Fact]
    public void The_covers_colours_fill_the_whole_picture_and_move_with_time()
    {
        var start = Paint(0);
        var later = Paint(5);

        Assert.All(start, colour => Assert.InRange(colour.Red + colour.Blue, 200, 260)); // nothing left black
        Assert.All(start, colour => Assert.InRange(colour.Green, 0, 5));
        Assert.Contains(start, colour => colour.Red > 200);
        Assert.Contains(start, colour => colour.Blue > 200);
        Assert.NotEqual(start, later);
    }

    [Fact]
    public void It_can_be_drawn_in_part()
    {
        Assert.All(Paint(0, opacity: 0), colour => Assert.Equal(SKColors.Black, colour));
        Assert.All(Paint(0, opacity: 0.5), colour => Assert.InRange(colour.Red + colour.Blue, 100, 130));
    }
}