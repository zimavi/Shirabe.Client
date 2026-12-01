using Shirabe.Client.Views;

using Xunit;

namespace Shirabe.Tests;

public class LyricsWaveTests
{
    private static double At(double milliseconds, int rowsBelow) =>
        LyricsWave.Offset(100, TimeSpan.FromMilliseconds(milliseconds), rowsBelow);

    [Fact]
    public void Each_row_below_the_current_one_starts_a_little_later_and_all_arrive()
    {
        Assert.Equal(100, At(0, 0));
        Assert.True(At(100, -3) < 100);
        Assert.Equal(At(100, -3), At(100, 0)); // rows above start with the current one
        Assert.Equal(100, At(40, 1)); // not yet off
        Assert.True(At(100, 0) < At(100, 1) && At(100, 1) < At(100, 2));
        Assert.Equal(At(300, 8), At(300, 50)); // the delay has a limit
        Assert.Equal(0, At(720, 50));
        Assert.True(LyricsWave.IsOver(TimeSpan.FromMilliseconds(720)));
        Assert.False(LyricsWave.IsOver(TimeSpan.FromMilliseconds(719)));
    }
}