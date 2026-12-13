using Shirabe.Core.Playback;

namespace Shirabe.Client.Immersive;

/// <summary>
/// Turns what is heard into how much the background swells: each band against its own recent loudest, so that a quiet
/// recording moves it too, rising fast and falling slowly.
/// </summary>
internal sealed class BackdropReaction
{
    private const double AttackSeconds = 0.05, ReleaseSeconds = 0.3;
    private const double MemorySeconds = 8; // how long a loud part keeps the rest small
    private const float Floor = 0.02f; // what is quieter than this is not made large

    private float _bassPeak = Floor, _midPeak = Floor, _treblePeak = Floor;

    /// <summary>Each 0 (still) to 1.</summary>
    public AudioLevels Swell { get; private set; }

    public bool IsSettled => Swell == default;

    public void Advance(AudioLevels heard, double seconds, ImmersiveReaction strength)
    {
        var scale = strength switch
        {
            ImmersiveReaction.Lively => 1f,
            ImmersiveReaction.Subtle => 0.45f,
            _ => 0f,
        };
        Swell = new AudioLevels(
            Follow(Swell.Bass, heard.Bass, ref _bassPeak, seconds, scale),
            Follow(Swell.Mid, heard.Mid, ref _midPeak, seconds, scale),
            Follow(Swell.Treble, heard.Treble, ref _treblePeak, seconds, scale));
    }

    private static float Follow(float from, float heard, ref float peak, double seconds, float scale)
    {
        peak = Math.Max(Floor, Math.Max(heard, peak * (float)Math.Exp(-seconds / MemorySeconds)));
        var share = heard / peak;
        var to = share * share * scale; // squared: beats stand out from what carries on under them
        var step = 1 - Math.Exp(-seconds / (to > from ? AttackSeconds : ReleaseSeconds));
        var value = from + (to - from) * (float)step;
        return to == 0 && value < 0.002f ? 0 : value;
    }
}