using Shirabe.Client.Immersive;
using Shirabe.Client.ViewModels;

using Xunit;

namespace Shirabe.Tests;

public class ImmersiveLayoutTests
{
    [Fact]
    public void The_cover_and_the_text_grow_with_the_window_within_limits()
    {
        Assert.Equal(520, ImmersiveLayout.NowPlayingWidth(560));
        Assert.Equal(669.6, ImmersiveLayout.NowPlayingWidth(1080), 3);
        Assert.Equal(1024, ImmersiveLayout.NowPlayingWidth(4000));

        Assert.Equal(18, ImmersiveLayout.LyricsTextSize(300, 300));
        Assert.True(ImmersiveLayout.LyricsTextSize(1024, 1000) > ImmersiveLayout.LyricsTextSize(460, 490));
        Assert.Equal(20, ImmersiveLayout.LyricsTextSize(420, 2000)); // narrow and tall: the width decides
        Assert.Equal(96, ImmersiveLayout.LyricsTextSize(9000, 9000));
    }

    [Fact]
    public void Idle_the_cover_moves_down_by_half_the_hidden_controls_less_what_it_already_is_below_the_middle()
    {
        Assert.Equal(53, ImmersiveLayout.IdleShift(130, 12));
        Assert.Equal(0, ImmersiveLayout.IdleShift(0, 12)); // never upwards
    }

    [Fact]
    public void A_fitted_size_stands_in_for_the_setting_and_takes_the_smaller_texts_with_it()
    {
        var lyrics = new LyricsViewModel(new PlayerViewModel(new FakeAudioPlayer()), null) { FittedFontSize = 40 };

        Assert.Equal(40, lyrics.FontSize);
        Assert.Equal(30, lyrics.TranslationFontSize);
    }
}