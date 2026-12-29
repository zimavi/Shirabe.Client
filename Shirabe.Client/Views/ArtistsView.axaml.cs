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

public partial class ArtistsView : UserControl
{
    private ArtistsViewModel? _viewModel;

    // The song the context menu was asked for, and the tile that had the keyboard before an artist opened.
    private TrackSummary? _menuSong;
    private Control? _lastTile;

    public ArtistsView()
    {
        InitializeComponent();

        GridScroll.SizeChanged += (_, e) =>
        {
            if (DataContext is ArtistsViewModel viewModel && e.NewSize.Width > 0) viewModel.FitGrid(e.NewSize.Width);
        };

        ArtistGrid.AddHandler(GotFocusEvent, (_, e) => _lastTile = e.Source as Control);

        // Tunnelling: a list item may mark Enter as handled before it bubbles up to the list.
        SongList.AddHandler(KeyDownEvent, OnSongKeyDown, RoutingStrategies.Tunnel);
        SongList.AddHandler(ContextRequestedEvent, OnSongMenuRequested, RoutingStrategies.Tunnel);
    }

    // The view model outlives the view (a new view is built every time the page opens), so let go of it with the view.
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _viewModel = DataContext as ArtistsViewModel;
        if (_viewModel is not null) _viewModel.PropertyChanged += OnViewModelChanged;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        if (_viewModel is not null) _viewModel.PropertyChanged -= OnViewModelChanged;
        _viewModel = null;
    }

    // The button that was pressed disappears, so the keyboard focus is moved along. A new artist starts at the top.
    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(ArtistsViewModel.OpenArtist) || sender is not ArtistsViewModel viewModel) return;

        ArtistScroll.Offset = default;
        Dispatcher.UIThread.Post(() =>
        {
            if (viewModel.IsArtistOpen) PlayButton.Focus(); // as on an open album
            else _lastTile?.Focus();
        });
    }

    // The row the menu is about becomes the selected one.
    private void OnSongMenuRequested(object? sender, ContextRequestedEventArgs e)
    {
        _menuSong = (e.Source as Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true)?.DataContext
            as TrackSummary;
        if (_menuSong is not null) SongList.SelectedItem = _menuSong;
    }

    private void OnMenuOpening(object? sender, CancelEventArgs e)
    {
        if (_menuSong is null) e.Cancel = true; // empty space
        else
        {
            var viewModel = DataContext as ArtistsViewModel;
            ArtistMenu.Fill(GoToArtist, _menuSong, viewModel?.ShowArtistCommand);
            PlaylistMenu.Fill(AddToPlaylist, [_menuSong], viewModel?.PlaylistActions);
            PlaylistMenu.FillPins(PinTo, [_menuSong], viewModel?.PlaylistActions);
        }
    }

    private void OnPlayClick(object? sender, RoutedEventArgs e) => Run(viewModel => viewModel.PlayTrackCommand);

    private void OnPlayNextClick(object? sender, RoutedEventArgs e) =>
        Run(viewModel => viewModel.PlayTrackNextCommand);

    private void OnAddToQueueClick(object? sender, RoutedEventArgs e) =>
        Run(viewModel => viewModel.AddTrackToQueueCommand);

    private void OnPropertiesClick(object? sender, RoutedEventArgs e) =>
        Run(viewModel => viewModel.ShowPropertiesCommand);

    private void Run(Func<ArtistsViewModel, ICommand> command)
    {
        if (DataContext is ArtistsViewModel viewModel && _menuSong is { } song) command(viewModel).Execute(song);
    }

    private void OnDoubleTapped(object? sender, TappedEventArgs e)
    {
        // Only a row plays: not empty space, and not a button in the row (an artist's name).
        if (e.Source is Visual source && source.FindAncestorOfType<Button>(includeSelf: true) is null
                                      && source.FindAncestorOfType<ListBoxItem>(includeSelf: true) is not null)
            PlaySelected();
    }

    private void OnSongKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        PlaySelected();
        e.Handled = true;
    }

    private void PlaySelected()
    {
        if (DataContext is ArtistsViewModel viewModel && SongList.SelectedItem is TrackSummary song)
            viewModel.PlayTrackCommand.Execute(song);
    }
}