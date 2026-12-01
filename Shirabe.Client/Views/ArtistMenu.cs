using System.Windows.Input;

using Avalonia.Controls;

using Shirabe.Core.Library;

namespace Shirabe.Client.Views;

/// <summary>The "Go to artist" entry of a song's menu: one choice for each artist of the song.</summary>
internal static class ArtistMenu
{
    public static void Fill(MenuItem item, TrackSummary? track, ICommand? command)
    {
        item.Items.Clear();
        foreach (var artist in track?.Artists ?? [])
            // In a TextBlock: a plain header would take an underscore in the name for an access key.
            item.Items.Add(new MenuItem
            {
                Header = new TextBlock { Text = artist.Name },
                Command = command,
                CommandParameter = artist.Name
            });
        item.IsVisible = item.Items.Count > 0;
    }
}