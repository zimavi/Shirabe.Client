using System.Reflection;

using Shirabe.Plugins;

namespace Shirabe.PluginHost;

/// <summary>
/// A DSP effect of a running in-process plugin. <see cref="Create"/> refuses a processor whose <c>Process</c> or <c>Reset</c>
/// lacks <see cref="RealTimeSafeAttribute"/>, which the analyzer of the SDK would have required at build time; a plugin
/// built without it is stopped here instead.
/// </summary>
public sealed class PluginDspFactory
{
    private readonly IDspProcessorFactory _factory;
    private readonly Action<string> _log;

    internal PluginDspFactory(string pluginId, string pluginName, IDspProcessorFactory factory, Action<string> log)
    {
        PluginId = pluginId;
        PluginName = pluginName;
        (_factory, _log) = (factory, log);
        Name = factory.Name;
        Stage = factory.Stage;
    }

    public string PluginId { get; }

    public string PluginName { get; }

    public string Name { get; }

    public DspStage Stage { get; }

    /// <summary>The same plugin effect, also when this wrapper was made by another call.</summary>
    public override bool Equals(object? obj) => obj is PluginDspFactory other && ReferenceEquals(_factory, other._factory);

    public override int GetHashCode() => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(_factory);

    /// <returns>A new processor, or null (with a line in the plugin's log) when the plugin failed or the processor is not marked.</returns>
    public IDspProcessor? Create()
    {
        IDspProcessor? processor = null;
        try
        {
            processor = _factory.Create();
            if (UnmarkedMember(processor.GetType()) is { } member)
            {
                _log($"{Name} was refused: {member} is not marked [RealTimeSafe].");
                Discard(processor);
                return null;
            }

            return processor;
        }
        catch (Exception ex)
        {
            _log($"{Name} could not be created: {ex.Message}");
            Discard(processor);
            return null;
        }
    }

    // By name, as the attribute may come from the plugin's own copy of the contract.
    private static string? UnmarkedMember(Type type)
    {
        var map = type.GetInterfaceMap(typeof(IDspProcessor));
        for (var i = 0; i < map.InterfaceMethods.Length; i++)
        {
            var name = map.InterfaceMethods[i].Name;
            if (name is not (nameof(IDspProcessor.Process) or nameof(IDspProcessor.Reset))) continue;

            if (!map.TargetMethods[i].CustomAttributes.Any(a => a.AttributeType.Name == nameof(RealTimeSafeAttribute))) return name;
        }

        return null;
    }

    private static void Discard(IDspProcessor? processor)
    {
        try
        {
            processor?.Dispose();
        }
        catch (Exception)
        {
            // Already refused; nothing more to say about it.
        }
    }
}