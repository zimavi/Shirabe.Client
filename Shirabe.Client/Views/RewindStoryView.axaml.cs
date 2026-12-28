using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Threading;

using Shirabe.Client.ViewModels;

namespace Shirabe.Client.Views;

public partial class RewindStoryView : UserControl
{
    private static readonly TimeSpan Step = TimeSpan.FromMilliseconds(50);

    private readonly DispatcherTimer _timer = new() { Interval = Step };

    public RewindStoryView()
    {
        InitializeComponent();
        _timer.Tick += (_, _) => Story?.Tick(Step);
        Stage.PointerReleased += (_, e) =>
        {
            if (e.InitialPressMouseButton != MouseButton.Left) return;
            var back = e.GetPosition(Stage).X < Stage.Bounds.Width / 3;
            (back ? Story?.PreviousCommand : Story?.NextCommand)?.Execute(null);
        };
        Loaded += (_, _) =>
        {
            _timer.Start();
            // So that Space pauses, or goes on when nothing moves by itself.
            (Story is { CanAutoAdvance: true } ? (Control)PauseButton : NextButton).Focus();
        };
        Unloaded += (_, _) => _timer.Stop();
    }

    private RewindStoryViewModel? Story => DataContext as RewindStoryViewModel;

    /// <summary>Writes the slide as a 1920x1080 PNG. Covers load at once, so it can be taken straight away.</summary>
    public void SaveSlide(RewindSlide slide, string path)
    {
        var view = new RewindSlideView { DataContext = slide };
        Easel.Children.Add(view);
        try
        {
            UpdateLayout();
            using var picture = new RenderTargetBitmap(new PixelSize(1920, 1080), new Vector(192, 192));
            picture.Render(view);
            picture.Save(path, new PngBitmapEncoderOptions());
        }
        finally
        {
            Easel.Children.Remove(view);
        }
    }

    private async void OnSaveSlideClick(object? sender, RoutedEventArgs e)
    {
        if (Story is { } story) await story.SaveSlideAsync(SaveSlide);
    }

    private async void OnSaveAllClick(object? sender, RoutedEventArgs e)
    {
        if (Story is { } story) await story.SaveAllAsync(SaveSlide);
    }

    // Before the window's shortcuts, which would seek in the song playing.
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || e.KeyModifiers != KeyModifiers.None || e.Key is not (Key.Left or Key.Right)) return;

        var command = e.Key == Key.Left ? Story?.PreviousCommand : Story?.NextCommand;
        if (command?.CanExecute(null) == true) command.Execute(null);
        e.Handled = true;
    }
}