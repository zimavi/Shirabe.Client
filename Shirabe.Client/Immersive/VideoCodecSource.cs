namespace Shirabe.Client.Immersive;

/// <summary>
/// Which decoders H.264 and HEVC video uses; the other formats always use the bundled ones. The names are saved in
/// settings.json: do not rename them.
/// </summary>
public enum VideoCodecSource
{
    /// <summary>The operating system's, where it has them.</summary>
    System,

    /// <summary>Only what ships with Shirabe, which has no decoder for either.</summary>
    Bundled,
}