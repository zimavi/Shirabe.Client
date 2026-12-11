using Shirabe.Audio;
using Shirabe.Client.Localization;
using Shirabe.PluginHost;

namespace Shirabe.Client.Plugins;

/// <summary>Keeps the sound effects of the running plugins in the player's audio chain, as the user switches plugins and permissions.</summary>
internal sealed class PluginEffects
{
    private readonly PluginManager _plugins;
    private readonly HibikiAudioPlayer _player;
    private readonly Action<string, string> _log;

    public PluginEffects(PluginManager plugins, HibikiAudioPlayer player, Action<string, string> log)
    {
        (_plugins, _player, _log) = (plugins, player, log);
        plugins.Changed += (_, _) => Sync();
        player.PluginEffectFailed += (_, failure) => Report(failure.Effect, failure.Error, "Plugins_EffectStopped");
        Sync();
    }

    // To the plugin's log, and to its card.
    private void Report(PluginEffect effect, Exception error, string textKey)
    {
        var id = ((PluginDspFactory)effect.Key).PluginId;
        var text = Loc.Get(textKey, effect.Name, error.Message);
        _log(id, text);
        _plugins.SetEffectProblem(id, text);
    }

    private void Sync()
    {
        try
        {
            var wanted = _plugins.DspFactories.Select(f => new PluginEffect(f, f.Name, f.Stage, f.Create)).ToList();
            foreach (var (effect, error) in _player.SetPluginEffects(wanted)) Report(effect, error, "Plugins_EffectNotAdded");
        }
        catch (Exception ex)
        {
            _log("shirabe", "The sound effects of plugins could not be updated: " + ex.Message);
        }
    }
}