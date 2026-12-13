using Shirabe.Client.Immersive;
using Shirabe.Client.Services;
using Shirabe.Core.Playback;

using Xunit;

namespace Shirabe.Tests;

public class BackdropReactionTests
{
    private static void Hear(BackdropReaction reaction, float level, double seconds,
        ImmersiveReaction strength = ImmersiveReaction.Lively)
    {
        for (var i = 0; i < seconds * 30; i++)
            reaction.Advance(new AudioLevels(level, level, level), 1.0 / 30, strength);
    }

    [Fact]
    public void A_quiet_recording_swells_as_much_as_a_loud_one()
    {
        var quiet = new BackdropReaction();
        var loud = new BackdropReaction();
        Hear(quiet, 0.05f, 1);
        Hear(loud, 0.8f, 1);

        Assert.InRange(quiet.Swell.Bass, 0.99f, 1f);
        Assert.InRange(loud.Swell.Bass, 0.99f, 1f);
    }

    [Fact]
    public void It_rises_fast_falls_slowly_and_comes_to_rest()
    {
        var reaction = new BackdropReaction();
        Hear(reaction, 0.5f, 0.1);
        Assert.True(reaction.Swell.Bass > 0.8f);

        Hear(reaction, 0, 0.1);
        Assert.InRange(reaction.Swell.Bass, 0.4f, 0.8f);

        Hear(reaction, 0, 3);
        Assert.True(reaction.IsSettled);
    }

    [Fact]
    public void The_strength_scales_it_and_off_leaves_it_still()
    {
        var subtle = new BackdropReaction();
        var off = new BackdropReaction();
        Hear(subtle, 0.5f, 1, ImmersiveReaction.Subtle);
        Hear(off, 0.5f, 1, ImmersiveReaction.Off);

        Assert.InRange(subtle.Swell.Mid, 0.4f, 0.5f);
        Assert.True(off.IsSettled);
    }

    [Fact]
    public void It_is_subtle_until_chosen_otherwise() =>
        Assert.Equal(ImmersiveReaction.Subtle, new AppSettings().ImmersiveReaction);
}