namespace Shirabe.Client.Immersive;

/// <summary>How immersive mode grows with its window. The controls keep their size; the cover and the lyrics do not.</summary>
public static class ImmersiveLayout
{
    /// <summary>The widest the cover and the controls under it get in a view this high.</summary>
    public static double NowPlayingWidth(double viewHeight) => Math.Clamp(viewHeight * 0.62, 520, 1024);

    /// <summary>
    /// How far down the cover and the title move while the controls under them are out of sight, so that what is left
    /// stands in the middle of the window.
    /// </summary>
    /// <param name="controlsHeight">The room the hidden controls keep under the title.</param>
    /// <param name="offCentre">How far below the window's middle the view centres its content, for the title bar.</param>
    public static double IdleShift(double controlsHeight, double offCentre) =>
        Math.Max(0, controlsHeight / 2 - offCentre);

    /// <summary>The lyrics text size for a panel this large: by its height, but never so large that lines only wrap.</summary>
    public static double LyricsTextSize(double width, double height) =>
        Math.Clamp(Math.Min(height / 22, width / 21), 18, 96);
}