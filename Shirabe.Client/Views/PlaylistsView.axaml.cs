using System.ComponentModel;
using System.Windows.Input;

using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;

using Shirabe.Client.ViewModels;
using Shirabe.Core.Library;

namespace Shirabe.Client.Views;

public partial class PlaylistsView : UserControl
{
    private PlaylistsViewModel? _viewModel;

    // What a context menu was asked for, and the tile that had the keyboard before a playlist opened.
    private PlaylistSummary? _menuPlaylist;
    private PlaylistEntryRow? _menuEntry;
    private Control? _lastTile;
    private Guid? _shownPlaylist;

    public PlaylistsView()
    {
        InitializeComponent();

        GridScroll.SizeChanged += (_, e) =>
        {
            if (DataContext is PlaylistsViewModel viewModel && e.NewSize.Width > 0) viewModel.FitGrid(e.NewSize.Width);
        };

        // Right click and the menu key alike. Tunnelling: this must know the playlist before the menu opens.
        PlaylistGrid.AddHandler(ContextRequestedEvent,
            (_, e) => _menuPlaylist = (e.Source as Control)?.DataContext as PlaylistSummary, RoutingStrategies.Tunnel);
        PlaylistGrid.AddHandler(GotFocusEvent, (_, e) => _lastTile = e.Source as Control);

        // Tunnelling: a list item may mark Enter as handled before it bubbles up to the list.
        EntryList.AddHandler(KeyDownEvent, OnEntryKeyDown, RoutingStrategies.Tunnel);
        EntryList.AddHandler(ContextRequestedEvent, OnEntryMenuRequested, RoutingStrategies.Tunnel);
        SetUpDragging();
    }

    // The row the menu is about becomes the selected one.
    private void OnEntryMenuRequested(object? sender, ContextRequestedEventArgs e)
    {
        _menuEntry = (e.Source as Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true)?.DataContext
            as PlaylistEntryRow;
        if (_menuEntry is not null) EntryList.SelectedItem = _menuEntry;
    }

    private void OnEntryMenuOpening(object? sender, CancelEventArgs e)
    {
        if (_menuEntry is not { } row)
        {
            e.Cancel = true; // empty space
            return;
        }

        var viewModel = DataContext as PlaylistsViewModel;
        EntryOrderSeparator.IsVisible = EntryMoveUp.IsVisible = EntryMoveDown.IsVisible = EntryMoveToTop.IsVisible =
            EntryMoveToBottom.IsVisible = EntryRemove.IsVisible = viewModel?.IsSmart != true;
        EntryPin.IsVisible = viewModel?.IsSmart == true && !row.IsPinned;
        EntryUnpin.IsVisible = viewModel?.IsSmart == true && row.IsPinned;
        EntryExclude.IsVisible = viewModel?.IsSmart == true;
        ArtistMenu.Fill(GoToArtist, row.Entry.Track, viewModel?.ShowArtistCommand);
        PlaylistMenu.Fill(EntryAddToPlaylist, [row.Entry.Track], viewModel?.PlaylistActions);
        PlaylistMenu.FillPins(EntryPinTo, [row.Entry.Track], viewModel?.PlaylistActions);
        // A song without a file can only be taken out.
        EntryPlay.IsEnabled = EntryPlayNext.IsEnabled = EntryAddToQueue.IsEnabled =
            EntryAddToPlaylist.IsEnabled = EntryPinTo.IsEnabled = GoToArtist.IsEnabled = EntryProperties.IsEnabled = row.Entry.IsAvailable;

        var index = viewModel?.IndexOf(row) ?? -1;
        EntryMoveUp.IsEnabled = EntryMoveToTop.IsEnabled = index > 0;
        EntryMoveDown.IsEnabled = EntryMoveToBottom.IsEnabled = index >= 0 && index < viewModel!.OpenRows.Count - 1;
    }

    private void OnEntryPlayClick(object? sender, RoutedEventArgs e) =>
        RunOnEntry(viewModel => viewModel.PlayEntryCommand, row => row);

    private void OnEntryPlayNextClick(object? sender, RoutedEventArgs e) =>
        RunOnEntry(viewModel => viewModel.PlayEntryNextCommand, row => row);

    private void OnEntryAddToQueueClick(object? sender, RoutedEventArgs e) =>
        RunOnEntry(viewModel => viewModel.AddEntryToQueueCommand, row => row);

    private void OnEntryPinClick(object? sender, RoutedEventArgs e) =>
        RunOnEntry(viewModel => viewModel.TogglePinCommand, row => row);

    private void OnEntryExcludeClick(object? sender, RoutedEventArgs e) =>
        RunOnEntry(viewModel => viewModel.ExcludeCommand, row => row);

    private void OnEntryMoveUpClick(object? sender, RoutedEventArgs e) =>
        Move(viewModel => viewModel.MoveUpCommand.ExecuteAsync(_menuEntry));

    private void OnEntryMoveDownClick(object? sender, RoutedEventArgs e) =>
        Move(viewModel => viewModel.MoveDownCommand.ExecuteAsync(_menuEntry));

    private void OnEntryMoveToTopClick(object? sender, RoutedEventArgs e) =>
        Move(viewModel => viewModel.MoveToTopCommand.ExecuteAsync(_menuEntry));

    private void OnEntryMoveToBottomClick(object? sender, RoutedEventArgs e) =>
        Move(viewModel => viewModel.MoveToBottomCommand.ExecuteAsync(_menuEntry));

