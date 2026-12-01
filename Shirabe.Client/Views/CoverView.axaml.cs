using Avalonia;
using Avalonia.Controls;

using Shirabe.Client.Services;

namespace Shirabe.Client.Views;

public partial class CoverView : UserControl
{
    public static readonly StyledProperty<string?> ArtworkPathProperty =
        AvaloniaProperty.Register<CoverView, string?>(nameof(ArtworkPath));

    public static readonly StyledProperty<int> DecodeWidthProperty =
        AvaloniaProperty.Register<CoverView, int>(nameof(DecodeWidth));

    public CoverView()
    {
        InitializeComponent();
        Refresh();
    }

    /// <summary>Full path of the image file; null shows the placeholder.</summary>
    public string? ArtworkPath
    {
        get => GetValue(ArtworkPathProperty);
        set => SetValue(ArtworkPathProperty, value);
    }

    /// <summary>The width the picture is decoded at, for a cover shown larger than its Width (in a Viewbox); 0 decides by Width.</summary>
    public int DecodeWidth
    {
        get => GetValue(DecodeWidthProperty);
        set => SetValue(DecodeWidthProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        // Width is also set while the XAML loads, before the named parts exist.
        if (Picture is not null && (change.Property == ArtworkPathProperty || change.Property == WidthProperty
                                                                          || change.Property == DecodeWidthProperty))
            Refresh();
    }

    private void Refresh()
    {
        var size = double.IsNaN(Width) ? 56 : Width;
        Placeholder.Width = Placeholder.Height = Math.Round(size * 0.43);

        // One decode width for all large covers: the album grid stretches them, and every new width would decode again.
        var decoded = DecodeWidth > 0 ? DecodeWidth : size < 100 ? (int)(size * 2) : 384;
        var picture = ArtworkBitmaps.Load(ArtworkPath, decoded);
        Picture.Source = picture;
        Placeholder.IsVisible = picture is null;
    }
}