using Shirabe.PluginHost;
using Shirabe.Plugins;
using Shirabe.Plugins.Packaging;

using Xunit;

namespace Shirabe.Tests;

/// <summary>Sound effects from plugins: who may offer one, and what the host checks before it hands one out.</summary>
public sealed class PluginDspTests : PluginHostTestBase
{
    private string PackWithDsp() => Pack(m => Copy(m, permissions: [.. m.Permissions, PluginPermissions.AudioDsp],
        isolation: PluginManifest.InProcessIsolation));

    private async Task<PluginManager> RunningWithEffect(string behavior = "dsp-gain")
    {
        Behave(behavior);
        var manager = NewManager();
        var info = await manager.InstallAsync(PackWithDsp());
        await manager.EnableAsync(Id, AllAllowed(info));
        await manager.AllowFullAccessAsync(Id, true);
        return manager;
    }

    [Fact]
    public async Task An_in_process_plugin_with_the_permission_offers_its_effect()
    {
        var manager = await RunningWithEffect();

        var effect = Assert.Single(manager.DspFactories);
        Assert.Equal((Id, "Halve", DspStage.Character), (effect.PluginId, effect.Name, effect.Stage));
        using var processor = effect.Create()!;
        float[] samples = [1f, -0.5f];
        processor.Process(samples);
        Assert.Equal([0.5f, -0.25f], samples);
    }

    [Fact]
    public async Task An_effect_goes_when_the_permission_is_revoked_or_the_plugin_is_disabled()
    {
        var manager = await RunningWithEffect();

        manager.SetPermission(Id, PluginPermissions.AudioDsp, false);
        Assert.Empty(manager.DspFactories);

        manager.SetPermission(Id, PluginPermissions.AudioDsp, true);
        Assert.Single(manager.DspFactories);

        await manager.DisableAsync(Id);
        Assert.Empty(manager.DspFactories);
    }

    [Fact]
    public async Task A_processor_without_the_real_time_mark_is_refused()
    {
        var manager = await RunningWithEffect("dsp-unmarked");

        Assert.Null(Assert.Single(manager.DspFactories).Create());
        Assert.Contains(_services.Logs, l => l.Contains("Process is not marked [RealTimeSafe]"));
    }

    [Fact]
    public async Task A_plugin_that_runs_in_its_own_process_cannot_register_an_effect()
    {
        Behave("dsp-gain");
        var manager = NewManager();
        var info = await manager.InstallAsync(Pack());

        await manager.EnableAsync(Id, AllAllowed(info));

        Assert.Equal(PluginStatus.Failed, manager.Find(Id)!.Status);
        Assert.Empty(manager.DspFactories);
    }

    [Fact]
    public async Task A_problem_with_an_effect_shows_on_the_plugin_until_it_is_unloaded()
    {
        var manager = await RunningWithEffect();

        manager.SetEffectProblem(Id, "It failed.");
        Assert.Equal("It failed.", manager.Find(Id)!.EffectProblem);

        await manager.DisableAsync(Id);
        Assert.Null(manager.Find(Id)!.EffectProblem);
        manager.SetEffectProblem(Id, "Too late.");
        Assert.Null(manager.Find(Id)!.EffectProblem);
    }
}