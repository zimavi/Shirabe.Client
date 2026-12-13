using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

using Shirabe.Client.Services;

namespace Shirabe.Client.Views;

/// <summary>
/// The wash on a banner in the colour of the cover it shows. With no cover, or one without a real colour, the style's
/// brush stays.
/// </summary>
public sealed class BannerTint : Border
{
    public static readonly StyledProperty<string?> ArtworkPathProperty =
        AvaloniaProperty.Register<BannerTint, string?>(nameof(ArtworkPath));

    /// <summary>Full path of the cover's image file.</summary>
    public string? ArtworkPath
    {
        get => GetValue(ArtworkPathProperty);
        set => SetValue(ArtworkPathProperty, value);
    }

    protected override Type StyleKeyOverride => typeof(Border);

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property != ArtworkPathProperty) return;

        var cover = ArtworkBitmaps.Load(ArtworkPath, 48); // as small as the accent reads it
        if (cover is not null && CoverAccent.FromBitmap(cover) is { } colour)
            Background = new SolidColorBrush(colour);
        else
            ClearValue(BackgroundProperty);
    }
}