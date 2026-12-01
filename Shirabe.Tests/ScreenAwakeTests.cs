using Shirabe.Client.Immersive;
using Shirabe.Client.Services;
using Shirabe.Client.ViewModels;
using Shirabe.Core.Library;

using Tmds.DBus;

using Xunit;

namespace Shirabe.Tests;

public class ScreenAwakeTests
{
    private readonly FakeScreen _screen = new();
    private readonly AppSettings _settings = new();
    private readonly PlayerViewModel _player;
    private readonly ImmersiveViewModel _immersive;
    private readonly ScreenAwakeKeeper _keeper;

    public ScreenAwakeTests()
    {
        SynchronizationContext.SetSynchronizationContext(null);
        _player = new PlayerViewModel(new FakeAudioPlayer());
        _immersive = new ImmersiveViewModel(_player, null, _settings);
        _keeper = new ScreenAwakeKeeper(_screen, _immersive, _player, _settings);
    }

    private Task Play() => _player.PlayAsync(new TrackSummary(Guid.NewGuid(), "A", null, null, null,
        new Uri(Path.Combine(Path.GetTempPath(), "a.mp3")).AbsoluteUri));

    [Fact]
    public async Task It_is_awake_only_while_immersive_mode_shows_a_playing_song()
    {
        await Play();
        Assert.Empty(_screen.Calls);

        _immersive.ToggleCommand.Execute(null);
        _player.Pause();
        _player.Play();
        _immersive.Close();

        Assert.Equal([true, false, true, false], _screen.Calls);
    }

    [Fact]
    public async Task A_hidden_window_and_the_setting_let_the_screen_sleep()
    {
        await Play();
        _immersive.ToggleCommand.Execute(null);

        _keeper.IsWindowShown = false;
        _keeper.IsWindowShown = true;
        _settings.KeepScreenAwake = false;
        _player.Pause();
        _player.Play(); // switched off: nothing more is asked

        Assert.Equal([true, false, true, false], _screen.Calls);
    }

    [Fact]
    public async Task A_request_waits_for_the_one_before_it_and_a_failure_does_not_stop_the_next()
    {
        await Play();
        var first = _screen.Next = new TaskCompletionSource();
        _immersive.ToggleCommand.Execute(null);
        _immersive.Close();
        Assert.Equal([true], _screen.Calls);

        first.SetException(new InvalidOperationException("no"));
        await _keeper.Applied;

        Assert.Equal([true, false], _screen.Calls);
    }

    // Needs a Linux session bus, e.g. dbus-run-session -- dotnet test ...
    [Fact]
    public async Task Over_the_bus_the_screen_saver_service_is_asked_and_told_when_it_is_over()
    {
        Assert.SkipUnless(
            OperatingSystem.IsLinux() && Environment.GetEnvironmentVariable("DBUS_SESSION_BUS_ADDRESS") is not null,
            "There is no Linux session bus.");
        var name = $"app.shirabe.tests.ScreenSaver{Environment.ProcessId}";
        var service = new FakeScreenSaver();
        using var server = new Connection(Address.Session!);
        await server.ConnectAsync();
        await server.RegisterObjectAsync(service);
        await server.RegisterServiceAsync(name, ServiceRegistrationOptions.None);
        using var screen = new LinuxScreenAwake(name);

        await screen.SetAsync(true);
        await screen.SetAsync(true);
        await screen.SetAsync(false);

        Assert.Equal(["Inhibit Shirabe", "UnInhibit 7"], service.Calls);
    }

    private sealed class FakeScreen : IScreenAwake
    {
        public List<bool> Calls { get; } = [];

        /// <summary>The answer to the next call; without one it is answered at once.</summary>
        public TaskCompletionSource? Next { get; set; }

        public Task SetAsync(bool awake)
        {
            Calls.Add(awake);
            var answer = Next?.Task ?? Task.CompletedTask;
            Next = null;
            return answer;
        }
    }

    public sealed class FakeScreenSaver : IFreedesktopScreenSaver
    {
        public List<string> Calls { get; } = [];

        public ObjectPath ObjectPath => new("/org/freedesktop/ScreenSaver");

        public Task<uint> InhibitAsync(string applicationName, string reason)
        {
            Calls.Add($"Inhibit {applicationName}");
            return Task.FromResult(7u);
        }

        public Task UnInhibitAsync(uint cookie)
        {
            Calls.Add($"UnInhibit {cookie}");
            return Task.CompletedTask;
        }
    }
}