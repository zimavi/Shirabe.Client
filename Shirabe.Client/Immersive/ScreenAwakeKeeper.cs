using System.Diagnostics;

using Shirabe.Client.Services;
using Shirabe.Client.ViewModels;

namespace Shirabe.Client.Immersive;

/// <summary>
/// Keeps the screen awake while immersive mode is open on a song that is playing, in a window that can be seen, unless
/// the setting says not to.
/// </summary>
public sealed class ScreenAwakeKeeper
{
    private readonly IScreenAwake _screen;
    private readonly ImmersiveViewModel _immersive;
    private readonly PlayerViewModel _player;
    private readonly AppSettings _settings;
    private bool _wanted;

    public ScreenAwakeKeeper(IScreenAwake screen, ImmersiveViewModel immersive, PlayerViewModel player,
        AppSettings settings)
    {
        _screen = screen;
        _immersive = immersive;
        _player = player;
        _settings = settings;
        immersive.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ImmersiveViewModel.IsOpen)) Update();
        };
        player.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(PlayerViewModel.IsPlaying)) Update();
        };
        settings.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(AppSettings.KeepScreenAwake)) Update();
        };
        Update();
    }

    /// <summary>False while the window is minimised or in the tray.</summary>
    public bool IsWindowShown
    {
        get;
        set
        {
            field = value;
            Update();
        }
    } = true;

    /// <summary>Finishes when every request made so far has been answered.</summary>
    public Task Applied { get; private set; } = Task.CompletedTask;

    private void Update()
    {
        var wanted = _settings.KeepScreenAwake && _immersive.IsOpen && _player.IsPlaying && IsWindowShown;
        if (wanted == _wanted) return;

        _wanted = wanted;
        Applied = ApplyAsync(Applied, wanted);
    }

    private async Task ApplyAsync(Task before, bool wanted)
    {
        await before; // never two calls at once, and in the order they were made
        try
        {
            await _screen.SetAsync(wanted);
        }
        catch (Exception ex) // an extra: whatever goes wrong, the player has to keep working
        {
            Trace.WriteLine($"The screen cannot be kept awake: {ex.Message}");
        }
    }
}