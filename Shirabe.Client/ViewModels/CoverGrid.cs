namespace Shirabe.Client.ViewModels;

/// <summary>The sizes of a grid of cover tiles (albums, artists).</summary>
public static class CoverGrid
{
    public const double MinCover = 160;
    private const double TilePadding = 16; // around the cover, both sides together
    private const double TileGap = 8;

    /// <summary>Fills a grid this wide: as many columns as fit, the covers stretched over what is left.</summary>
    public static (int Columns, double CoverSize) Fit(double width)
    {
        var columns = Math.Max(1, (int)((width + TileGap) / (MinCover + TilePadding + TileGap)));
        return (columns, Math.Max(1, Math.Floor((width - TileGap * (columns - 1)) / columns) - TilePadding));
    }
}