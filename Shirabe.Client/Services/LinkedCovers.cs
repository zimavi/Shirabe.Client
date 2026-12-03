using Shirabe.Client.Plugins;
using Shirabe.Client.ViewModels;
using Shirabe.Core.Library;

namespace Shirabe.Client.Services;

/// <summary>
/// Shows a cover that has to be fetched, when a song is loaded into the player (the picture is about to be shown, the
/// only time the standard allows a fetch): the one the song's metadata links to, in place of the file's own, or, for a
/// song with neither, one a plugin knows of, which is then remembered. With the setting off nothing is downloaded and no
/// plugin is asked. The Songs list shows such a cover once it has been downloaded this way.
/// </summary>
public sealed class LinkedCovers
{
    private readonly PlayerViewModel _player;
    private readonly AppSettings _settings;
    private readonly IArtworkLinks _links;
    private readonly IPluginCovers? _remembered;
    private readonly PluginCoverSource? _plugins;
    private CancellationTokenSource? _search;
    private string? _asked; // the plugins asked about the loaded song

    public LinkedCovers(PlayerViewModel player, AppSettings settings, IArtworkLinks links,
        IPluginCovers? remembered = null, PluginCoverSource? plugins = null)
    {
        _player = player;
        _settings = settings;
        _links = links;
        _remembered = remembered;
        _plugins = plugins;

        // Every load, not only a change of song: loading the same song again (repeat) puts the file's own cover back.
        _player.TrackLoaded += (_, _) =>
        {
            _asked = null;
            Show();
        };
    }

    /// <summary>
    /// Plugins were started, stopped or allowed something: a song still without a cover may get one now (the first song can
    /// be loaded before the plugins are). Call it on the UI thread.
    /// </summary>
    public void PluginsChanged()
    {
        if (_player.ArtworkPath is null && _player.CurrentTrack is { CoverUrl: null } && _plugins is not null &&
            _plugins.Asking != _asked) Show();
    }

    private async void Show()
    {
        _search?.Cancel();
        var cancel = (_search = new CancellationTokenSource()).Token;
        if (_player.CurrentTrack is not { } track) return;

        try
        {
            string? path = null;
            if (track.CoverUrl is { } url)
            {
                if (_settings.DownloadArtworkEnabled) path = await _links.FetchAsync(url, track.CoverSha256);
            }
            else if (track.ArtworkPath is null) path = await FromPluginsAsync(track, cancel);

            // The song may have changed while the picture was on its way.
            if (path is not null && _player.CurrentTrack == track) _player.ArtworkPath = path;
        }
        catch (OperationCanceledException)
        {
            // Another song was loaded.
        }
    }

    private async Task<string?> FromPluginsAsync(TrackSummary track, CancellationToken cancellationToken)
    {
        if (_remembered is null || _plugins is null) return null;

        _asked = _plugins.Asking;
        // What was remembered is on this computer already, so it is shown whatever the setting says.
        if (await _remembered.FindCoverAsync(track.RecordingId, cancellationToken) is { } known) return known;
        if (!_settings.DownloadArtworkEnabled) return null;

        await foreach (var offer in _plugins.OffersAsync(track, cancellationToken))
        {
            // A link that gives no picture is no answer: the next plugin is asked.
            if (await _links.FetchAsync(offer.Url, offer.Sha256, cancellationToken) is not { } path) continue;

            await _remembered.RememberCoverAsync(track.RecordingId, offer.PluginId, offer.Url, offer.Sha256,
                CancellationToken.None);
            return path;
        }

        return null;
    }
}