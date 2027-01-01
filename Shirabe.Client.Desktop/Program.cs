using System;

using Avalonia;

using Shirabe.Client.Services;
using Shirabe.Library;

using Velopack;

namespace Shirabe.Client.Desktop;

sealed class Program
{
    // Initialization code. Don't use any Avalonia, third-party APIs or any
    // SynchronizationContext-reliant code before AppMain is called: things aren't initialized
    // yet and stuff might break.
    [STAThread]
    public static void Main(string[] args)
    {
        var velopack = VelopackApp.Build();
        if (OperatingSystem.IsWindows()) velopack.OnBeforeUninstallFastCallback(_ => UrlScheme.Unregister());
        velopack.Run();
        DebugLog.Attach(); // Debug builds: every thrown exception goes to the console

        // One Shirabe per data folder: a second start gives what it was asked to open to the first.
        using var instance = SingleInstance.Claim(DataFolder.Locate(), args);
        if (instance is null) return;

        UrlScheme.Register();
        _instance = instance;
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    private static SingleInstance? _instance;

    // Avalonia configuration, don't remove; also used by visual designer.
    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure(() => new App
        {
            Instance = _instance,
            UpdateSource = channel =>
                (IReleaseSource?)VelopackUpdater.TryCreate(channel) ?? new GitHubReleases(channel),
#if WINDOWS
            MediaCentre = window => window.TryGetPlatformHandle() is { } handle
                ? new WindowsMediaCentre(handle.Handle)
                : null,
#endif
        })
            .UsePlatformDetect()
            .UseWaylandWithFallback()
            .With(new X11PlatformOptions { EnableMultiTouch = true })
            .With(new WaylandPlatformOptions())
            .WithInterFont()
            .LogToTrace();
}