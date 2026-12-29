using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;

using Shirabe.Client.Christmas;
using Shirabe.Client.Immersive;
using Shirabe.Client.Services;
using Shirabe.Client.ViewModels;

namespace Shirabe.Client.Views;

public partial class MainView : UserControl
{
    private readonly DispatcherTimer _positionTimer = new() { Interval = TimeSpan.FromMilliseconds(100) };

    // Finer than the position timer, so that the end of a section is not overshot by up to 100 ms. Runs only while one is on.
    private readonly DispatcherTimer _sectionTimer = new() { Interval = TimeSpan.FromMilliseconds(20) };
    private TopLevel? _topLevel;

    public MainView()
    {
        InitializeComponent();

        // The class lets any page style a drop target, see ".dragover Border.hero" in Controls.axaml.
        // Only for files from outside: what a page drags within itself is not for the drop targets.
        AddHandler(DragDrop.DragEnterEvent,
            (_, e) => Classes.Set("dragover", e.DataTransfer.Contains(DataFormat.File)));
        AddHandler(DragDrop.DragLeaveEvent, (_, _) => Classes.Set("dragover", false));
        AddHandler(DragDrop.DragOverEvent, OnDragOver);
        AddHandler(DragDrop.DropEvent, OnDrop);
        _positionTimer.Tick += (_, _) => Player?.RefreshPosition();
        _sectionTimer.Tick += (_, _) => Player?.CheckSection();
    }

    private PlayerViewModel? Player => (DataContext as MainViewModel)?.Player;

    private void OnPlayerChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(PlayerViewModel.IsSectionOn) or nameof(PlayerViewModel.IsPlaying))
            UpdateSectionTimer();
    }

    private void UpdateSectionTimer() => _sectionTimer.IsEnabled = Player is { IsSectionOn: true, IsPlaying: true };

    protected override void OnLoaded(RoutedEventArgs e)
    {
        base.OnLoaded(e);
        _positionTimer.Start();
        if (Player is { } player)
        {
            player.PropertyChanged += OnPlayerChanged;
            UpdateSectionTimer();
        }

        // On the window, not on this view: with nothing focused, key presses never reach the view.
        _topLevel = TopLevel.GetTopLevel(this);
        _topLevel?.AddHandler(KeyDownEvent, OnKeyDownFirst, RoutingStrategies.Tunnel);
        _topLevel?.AddHandler(KeyDownEvent, OnKeyDownLast, RoutingStrategies.Bubble);
        _topLevel?.AddHandler(Button.ClickEvent, OnAnyClick, handledEventsToo: true);
    }

    protected override void OnUnloaded(RoutedEventArgs e)
    {
        base.OnUnloaded(e);
        _positionTimer.Stop();
        _sectionTimer.Stop();
        if (Player is { } player) player.PropertyChanged -= OnPlayerChanged;
        _topLevel?.RemoveHandler(KeyDownEvent, OnKeyDownFirst);
        _topLevel?.RemoveHandler(KeyDownEvent, OnKeyDownLast);
        _topLevel?.RemoveHandler(Button.ClickEvent, OnAnyClick);
        _topLevel = null;
    }

    // Switches and check boxes sound in Christmas mode. By the click: their state also changes on its own.
    private void OnAnyClick(object? sender, RoutedEventArgs e)
    {
        if (e.Source is ToggleButton) (DataContext as MainViewModel)?.Sounds?.Play(UiSound.Toggle);
    }

    // Shortcuts run before the focused control sees the key (a list would swallow Space)...
    private void OnKeyDownFirst(object? sender, KeyEventArgs e)
    {
        // With nothing focused (or immersive mode itself), no control wants any key, and Avalonia would use an arrow to
        // focus a button.
        if (!ShortcutKeys.IsNavigationKey(e) || e.Source is TopLevel or ImmersiveView) RunShortcut(e);
    }

    // ...except the plain keys controls move around with: those are shortcuts only when no control wanted them.
    private void OnKeyDownLast(object? sender, KeyEventArgs e)
    {
        if (ShortcutKeys.IsNavigationKey(e)) RunShortcut(e);
        else if (e is { Key: Key.Escape, KeyModifiers: KeyModifiers.None } && DataContext is MainViewModel viewModel)
            e.Handled = viewModel.GoBack(); // dialogs handle Esc themselves, before it gets here
    }

    private void RunShortcut(KeyEventArgs e)
    {
        if (DataContext is MainViewModel viewModel && ShortcutKeys.Find(e, viewModel) is { } action)
            e.Handled = viewModel.Run(action);
    }

    private static void OnDragOver(object? sender, DragEventArgs e) =>
        e.DragEffects = e.DataTransfer.Contains(DataFormat.File) ? DragDropEffects.Copy : DragDropEffects.None;

    private async void OnDrop(object? sender, DragEventArgs e)
    {
        Classes.Set("dragover", false);
        var paths = e.DataTransfer.TryGetFiles()?.Select(file => file.TryGetLocalPath()).OfType<string>().ToList();
        if (paths is not null && DataContext is MainViewModel viewModel)
            await viewModel.DropAsync(paths);
    }
}