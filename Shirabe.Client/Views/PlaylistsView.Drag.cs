using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;

using Shirabe.Client.ViewModels;

namespace Shirabe.Client.Views;

// Reordering the entries of the open playlist by dragging them. The menu and Alt+Up/Down do the same without a mouse.
public partial class PlaylistsView
{
    private const double DragThreshold = 6; // less than this is a click with an unsteady hand
    private const double ScrollZone = 36; // this close to the top or bottom of the list, it scrolls
    private const double ScrollStep = 12;

    // Never leaves the app: no other program can take an entry, and nothing from outside can pass for one.
    private static readonly DataFormat<PlaylistEntryRow> EntryFormat =
        DataFormat.CreateInProcessFormat<PlaylistEntryRow>("shirabe-playlist-entry");

    private readonly DispatcherTimer _scrollTimer = new() { Interval = TimeSpan.FromMilliseconds(30) };

    // The press a drag would start from, and the row it was on.
    private (PointerPressedEventArgs Press, Point At, PlaylistEntryRow Row)? _pressed;

    // Where the pointer is over the list during a drag, and which way the list scrolls there.
    private Point _dragAt;
    private double _scrollBy;

    private void SetUpDragging()
    {
        EntryList.AddHandler(PointerPressedEvent, OnEntryPressed, RoutingStrategies.Tunnel);
        EntryList.AddHandler(PointerMovedEvent, OnEntryPointerMoved, RoutingStrategies.Tunnel);
        EntryList.AddHandler(PointerReleasedEvent, (_, _) => _pressed = null, RoutingStrategies.Tunnel);

        DragDrop.SetAllowDrop(EntryList, true);
        EntryList.AddHandler(DragDrop.DragEnterEvent, OnEntryDragOver);
        EntryList.AddHandler(DragDrop.DragOverEvent, OnEntryDragOver);
        EntryList.AddHandler(DragDrop.DragLeaveEvent, OnEntryDragLeave);
        EntryList.AddHandler(DragDrop.DropEvent, OnEntryDrop);

        // Holding still at an edge sends no events, so a timer does the scrolling.
        _scrollTimer.Tick += (_, _) => ScrollWhileDragging();
    }

    private void OnEntryPressed(object? sender, PointerPressedEventArgs e)
    {
        _pressed = null;
        var source = e.Source as Visual;
        // Only the left button on a row, and not on something in it that is pressed (play, an artist's name).
        if (!e.GetCurrentPoint(EntryList).Properties.IsLeftButtonPressed
            || source?.FindAncestorOfType<Button>(includeSelf: true) is not null
            || source?.FindAncestorOfType<ListBoxItem>(includeSelf: true)?.DataContext is not PlaylistEntryRow row)
            return;

        _pressed = (e, e.GetPosition(EntryList), row);
    }

    private async void OnEntryPointerMoved(object? sender, PointerEventArgs e)
    {
        if (_pressed is not var (press, at, row)) return;
        if (DataContext is PlaylistsViewModel { IsSmart: true }) return;
        if (!e.GetCurrentPoint(EntryList).Properties.IsLeftButtonPressed)
        {
            _pressed = null; // let go somewhere that did not tell
            return;
        }

        var moved = e.GetPosition(EntryList) - at;
        if (Math.Abs(moved.X) < DragThreshold && Math.Abs(moved.Y) < DragThreshold) return;

        _pressed = null;
        var item = new DataTransferItem();
        item.Set(EntryFormat, row);
        var data = new DataTransfer();
        data.Add(item);
        // While dragging, the rows are not what a drop lands on (see ".dragging" in Controls.axaml): a drop goes to the
        // row last under the pointer, and scrolling takes that row away, so the drop would be lost.
        EntryList.Classes.Set("dragging", true);
        try
        {
            await DragDrop.DoDragDropAsync(press, data, DragDropEffects.Move);
        }
        finally
        {
            EndDrag(); // also when it was dropped elsewhere or cancelled
            EntryList.Classes.Set("dragging", false);
        }
    }

    private void OnEntryDragOver(object? sender, DragEventArgs e)
    {
        // Anything else (a file) is left to the shell.
        if (e.DataTransfer.TryGetValue(EntryFormat) is null) return;

        e.Handled = true;
        e.DragEffects = DragDropEffects.Move;
        _dragAt = e.GetPosition(EntryList);
        _scrollBy = _dragAt.Y < ScrollZone ? -ScrollStep
            : _dragAt.Y > EntryList.Bounds.Height - ScrollZone ? ScrollStep
            : 0;
        _scrollTimer.IsEnabled = _scrollBy != 0;
        ShowDropLine();
    }

    private void OnEntryDragLeave(object? sender, DragEventArgs e)
    {
        if (e.DataTransfer.TryGetValue(EntryFormat) is null) return;

        e.Handled = true;
        // Also raised on the way from one row to the next; then the next "over" shows the line again.
        EndDrag();
    }

    private void OnEntryDrop(object? sender, DragEventArgs e)
    {
        if (e.DataTransfer.TryGetValue(EntryFormat) is not { } row) return;

        e.Handled = true;
        _dragAt = e.GetPosition(EntryList);
        var gap = DropGap().Gap;
        EndDrag();
        Move(viewModel => viewModel.DropCommand.ExecuteAsync(new PlaylistDrop(row, gap)));
    }

    private void EndDrag()
    {
        _scrollTimer.Stop();
        DropLine.IsVisible = false;
    }

    private void ScrollWhileDragging()
    {
        if (EntryList.FindDescendantOfType<ScrollViewer>() is not { } scroll) return;

        var furthest = Math.Max(0, scroll.Extent.Height - scroll.Viewport.Height);
        scroll.Offset = scroll.Offset.WithY(Math.Clamp(scroll.Offset.Y + _scrollBy, 0, furthest));
        EntryList.UpdateLayout();
        ShowDropLine();
    }

    private void ShowDropLine()
    {
        var y = Math.Clamp(DropGap().Y, 0, Math.Max(0, EntryList.Bounds.Height - DropLine.Height));
        DropLine.Margin = new Thickness(12, y, 12, 0);
        DropLine.IsVisible = true;
    }

    // The gap between rows nearest to the pointer: its number, and its height in the list.
    private (int Gap, double Y) DropGap()
    {
        var gap = 0;
        var y = 0d;
        // Only the rows in sight exist; they come in no particular order.
        foreach (var container in EntryList.GetRealizedContainers().OrderBy(EntryList.IndexFromContainer))
        {
            if (container.TranslatePoint(default, EntryList) is not { } top) continue;

            var index = EntryList.IndexFromContainer(container);
            if (_dragAt.Y < top.Y + container.Bounds.Height / 2) return (index, top.Y);

            (gap, y) = (index + 1, top.Y + container.Bounds.Height);
        }

        return (gap, y); // below the last row
    }
}