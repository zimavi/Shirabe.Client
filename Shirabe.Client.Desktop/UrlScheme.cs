using System;
using System.Diagnostics;
using System.IO;
using System.Security;

using Microsoft.Win32;

using Shirabe.Client.Services;

namespace Shirabe.Client.Desktop;

/// <summary>
/// Tells the system, for this user, that this copy opens <c>shirabe://</c> links. Done at every start, so links go to
/// the copy last run. Packages on Linux say it in their desktop file instead.
/// </summary>
static class UrlScheme
{
    private const string WindowsKey = @"Software\Classes\shirabe";
    private const string DesktopFile = "shirabe-url.desktop";

    public static void Register()
    {
        // Run through "dotnet Shirabe.dll", the path is dotnet's, which is no use to a link.
        if (Environment.ProcessPath is not { } exe ||
            Path.GetFileNameWithoutExtension(exe).Equals("dotnet", StringComparison.OrdinalIgnoreCase)) return;

        try
        {
            if (OperatingSystem.IsWindows())
            {
                using var key = Registry.CurrentUser.CreateSubKey(WindowsKey);
                key.SetValue("", "URL:Shirabe room invite");
                key.SetValue("URL Protocol", "");
                using var command = key.CreateSubKey(@"shell\open\command");
                command.SetValue("", $"\"{exe}\" \"%1\"");
            }
            else if (OperatingSystem.IsLinux())
                RegisterLinux(Environment.GetEnvironmentVariable("APPIMAGE") ?? exe);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or SecurityException
                                      or System.ComponentModel.Win32Exception)
        {
            Trace.WriteLine($"Links to Shirabe could not be set up: {e.Message}");
        }
    }

    /// <summary>For the uninstaller (Windows).</summary>
    public static void Unregister()
    {
        if (!OperatingSystem.IsWindows()) return;
        Registry.CurrentUser.DeleteSubKeyTree(WindowsKey, throwOnMissingSubKey: false);
        // The one Discord invites start the app with.
        Registry.CurrentUser.DeleteSubKeyTree($@"Software\Classes\discord-{DiscordPresence.ApplicationId}",
            throwOnMissingSubKey: false);
    }

    private static void RegisterLinux(string exe)
    {
        if (Environment.GetEnvironmentVariable("FLATPAK_ID") is not null || exe.StartsWith("/usr/") ||
            exe.StartsWith("/opt/")) return;

        var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "applications");
        var path = Path.Combine(folder, DesktopFile);
        // Quoted as the desktop entry rules want it.
        var quoted = exe.Replace(@"\", @"\\").Replace("\"", "\\\"").Replace("%", "%%");
        var entry = $"""
                     [Desktop Entry]
                     Type=Application
                     Name=Shirabe
                     Exec="{quoted}" %u
                     NoDisplay=true
                     MimeType=x-scheme-handler/shirabe;

                     """;
        if (File.Exists(path) && File.ReadAllText(path) == entry) return;

        Directory.CreateDirectory(folder);
        File.WriteAllText(path, entry);
        using var _ = Process.Start("xdg-mime", ["default", DesktopFile, "x-scheme-handler/shirabe"]);
    }
}