    // The list is built anew after a move: it is scrolled back to where it was, and the keyboard stays on the moved
    // song, so that it can be moved again.
    private async void Move(Func<PlaylistsViewModel, Task> move)
    {
        if (DataContext is not PlaylistsViewModel viewModel) return;

        var scroll = EntryList.FindDescendantOfType<ScrollViewer>();
        var offset = scroll?.Offset ?? default;
        await move(viewModel);

        Dispatcher.UIThread.Post(() =>
        {
            if (viewModel.SelectedRow is not { } moved) return;
            EntryList.UpdateLayout();
            if (scroll is not null) scroll.Offset = offset;
            EntryList.UpdateLayout();
            EntryList.ScrollIntoView(moved);
            EntryList.ContainerFromItem(moved)?.Focus(NavigationMethod.Directional);
        }, DispatcherPriority.Loaded);
    }

    private void OnEntryRemoveClick(object? sender, RoutedEventArgs e) =>
        RunOnEntry(viewModel => viewModel.RemoveEntryCommand, row => row);

    private void OnEntryPropertiesClick(object? sender, RoutedEventArgs e) =>
        RunOnEntry(viewModel => viewModel.ShowPropertiesCommand, row => row.Entry.Track);

    private void RunOnEntry(Func<PlaylistsViewModel, ICommand> command, Func<PlaylistEntryRow, object> parameter)
    {
        if (DataContext is PlaylistsViewModel viewModel && _menuEntry is { } row)
            command(viewModel).Execute(parameter(row));
    }

    // The view model outlives the view (a new view is built every time the page opens), so let go of it with the view.
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _viewModel = DataContext as PlaylistsViewModel;
        _shownPlaylist = _viewModel?.OpenSummary?.Id;
        if (_viewModel is null) return;
        _viewModel.PropertyChanged += OnViewModelChanged;
        _viewModel.PropertyChanging += OnViewModelChanging;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        if (_viewModel is not null)
        {
            _viewModel.PropertyChanged -= OnViewModelChanged;
            _viewModel.PropertyChanging -= OnViewModelChanging;
        }

        _viewModel = null;
    }

    // A smart playlist fills itself anew while it is being read: the list stays scrolled where it was.
    private void OnViewModelChanging(object? sender, System.ComponentModel.PropertyChangingEventArgs e)
    {
        if (e.PropertyName != nameof(PlaylistsViewModel.OpenRows) || sender is not PlaylistsViewModel { IsSmart: true }
            || EntryList.FindDescendantOfType<ScrollViewer>() is not { } scroll) return;

        var offset = scroll.Offset;
        var shown = _shownPlaylist;
        Dispatcher.UIThread.Post(() =>
        {
            if ((DataContext as PlaylistsViewModel)?.OpenSummary?.Id != shown) return;
            EntryList.UpdateLayout();
            scroll.Offset = offset;
        }, DispatcherPriority.Loaded);
    }

    // The button that was pressed disappears, so the keyboard focus is moved along.
    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(PlaylistsViewModel.OpenPlaylist) || sender is not PlaylistsViewModel viewModel)
            return;

        // The same playlist with new content (a song removed) leaves the focus where it is.
        var shown = viewModel.OpenSummary?.Id;
        if (shown == _shownPlaylist) return;
        _shownPlaylist = shown;

        Dispatcher.UIThread.Post(() =>
        {
            if (viewModel.IsPlaylistOpen) PlayButton.Focus();
            else _lastTile?.Focus();
        });
    }

    private void OnMenuOpening(object? sender, CancelEventArgs e)
    {
        if (_menuPlaylist is null) e.Cancel = true; // empty space
    }

    private void OnPlayClick(object? sender, RoutedEventArgs e) => Run(viewModel => viewModel.PlayCommand);

    private void OnPlayNextClick(object? sender, RoutedEventArgs e) => Run(viewModel => viewModel.PlayNextCommand);

    private void OnAddToQueueClick(object? sender, RoutedEventArgs e) => Run(viewModel => viewModel.AddToQueueCommand);

    private void Run(Func<PlaylistsViewModel, ICommand> command)
    {
        if (DataContext is PlaylistsViewModel viewModel && _menuPlaylist is { } playlist)
            command(viewModel).Execute(playlist);
    }

    private void OnEntryDoubleTapped(object? sender, TappedEventArgs e)
    {
        // Only a row plays: not empty space, the scroll bar, or a button in the row (an artist's name).
        if (e.Source is Visual source && source.FindAncestorOfType<Button>(includeSelf: true) is null
                                      && source.FindAncestorOfType<ListBoxItem>(includeSelf: true) is not null)
            PlaySelected();
    }

    private void OnEntryKeyDown(object? sender, KeyEventArgs e)
    {
        if (e is { KeyModifiers: KeyModifiers.Alt, Key: Key.Up or Key.Down })
        {
            var row = EntryList.SelectedItem as PlaylistEntryRow;
            var up = e.Key == Key.Up;
            Move(viewModel => (up ? viewModel.MoveUpCommand : viewModel.MoveDownCommand).ExecuteAsync(row));
            e.Handled = true;
            return;
        }

        if (e.Key != Key.Enter) return;
        PlaySelected();
        e.Handled = true;
    }

    private void PlaySelected()
    {
        if (DataContext is PlaylistsViewModel viewModel && EntryList.SelectedItem is PlaylistEntryRow row)
            viewModel.PlayEntryCommand.Execute(row);
    }
}