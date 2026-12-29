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

public partial class AlbumsView : UserControl
{
    private AlbumsViewModel? _viewModel;

    // What a context menu was asked for, and the tile that had the keyboard before an album opened.
    private AlbumSummary? _menuAlbum;
    private AlbumTrack? _menuSong;
    private Control? _lastTile;

    public AlbumsView()
    {
        InitializeComponent();

        GridScroll.SizeChanged += (_, e) =>
        {
            if (DataContext is AlbumsViewModel viewModel && e.NewSize.Width > 0) viewModel.FitGrid(e.NewSize.Width);
        };

        // Right click and the menu key alike. Tunnelling: this must know the album before the menu opens.
        AlbumGrid.AddHandler(ContextRequestedEvent,
            (_, e) => _menuAlbum = (e.Source as Control)?.DataContext as AlbumSummary, RoutingStrategies.Tunnel);
        AlbumGrid.AddHandler(GotFocusEvent, (_, e) => _lastTile = e.Source as Control);

        // A disc heading is not a song: it cannot be selected, and the arrow keys pass over it.
        TrackList.ContainerPrepared += (_, e) =>
            e.Container.IsEnabled = TrackList.Items[e.Index] is not AlbumDiscHeading;
        // Tunnelling: a list item may mark Enter as handled before it bubbles up to the list.
        TrackList.AddHandler(KeyDownEvent, OnTrackKeyDown, RoutingStrategies.Tunnel);
        TrackList.AddHandler(ContextRequestedEvent, OnTrackMenuRequested, RoutingStrategies.Tunnel);
    }

    // The row the menu is about becomes the selected one.
    private void OnTrackMenuRequested(object? sender, ContextRequestedEventArgs e)
    {
        var row = (e.Source as Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true)?.DataContext
            as AlbumTrackRow;
        _menuSong = row?.Song;
        if (row is not null) TrackList.SelectedItem = row;
    }

    private void OnTrackMenuOpening(object? sender, CancelEventArgs e)
    {
        if (_menuSong is null) e.Cancel = true; // empty space or a disc heading
        else
        {
            var viewModel = DataContext as AlbumsViewModel;
            ArtistMenu.Fill(GoToArtist, _menuSong.Track, viewModel?.ShowArtistCommand);
            PlaylistMenu.Fill(TrackAddToPlaylist, [_menuSong.Track], viewModel?.PlaylistActions);
            PlaylistMenu.FillPins(TrackPinTo, [_menuSong.Track], viewModel?.PlaylistActions);
        }
    }

    private void OnTrackPlayClick(object? sender, RoutedEventArgs e) =>
        RunOnSong(viewModel => viewModel.PlayTrackCommand, song => song);

    private void OnTrackPlayNextClick(object? sender, RoutedEventArgs e) =>
        RunOnSong(viewModel => viewModel.PlayTrackNextCommand, song => song);

    private void OnTrackAddToQueueClick(object? sender, RoutedEventArgs e) =>
        RunOnSong(viewModel => viewModel.AddTrackToQueueCommand, song => song);

    private void OnTrackPropertiesClick(object? sender, RoutedEventArgs e) =>
        RunOnSong(viewModel => viewModel.ShowPropertiesCommand, song => song.Track);

    private void RunOnSong(Func<AlbumsViewModel, ICommand> command, Func<AlbumTrack, object> parameter)
    {
        if (DataContext is AlbumsViewModel viewModel && _menuSong is { } song)
            command(viewModel).Execute(parameter(song));
    }

    // The view model outlives the view (a new view is built every time the page opens), so let go of it with the view.
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _viewModel = DataContext as AlbumsViewModel;
        if (_viewModel is not null) _viewModel.PropertyChanged += OnViewModelChanged;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        if (_viewModel is not null) _viewModel.PropertyChanged -= OnViewModelChanged;
        _viewModel = null;
    }

    // The button that was pressed disappears, so the keyboard focus is moved along.
    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(AlbumsViewModel.OpenAlbum) || sender is not AlbumsViewModel viewModel) return;

        Dispatcher.UIThread.Post(() =>
        {
            if (viewModel.IsAlbumOpen) PlayButton.Focus();
            else _lastTile?.Focus();
        });
    }

    private void OnMenuOpening(object? sender, CancelEventArgs e)
    {
        if (_menuAlbum is null) e.Cancel = true; // empty space
        else
            PlaylistMenu.Fill(AlbumAddToPlaylist, [.. _menuAlbum.Tracks.Select(t => t.Track)],
                (DataContext as AlbumsViewModel)?.PlaylistActions);
    }

    private void OnPlayClick(object? sender, RoutedEventArgs e) => Run(viewModel => viewModel.PlayCommand);

    private void OnPlayNextClick(object? sender, RoutedEventArgs e) => Run(viewModel => viewModel.PlayNextCommand);

    private void OnAddToQueueClick(object? sender, RoutedEventArgs e) => Run(viewModel => viewModel.AddToQueueCommand);

    private void Run(Func<AlbumsViewModel, ICommand> command)
    {
        if (DataContext is AlbumsViewModel viewModel && _menuAlbum is { } album)
            command(viewModel).Execute(album);
    }

    private void OnTrackDoubleTapped(object? sender, TappedEventArgs e)
    {
        // Only a row plays: not empty space, the scroll bar, or a button in the row (an artist's name).
        if (e.Source is Visual source && source.FindAncestorOfType<Button>(includeSelf: true) is null
                                      && source.FindAncestorOfType<ListBoxItem>(includeSelf: true) is not null)
            PlaySelected();
    }

    private void OnTrackKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        PlaySelected();
        e.Handled = true;
    }

    private void PlaySelected()
    {
        if (DataContext is AlbumsViewModel viewModel && TrackList.SelectedItem is AlbumTrackRow row)
            viewModel.PlayTrackCommand.Execute(row.Song);
    }
}