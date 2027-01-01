using CommunityToolkit.Mvvm.Input;

using Shirabe.Client.Services;

namespace Shirabe.Client.ViewModels;

/// <summary>An open-source component the app is built with, shown on the About page. Names and licenses are not translated.</summary>
public sealed record ThirdPartyComponent(string Name, string License, string Url);

/// <summary>Version, license, credits and the notices the licenses of what we ship ask for.</summary>
public sealed partial class AboutViewModel : SettingsPageViewModel
{
    public AboutViewModel() : this(AppVersion.Current)
    {
    }

    public AboutViewModel(AppVersion app) : base("About_Title", "About_Description", "Icon.Settings.About")
    {
        Version = app.Version;
        Commit = app.Commit;
    }

    public string Version { get; }

    public string? Commit { get; }

    public bool HasCommit => Commit is not null;

    /// <summary>
    /// Opens "What's new" with every release the build knows of; set by the app. Null: it knows none, so no button.
    /// </summary>
    public Action? ShowWhatsNew { get; set; }

    public bool HasWhatsNew => ShowWhatsNew is not null;

    [RelayCommand]
    private void WhatsNew() => ShowWhatsNew?.Invoke();

    // The view opens these through one Click handler that only accepts https addresses.
    public string RepositoryUrl => GitHubReleases.RepositoryUrl;
    public string IssuesUrl => GitHubReleases.RepositoryUrl + "/issues";
    public string LicenseUrl => GitHubReleases.RepositoryUrl + "/blob/master/LICENSE.txt";
    public string AuthorUrl => "https://github.com/zimavi";

    // Keep in step with the packages in Directory.Packages.props and NOTICE.txt.
    public IReadOnlyList<ThirdPartyComponent> Components { get; } =
    [
        new("Avalonia", "MIT", "https://avaloniaui.net/"),
        new("Inter typeface", "SIL Open Font License 1.1", "https://rsms.me/inter/"),
        new("Material Design Icons", "Apache License 2.0", "https://github.com/google/material-design-icons"),
        new("Hibiki Audio", "Apache License 2.0", "https://github.com/zimavi/Hibiki.Audio"),
        new("FFmpeg (in Hibiki Audio)", "LGPL 2.1 or later", "https://ffmpeg.org/"),
        new("dav1d (in Hibiki Audio), VideoLAN and dav1d authors", "BSD 2-Clause",
            "https://code.videolan.org/videolan/dav1d"),
        new("miniaudio (in Hibiki Audio), David Reid", "MIT-0", "https://miniaud.io/"),
        new("Signalsmith Stretch (in Hibiki Audio)", "MIT", "https://github.com/Signalsmith-Audio/signalsmith-stretch"),
        new("Freeverb (in Hibiki Audio), Jezar at Dreampoint", "Public domain",
            "https://ccrma.stanford.edu/~jos/pasp/Freeverb.html"),
        new("Audio Tools Library (ATL)", "MIT", "https://github.com/Zeugma440/atldotnet"),
        new("CommunityToolkit.Mvvm", "MIT", "https://github.com/CommunityToolkit/dotnet"),
        new("Entity Framework Core", "MIT", "https://github.com/dotnet/efcore"),
        new("SQLite", "Public domain", "https://sqlite.org/"),
        new("DiscordRichPresence", "MIT", "https://github.com/Lachee/discord-rpc-csharp"),
        new("Velopack", "MIT", "https://github.com/velopack/velopack"),
        new("LiteNetLib", "MIT", "https://github.com/RevenantX/LiteNetLib"),
        new("Mono.Nat", "MIT", "https://github.com/mono/Mono.Nat"),
        new("Bouncy Castle", "MIT", "https://github.com/bcgit/bc-csharp"),
        new("Concentus", "BSD-3-Clause", "https://github.com/lostromb/concentus"),
        new("Concentus.Oggfile", "MIT", "https://github.com/lostromb/concentus.oggfile"),
    ];
}