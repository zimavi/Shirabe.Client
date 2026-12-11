using Hibiki.Audio.Pipeline;

using Shirabe.Plugins;

namespace Shirabe.Audio;

/// <summary>A sound effect a plugin offers. <paramref name="Key"/> tells it from the others (compared with Equals).</summary>
/// <param name="Create">Makes a new processor, or null when there is none to make.</param>
public sealed record PluginEffect(object Key, string Name, DspStage Stage, Func<IDspProcessor?> Create);

/// <summary>An effect that threw and was switched off by the engine.</summary>
public sealed record PluginEffectFailure(PluginEffect Effect, Exception Error);

/// <summary>
/// Keeps the engine's chain in line with the effects the plugins offer. The plugin's processor never meets a Hibiki type:
/// <see cref="PluginDspAdapter"/> stands between them.
/// </summary>
internal sealed class PluginEffectChain(IAudioPipeline pipeline)
{
    // Plugin effects run after the built-in ones of their stage, in the order given.
    private const int FirstPriority = 1;

    private readonly object _gate = new();
    private readonly List<object> _failed = [];
    private List<Active> _active = [];

    private sealed record Active(PluginEffect Effect, int Priority, IAudioRegistration Registration);

    /// <param name="wanted">The effects, in the user's plugin order.</param>
    /// <returns>The effects that could not be added; one that failed is not tried again until it has been left out once.</returns>
    public IReadOnlyList<(PluginEffect Effect, Exception Error)> Set(IReadOnlyList<PluginEffect> wanted)
    {
        var failures = new List<(PluginEffect, Exception)>();
        lock (_gate)
        {
            _failed.RemoveAll(key => !wanted.Any(e => e.Key.Equals(key)));
            var next = new List<Active>();
            var drop = new List<Active>(_active);
            var added = new List<(Active Entry, PluginDspAdapter Adapter)>();
            try
            {
                pipeline.Update(() =>
                {
                    for (var i = 0; i < wanted.Count; i++)
                    {
                        var effect = wanted[i];
                        var priority = FirstPriority + i;
                        var same = _active.Find(a => a.Effect.Key.Equals(effect.Key) && a.Priority == priority);
                        if (same is not null)
                        {
                            next.Add(same);
                            drop.Remove(same);
                            continue;
                        }

                        if (_failed.Any(key => key.Equals(effect.Key))) continue;

                        PluginDspAdapter? adapter = null;
                        try
                        {
                            if (effect.Create() is not { } processor) continue;

                            adapter = new PluginDspAdapter(processor);
                            var registration = pipeline.Register(StageOf(effect.Stage), adapter, priority);
                            var entry = new Active(effect, priority, registration);
                            next.Add(entry);
                            added.Add((entry, adapter));
                        }
                        catch (Exception ex)
                        {
                            adapter?.Dispose();
                            _failed.Add(effect.Key);
                            failures.Add((effect, ex));
                        }
                    }

                    foreach (var gone in drop) gone.Registration.Dispose();
                });
            }
            catch
            {
                // Nothing took effect, and the processors made inside stay with us.
                foreach (var (entry, adapter) in added)
                {
                    entry.Registration.Dispose();
                    adapter.Dispose();
                }

                throw;
            }

            _active = next;
        }

        return failures;
    }

    /// <returns>The effect in the chain that threw <paramref name="failure"/>, if there is one.</returns>
    public PluginEffect? Find(Exception failure)
    {
        lock (_gate) return _active.Find(a => ReferenceEquals(a.Registration.Failure, failure))?.Effect;
    }

    private static AudioPipelineStage StageOf(DspStage stage) => stage switch
    {
        DspStage.Input => AudioPipelineStage.Input,
        DspStage.PreProcessing => AudioPipelineStage.PreProcessing,
        DspStage.Character => AudioPipelineStage.Character,
        DspStage.Dynamics => AudioPipelineStage.Dynamics,
        DspStage.Spatial => AudioPipelineStage.Spatial,
        DspStage.PostProcessing => AudioPipelineStage.PostProcessing,
        _ => throw new ArgumentOutOfRangeException(nameof(stage)),
    };
}