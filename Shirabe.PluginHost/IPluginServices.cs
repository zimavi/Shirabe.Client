using Shirabe.Plugins;

namespace Shirabe.PluginHost;

/// <summary>
/// What the app provides to the plugin host: the player, the queue, secure storage, settings and notifications. The host
/// puts a permission check in front of each of them, so the implementation does not check permissions itself. Calls may
/// come from any thread but the interface thread.
/// </summary>
public interface IPluginServices
{
    IPlayback Playback { get; }

    IQueue Queue { get; }

    /// <summary>Secure storage. The host adds the plugin's id to every name, so plugins cannot read each other's secrets.</summary>
    ISecrets Secrets { get; }

    string Language { get; }

    event EventHandler? LanguageChanged;

    void Log(string pluginId, string message);

    void Notify(string pluginId, string message);

    /// <summary>Deletes what the app itself keeps for a plugin whose data the user asked to have deleted.</summary>
    Task DeleteDataAsync(string pluginId);
}