using Shirabe.Plugins.Packaging;

namespace Shirabe.PluginHost;

/// <summary>A plugin that is running, in a process of its own (<see cref="RemotePlugin"/>) or in Shirabe's (<see cref="LoadedPlugin"/>).</summary>
internal interface IRunningPlugin
{
    PluginManifest Manifest { get; }

    /// <summary>What the plugin was given; its providers are registered here.</summary>
    PluginHostApi Host { get; }

    PluginIsolation Isolation { get; }

    /// <summary>Completes with the reason if the plugin ends without being stopped.</summary>
    Task<string> Died { get; }

    /// <returns>Whether the plugin is gone from memory. If not, only a restart of Shirabe frees it.</returns>
    Task<bool> StopAsync(TimeSpan timeout);
}