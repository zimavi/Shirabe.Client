using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

using Shirabe.Client.Services;

namespace Shirabe.Client.Views;

public partial class MiniPlayerWindow : Window
{
    private readonly AppSettings _settings;
    private readonly Action _expand;

    // For the XAML loader and the previewer only.
    public MiniPlayerWindow() : this(new AppSettings(), () => { })
    {
    }

    /// <param name="expand">Back to the main window.</param>
    public MiniPlayerWindow(AppSettings settings, Action expand)
    {
        _settings = settings;
        _expand = expand;
        InitializeComponent();
        ApplyPin();
    }

    // There is no title bar: an empty part of the window moves it. Buttons and sliders take their own presses.
    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);

        // Not from a popup of this window (the volume), whose events come through here too.
        if (!e.Handled && e.GetCurrentPoint(this).Properties.IsLeftButtonPressed
                       && e.Source is Visual source && GetTopLevel(source) == this)
            BeginMoveDrag(e);
    }

    private void OnPin(object? sender, RoutedEventArgs e)
    {
        _settings.MiniPlayerPinned = !_settings.MiniPlayerPinned;
        ApplyPin();
    }

    private void ApplyPin()
    {
        Topmost = _settings.MiniPlayerPinned;
        PinButton.Classes.Set("active", _settings.MiniPlayerPinned);
    }

    private void OnExpand(object? sender, RoutedEventArgs e) => _expand();

    private void OnClose(object? sender, RoutedEventArgs e) => Close();
}