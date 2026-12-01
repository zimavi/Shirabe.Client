using Shirabe.Client.Christmas;
using Shirabe.Client.ViewModels;
using Shirabe.Core.Library;
using Shirabe.Core.Playback;

using Xunit;

namespace Shirabe.Tests;

public class UiSoundsTests
{
    private readonly Effects _effects = new();
    private readonly Clock _clock = new();
    private readonly UiSounds _sounds;
    private bool _enabled = true;
    private bool _playing;
    private int _loads;

    public UiSoundsTests()
    {
        SynchronizationContext.SetSynchronizationContext(null); // run UI-thread hops inline
        _sounds = new UiSounds(_effects, sound =>
        {
            _loads++;
            return [(byte)sound];
        }, () => _enabled, () => _playing, _clock);
    }

    [Fact]
    public void A_sound_is_read_once_and_played_every_time()
    {
        _sounds.Play(UiSound.Add);
        _clock.Pass();
        _sounds.Play(UiSound.Add);

        Assert.Equal([UiSound.Add, UiSound.Add], _effects.Played);
        Assert.Equal(1, _loads);
    }

    [Fact]
    public void Nothing_sounds_when_switched_off_or_over_music()
    {
        _enabled = false;
        _sounds.Play(UiSound.Toggle);
        _enabled = true;
        _playing = true;
        _sounds.Play(UiSound.Toggle);

        Assert.Empty(_effects.Played);
    }

    [Fact]
    public void Sounds_that_come_at_once_are_heard_as_one()
    {
        _sounds.Play(UiSound.Add);
        _clock.Pass(milliseconds: 20);
        _sounds.Play(UiSound.Notify);
        _clock.Pass(milliseconds: 100);
        _sounds.Play(UiSound.Toggle);

        Assert.Equal([UiSound.Add, UiSound.Toggle], _effects.Played);
    }

    [Fact]
    public void A_new_page_and_a_notification_sound_but_a_dismissed_one_does_not()
    {
        var shell = new MainViewModel(null, null, null);
        _sounds.Attach(shell);

        shell.CurrentPage = shell.Settings;
        _clock.Pass();
        var notification = shell.Notifications.Show("Title", "Message");
        _clock.Pass();
        shell.Notifications.Dismiss(notification);

        Assert.Equal([UiSound.Navigate, UiSound.Notify], _effects.Played);
    }

    [Fact]
    public async Task Queueing_a_song_sounds_but_starting_to_play_one_does_not()
    {
        var player = new PlayerViewModel(new FakeAudioPlayer());
        _sounds.Attach(new MainViewModel(player, null, null));
        var song = new TrackSummary(Guid.NewGuid(), "One", null, null, null, "file:///one.flac");

        await player.EnqueueAsync(song); // nothing queued yet: it plays
        Assert.Empty(_effects.Played);

        await player.EnqueueAsync(song);
        _clock.Pass();
        await player.PlayNextAsync([song]);

        Assert.Equal([UiSound.Add, UiSound.Add], _effects.Played);
    }

    [Fact]
    public void Every_sound_has_a_short_wav_file()
    {
        var folder = Path.Combine(LocalizationTests.ClientFolder(), "Assets", "Sounds");

        Assert.All(Enum.GetValues<UiSound>(), sound =>
        {
            var file = File.ReadAllBytes(Path.Combine(folder, sound.ToString().ToLowerInvariant() + ".wav"));
            Assert.Equal("RIFF"u8.ToArray(), file[..4]);
            Assert.InRange(file.Length, 1000, 44100); // under half a second of 16-bit mono
        });
    }

    private sealed class Effects : ISoundEffects
    {
        public List<UiSound> Played { get; } = [];

        public void PlayEffect(byte[] wav) => Played.Add((UiSound)wav[0]);
    }

    private sealed class Clock : TimeProvider
    {
        private long _now;

        public override long TimestampFrequency => 1000;

        public override long GetTimestamp() => _now;

        public void Pass(int milliseconds = 1000) => _now += milliseconds;
    }
}