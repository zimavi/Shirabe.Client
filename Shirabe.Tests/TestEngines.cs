using Shirabe.Audio;
using Shirabe.Core.Playback;

using Xunit;

namespace Shirabe.Tests;

/// <summary>The real engines, without a sound. A test is skipped when the engine's native library is missing.</summary>
internal static class TestEngines
{
    public static BassAudioPlayer Bass()
    {
        try
        {
            _ = ManagedBass.Bass.Version;
        }
        catch (DllNotFoundException)
        {
            Assert.Skip("The BASS native library is missing, see native/README.md.");
        }

        return new BassAudioPlayer(device: 0);
    }

    public static MpvAudioPlayer Mpv(string audioOutput = "null",
        IReadOnlyDictionary<string, string>? options = null)
    {
        try
        {
            return new MpvAudioPlayer(audioOutput, options);
        }
        catch (DllNotFoundException)
        {
            Assert.Skip("libmpv is missing, see native/README.md.");
            return null!;
        }
    }

    public static IAudioPlayer Create(string name) => name == "bass" ? Bass() : Mpv();
}