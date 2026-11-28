using System.Windows.Input;

using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;

using Shirabe.Metadata;

namespace Shirabe.Client.Views;

/// <summary>
/// "A, B &amp; C" on one line, each name a link. What does not fit is cut off with an ellipsis. Text size and colour are
/// inherited (TextElement.FontSize, TextElement.Foreground). Without artists it shows nothing: the view shows its own text.
/// </summary>
public sealed class ArtistLinks : Panel
{
    public static readonly StyledProperty<IReadOnlyList<CreditedArtist>?> ArtistsProperty =
        AvaloniaProperty.Register<ArtistLinks, IReadOnlyList<CreditedArtist>?>(nameof(Artists));

    /// <summary>Run with the name that was pressed.</summary>
    public static readonly StyledProperty<ICommand?> CommandProperty =
        AvaloniaProperty.Register<ArtistLinks, ICommand?>(nameof(Command));

    /// <summary>False in list rows, where a tab stop per name would be in the way; their menu leads to the artists.</summary>
    public static readonly StyledProperty<bool> LinksFocusableProperty =
        AvaloniaProperty.Register<ArtistLinks, bool>(nameof(LinksFocusable), true);

    public ArtistLinks() => ClipToBounds = true;

    public IReadOnlyList<CreditedArtist>? Artists
    {
        get => GetValue(ArtistsProperty);
        set => SetValue(ArtistsProperty, value);
    }

    public ICommand? Command
    {
        get => GetValue(CommandProperty);
        set => SetValue(CommandProperty, value);
    }

    public bool LinksFocusable
    {
        get => GetValue(LinksFocusableProperty);
        set => SetValue(LinksFocusableProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ArtistsProperty || change.Property == CommandProperty
                                               || change.Property == LinksFocusableProperty)
            Rebuild();
    }

    private void Rebuild()
    {
        Children.Clear();
        var artists = Artists ?? [];
        for (var i = 0; i < artists.Count; i++)
        {
            if (i > 0)
                Children.Add(new TextBlock
                {
                    Text = i == artists.Count - 1 ? "&" : ",",
                    Margin = i == artists.Count - 1 ? new Thickness(4, 0) : new Thickness(0, 0, 4, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                });

            var name = new Button
            {
                Content = new TextBlock { Text = artists[i].Name, TextTrimming = TextTrimming.CharacterEllipsis },
                Command = Command,
                CommandParameter = artists[i].Name,
                Focusable = LinksFocusable,
                VerticalAlignment = VerticalAlignment.Center,
            };
            name.Classes.Add("artist-link");
            // A button's theme sets its own colour, so the inherited one has to be handed to it.
            name.Bind(TemplatedControl.ForegroundProperty, this.GetObservable(TextElement.ForegroundProperty));
            Children.Add(name);
        }
    }

    private const double CutWidth = 32; // enough for a letter or two and the ellipsis
    private double[] _widths = [];

    // Side by side. The first name that does not fit is cut off with an ellipsis and ends the line, so that it never ends
    // in a separator: every name leaves room for the separator after it and the start of the next one.
    protected override Size MeasureOverride(Size availableSize)
    {
        foreach (var child in Children) child.Measure(Size.Infinity);
        var full = Children.Select(c => c.DesiredSize.Width).ToArray();
        var height = Children.Select(c => c.DesiredSize.Height).DefaultIfEmpty().Max();
        _widths = full;
        if (full.Sum() <= availableSize.Width) return new Size(full.Sum(), height);

        _widths = new double[Children.Count];
        double used = 0;
        for (var i = 0; i < Children.Count; i += 2) // names stand at the even places, separators between them
        {
            var separator = i > 0 ? full[i - 1] : 0;
            var room = Math.Max(0, availableSize.Width - used - separator);
            var limit = i + 1 < Children.Count ? room - full[i + 1] - CutWidth : room;
            var cut = full[i] > limit;
            var width = cut ? Math.Max(limit, Math.Min(room, CutWidth)) : full[i];

            if (i > 0) _widths[i - 1] = separator;
            Children[i].Measure(new Size(width, availableSize.Height));
            _widths[i] = Children[i].DesiredSize.Width;
            used += separator + _widths[i];
            if (cut) break;
        }

        return new Size(Math.Min(used, availableSize.Width), height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        double x = 0;
        for (var i = 0; i < Children.Count; i++)
        {
            var width = i < _widths.Length ? _widths[i] : 0;
            // What was left out is put past the right edge, where it is clipped away.
            Children[i].Arrange(new Rect(width > 0 ? x : finalSize.Width, 0, width, finalSize.Height));
            x += width;
        }

        return finalSize;
    }
}