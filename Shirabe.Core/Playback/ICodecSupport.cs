namespace Shirabe.Core.Playback;

/// <summary>Where the decoder of a codec comes from.</summary>
public enum CodecSupport
{
    /// <summary>There is none here.</summary>
    None,

    /// <summary>It ships with the program.</summary>
    Bundled,

    /// <summary>It is the operating system's.</summary>
    System,

    /// <summary>It is in the FFmpeg folder the user picked.</summary>
    Custom,
}

/// <summary>What a player can decode.</summary>
public interface ICodecSupport
{
    /// <param name="codec">FFmpeg's name for it, such as "h264" or "eac3".</param>
    CodecSupport Supports(string codec);
}