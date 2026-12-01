using Shirabe.Client.Immersive;

using Xunit;

namespace Shirabe.Tests;

public class BackdropPixelsTests
{
    private static byte[] Filled(int width, int height, byte b, byte g, byte r, byte a = 255) =>
        [.. Enumerable.Range(0, width * height).SelectMany(_ => new[] { b, g, r, a })];

    private static byte[] At(byte[] pixels, int width, int x, int y) => pixels[((y * width + x) * 4)..][..4];

    [Fact]
    public void One_colour_stays_that_colour_up_to_the_edges()
    {
        var soft = BackdropPixels.Soften(Filled(16, 12, 40, 80, 120), 16, 12);

        Assert.Equal(Filled(16, 12, 40, 80, 120), soft);
    }

    [Fact]
    public void A_sharp_edge_is_blurred_both_ways()
    {
        var pixels = Filled(32, 32, 0, 0, 0);
        for (var y = 0; y < 16; y++)
            for (var x = 0; x < 16; x++)
                pixels[(y * 32 + x) * 4 + 2] = 200; // a red quarter

        var soft = BackdropPixels.Soften(pixels, 32, 32);

        Assert.InRange(At(soft, 32, 16, 4)[2], 40, 160); // across the upright edge
        Assert.InRange(At(soft, 32, 4, 16)[2], 40, 160); // across the level one
        Assert.True(At(soft, 32, 0, 0)[2] > 180);
        Assert.True(At(soft, 32, 31, 31)[2] < 20);
    }

    [Fact]
    public void What_is_bright_is_held_down_and_what_is_transparent_is_black()
    {
        var white = BackdropPixels.Soften(Filled(8, 8, 255, 255, 255), 8, 8);
        var clear = BackdropPixels.Soften(Filled(8, 8, 255, 255, 255, a: 0), 8, 8);

        Assert.Equal(new byte[] { 153, 153, 153, 255 }, At(white, 8, 3, 3)); // 60% of white
        Assert.Equal(new byte[] { 0, 0, 0, 255 }, At(clear, 8, 3, 3));
    }

    [Fact]
    public void A_patch_is_whole_in_the_middle_and_gone_at_the_edges()
    {
        var patch = BackdropPixels.Feather(Filled(33, 33, 100, 100, 100), 33, 33);

        Assert.Equal(new byte[] { 100, 100, 100, 255 }, At(patch, 33, 16, 16));
        Assert.InRange(At(patch, 33, 0, 16)[3], 0, 2);
        Assert.Equal(new byte[4], At(patch, 33, 32, 32));

        var between = At(patch, 33, 8, 16);
        Assert.InRange(between[3], 1, 254);
        Assert.True(between[0] <= between[3]); // colour multiplied by alpha
    }
}