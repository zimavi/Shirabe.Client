using Avalonia;
using Avalonia.Controls;

namespace Shirabe.Client.Views;

/// <summary>A row of the song list whose columns are as wide as the headings': the list hands the widths down.</summary>
public sealed class SongRowGrid : Grid
{
    public static readonly AttachedProperty<IReadOnlyList<GridLength>?> WidthsProperty =
        AvaloniaProperty.RegisterAttached<SongRowGrid, Control, IReadOnlyList<GridLength>?>("Widths", inherits: true);

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property != WidthsProperty || change.NewValue is not IReadOnlyList<GridLength> widths) return;

        // After the cover's column.
        for (var i = 0; i < widths.Count; i++) ColumnDefinitions[i + 1].Width = widths[i];
    }
}