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

public partial class SongsView : UserControl
{
    // The shares of title, artist, album and date in what the cover and the length leave.
    private static readonly double[] DefaultWidths = [3, 2, 2, 1];

    // The row the context menu was opened on.
    private TrackSummary? _menuTrack;

    public SongsView()
    {
        InitializeComponent();

        // Tunnelling: a list item may mark Enter as handled before it bubbles up to the list.
        SongList.AddHandler(KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);
        SongList.AddHandler(PointerPressedEvent, OnPointerPressed, RoutingStrategies.Tunnel);

        // The rows follow the headings, whatever moves them.
        foreach (var column in Headings.ColumnDefinitions.Skip(1).Take(4))
            column.PropertyChanged += (_, e) =>
            {
                if (e.Property == ColumnDefinition.WidthProperty) HandDownWidths();
            };
        HandDownWidths();
    }

    private void HandDownWidths() =>
        SongList.SetValue(SongRowGrid.WidthsProperty,
            Headings.ColumnDefinitions.Skip(1).Take(4).Select(c => c.Width).ToArray());

    private void SetWidths(double[] widths)
    {
        for (var i = 0; i < 4; i++)
            Headings.ColumnDefinitions[i + 1].Width = new GridLength(widths[i], GridUnitType.Star);
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (DataContext is SongsViewModel viewModel) SetWidths(viewModel.ColumnWidths ?? DefaultWidths);
    }

    // Kept when a drag or a key press ends, not on each step: every change of a setting writes the file.
    private void KeepWidths()
    {
        if (DataContext is not SongsViewModel viewModel) return;

        double[] widths = [.. Headings.ColumnDefinitions.Skip(1).Take(4).Select(c => c.Width.Value)];
        // A double click ends a drag too: the designed widths are kept as "not dragged".
        viewModel.ColumnWidths = widths.SequenceEqual(DefaultWidths) ? null : widths;
    }

    private void OnColumnDragged(object? sender, VectorEventArgs e) => KeepWidths();

    private void OnColumnKeyUp(object? sender, KeyEventArgs e)
    {
        if (e.Key is Key.Left or Key.Right) KeepWidths();
    }

    private void OnColumnReset(object? sender, TappedEventArgs e)
    {
        SetWidths(DefaultWidths);
        if (DataContext is SongsViewModel viewModel) viewModel.ColumnWidths = null;
    }

    private void OnDoubleTapped(object? sender, TappedEventArgs e)
    {
        // Only a row plays: not empty space, the scroll bar, or a button in the row (an artist's name).
        if (e.Source is Visual source && source.FindAncestorOfType<Button>(includeSelf: true) is null
                                      && source.FindAncestorOfType<ListBoxItem>(includeSelf: true) is not null)
            PlaySelected();
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) PlaySelected();
        // A Mac's delete key is Backspace.
        else if (e.Key == Key.Delete || (e.Key == Key.Back && e.KeyModifiers.HasFlag(KeyModifiers.Meta)))
            AskRemove();
        else return;

        e.Handled = true;
    }

    // In the order of the list, whatever order they were picked in.
    private List<TrackSummary> Selected() =>
        DataContext is SongsViewModel viewModel
            ? [.. viewModel.Tracks.Where(SongList.SelectedItems!.OfType<TrackSummary>().ToHashSet().Contains)]
            : [];

    private void AskRemove()
    {
        if (DataContext is not SongsViewModel viewModel) return;

        viewModel.AskRemoveCommand.Execute(Selected());
        // The keyboard moves to the dialog, on the choice that does no harm.
        if (viewModel.IsConfirmingRemoval) Dispatcher.UIThread.Post(() => CancelRemoveButton.Focus());
    }

    // Right click: the row under the pointer is what the menu is about. A row outside the selection becomes the
    // selection; one inside it keeps the others.
    private void OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(SongList).Properties.IsRightButtonPressed) return;

        var row = (e.Source as Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true);
        _menuTrack = row?.DataContext as TrackSummary;
        if (_menuTrack is not null && !SongList.SelectedItems!.Contains(_menuTrack)) SongList.SelectedItem = _menuTrack;
    }

    private void OnMenuOpening(object? sender, CancelEventArgs e)
    {
        _menuTrack ??= SongList.SelectedItem as TrackSummary; // opened with the keyboard
        if (_menuTrack is null) e.Cancel = true; // right click on empty space
        else
        {
            var viewModel = DataContext as SongsViewModel;
            var tracks = Selected();
            ArtistMenu.Fill(GoToArtist, _menuTrack, viewModel?.ShowArtistCommand);
            PlaylistMenu.Fill(AddToPlaylist, tracks, viewModel?.PlaylistActions);
            PlaylistMenu.FillPins(PinTo, tracks, viewModel?.PlaylistActions);
            // These two are about one song.
            if (tracks.Count > 1) GoToArtist.IsVisible = false;
            PropertiesItem.IsVisible = tracks.Count <= 1;
        }
    }

    private void OnMenuClosed(object? sender, RoutedEventArgs e) => _menuTrack = null;

    private void OnPlayClick(object? sender, RoutedEventArgs e) => Run(viewModel => viewModel.PlayCommand);

    private void OnPlayNextClick(object? sender, RoutedEventArgs e) =>
        (DataContext as SongsViewModel)?.PlayNextCommand.Execute(Selected());

    private void OnAddToQueueClick(object? sender, RoutedEventArgs e) =>
        (DataContext as SongsViewModel)?.AddToQueueCommand.Execute(Selected());

    private void OnRemoveClick(object? sender, RoutedEventArgs e) => AskRemove();

    private void OnPropertiesClick(object? sender, RoutedEventArgs e) =>
        Run(viewModel => viewModel.ShowPropertiesCommand);

    private void Run(Func<SongsViewModel, ICommand> command)
    {
        if (DataContext is SongsViewModel viewModel && _menuTrack is { } track)
            command(viewModel).Execute(track);
    }

    private void PlaySelected()
    {
        if (DataContext is SongsViewModel viewModel && SongList.SelectedItem is TrackSummary track)
            viewModel.PlayCommand.Execute(track);
    }
}