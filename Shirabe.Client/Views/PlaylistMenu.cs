using Avalonia.Controls;

using Shirabe.Client.Localization;
using Shirabe.Client.ViewModels;
using Shirabe.Core.Library;

namespace Shirabe.Client.Views;

/// <summary>The "Add to playlist" entry of a menu: a new playlist, or one of those there are.</summary>
internal static class PlaylistMenu
{
    public static void Fill(MenuItem item, IReadOnlyList<TrackSummary> tracks, PlaylistActions? actions)
    {
        item.Items.Clear();
        item.IsVisible = actions is not null && tracks.Count > 0;
        if (actions is null || tracks.Count == 0) return;

        foreach (var entry in Items(tracks, actions)) item.Items.Add(entry);
    }

    /// <summary>Fills a "Pin to smart playlist" entry; hidden while there is no smart playlist.</summary>
    public static void FillPins(MenuItem item, IReadOnlyList<TrackSummary> tracks, PlaylistActions? actions)
    {
        item.Items.Clear();
        var targets = actions?.Playlists.Where(p => p.IsSmart).ToList() ?? [];
        item.IsVisible = targets.Count > 0 && tracks.Count > 0;
        if (!item.IsVisible) return;

        foreach (var playlist in targets)
            item.Items.Add(new MenuItem
            {
                Header = new TextBlock { Text = playlist.Name },
                Command = actions!.PinCommand,
                CommandParameter = new PlaylistAddition(playlist, tracks),
            });
    }

    /// <summary>The choices themselves, for a menu that is nothing else.</summary>
    public static IEnumerable<Control> Items(IReadOnlyList<TrackSummary> tracks, PlaylistActions actions)
    {
        yield return new MenuItem
        {
            Header = Loc.Get("Playlists_NewForSongs"),
            Command = actions.NewCommand,
            CommandParameter = tracks,
        };
        // A smart playlist takes no songs by hand.
        var targets = actions.Playlists.Where(p => !p.IsSmart).ToList();
        if (targets.Count > 0) yield return new Separator();
        foreach (var playlist in targets)
            // In a TextBlock: a plain header would take an underscore in the name for an access key.
            yield return new MenuItem
            {
                Header = new TextBlock { Text = playlist.Name },
                Command = actions.AddCommand,
                CommandParameter = new PlaylistAddition(playlist, tracks),
            };
    }
}