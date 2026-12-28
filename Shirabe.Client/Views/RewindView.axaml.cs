using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Threading;

using Shirabe.Client.ViewModels;

namespace Shirabe.Client.Views;

public partial class RewindView : UserControl
{
    public RewindView()
    {
        InitializeComponent();
        // The focus was in the slides that just closed: give it back.
        Page.PropertyChanged += (_, e) =>
        {
            if (e.Property == IsEnabledProperty && Page.IsEnabled && IsLoaded)
                Dispatcher.UIThread.Post(() => PlayStory.Focus());
        };
    }

    /// <summary>Writes the summary card as a PNG, at twice its size so that it stays sharp when shared.</summary>
    public void SaveCard(string path)
    {
        UpdateLayout(); // the card may not have caught up with the period just chosen
        var size = new PixelSize((int)Card.Width * 2, (int)Card.Height * 2);
        using var picture = new RenderTargetBitmap(size, new Vector(192, 192));
        picture.Render(Card);
        picture.Save(path, new PngBitmapEncoderOptions());
    }

    private async void OnSaveClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is RewindViewModel viewModel) await viewModel.SaveImageAsync(SaveCard);
    }
}