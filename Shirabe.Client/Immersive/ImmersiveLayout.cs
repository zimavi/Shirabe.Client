namespace Shirabe.Client.Immersive;

/// <summary>How immersive mode grows with its window. The controls keep their size; the cover and the lyrics do not.</summary>
public static class ImmersiveLayout
{
    /// <summary>The widest the cover and the controls under it get in a view this high.</summary>
    public static double NowPlayingWidth(double viewHeight) => Math.Clamp(viewHeight * 0.62, 520, 1024);

    /// <summary>The lyrics text size for a panel this large: by its height, but never so large that lines only wrap.</summary>
    public static double LyricsTextSize(double width, double height) =>
        Math.Clamp(Math.Min(height / 22, width / 21), 18, 96);
}