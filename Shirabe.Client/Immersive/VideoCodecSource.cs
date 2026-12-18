namespace Shirabe.Client.Immersive;

/// <summary>
/// Which decoders H.264 and HEVC video uses; the other formats always use the bundled ones. The names are saved in
/// settings.json: do not rename them.
/// </summary>
public enum VideoCodecSource
{
    /// <summary>The operating system's, where it has them; on Linux, the installed FFmpeg.</summary>
    System,

    /// <summary>Only what ships with Shirabe, which has no decoder for either.</summary>
    Bundled,

    /// <summary>The FFmpeg in a folder the user picked (<see cref="Services.AppSettings.FFmpegFolder"/>).</summary>
    Custom,
}