using System.Reflection;
using System.Runtime.CompilerServices;

using Hibiki.Audio;
using Hibiki.Audio.Pipeline;

using Shirabe.Plugins;

namespace Shirabe.Audio;

/// <summary>
/// A plugin's processor as a Hibiki one. Before the audio thread sees it, the code it will run is compiled and a few
/// blocks of noise are run through it, so that the first block heard is not the one that makes the runtime compile
/// the processor or load a type.
/// </summary>
internal sealed class PluginDspAdapter(IDspProcessor inner) : IAudioProcessor
{
    private const int WarmUpBlocks = 4;

    public void Prepare(AudioFormat format, int maximumBlockSize)
    {
        inner.Prepare(new DspFormat(format.SampleRate, format.Channels), maximumBlockSize);
        CompileMarkedMethods(inner.GetType().Assembly);

        var noise = new float[maximumBlockSize * format.Channels];
        var random = new Random(1);
        for (var block = 0; block < WarmUpBlocks; block++)
        {
            for (var i = 0; i < noise.Length; i++) noise[i] = random.NextSingle() * 2 - 1;
            inner.Process(noise);
        }

        inner.Reset();
    }

    // Read by the engine after Prepare, which is where a plugin works it out.
    public int LatencyFrames => inner.LatencyFrames;

    public void Process(Span<float> samples, in AudioProcessingContext context) => inner.Process(samples);

    public void Reset() => inner.Reset();

    public void Dispose() => inner.Dispose();

    // By name, like the host's check at registration: the plugin may carry its own copy of the attribute.
    private static void CompileMarkedMethods(Assembly assembly)
    {
        const BindingFlags All = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic
            | BindingFlags.DeclaredOnly;
        Type[] types;
        try
        {
            types = assembly.GetTypes();
        }
        catch (ReflectionTypeLoadException ex)
        {
            types = [.. ex.Types.OfType<Type>()];
        }

        foreach (var type in types.Where(t => !t.ContainsGenericParameters))
        {
            foreach (var method in type.GetMethods(All).Cast<MethodBase>().Concat(type.GetConstructors(All)))
            {
                if (method.IsAbstract || method.ContainsGenericParameters
                    || !method.CustomAttributes.Any(a => a.AttributeType.Name == nameof(RealTimeSafeAttribute))) continue;

                try
                {
                    RuntimeHelpers.RunClassConstructor(type.TypeHandle);
                    RuntimeHelpers.PrepareMethod(method.MethodHandle);
                }
                catch (Exception)
                {
                    // Left to be compiled when first called; the noise blocks still run most of it.
                }
            }
        }
    }
}