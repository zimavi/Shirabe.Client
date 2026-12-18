namespace Shirabe.Core.Playback;

/// <summary>How loading a user's FFmpeg went.</summary>
public enum FFmpegState
{
    /// <summary>Loaded, with a decoder for H.264 or HEVC.</summary>
    Loaded,

    /// <summary>No FFmpeg libraries there, or none of a version Shirabe can use.</summary>
    NotFound,

    /// <summary>It is older than FFmpeg 6.1.</summary>
    UnsupportedVersion,

    /// <summary>A library of it could not be loaded.</summary>
    LoadFailed,

    /// <summary>It was built without an H.264 and an HEVC decoder.</summary>
    NoDecoder,

    /// <summary>Another FFmpeg is in the program already; a different one needs a restart.</summary>
    RestartNeeded,
}

/// <param name="Version">FFmpeg's own version text, when it was loaded.</param>
public sealed record FFmpegCheck(FFmpegState State, string? Version = null);

/// <summary>Tries a user's FFmpeg, for the Codecs page to say why it does or does not work.</summary>
public interface IFFmpegCheck
{
    /// <summary>
    /// Loads the FFmpeg in a folder, which runs its code, so only a folder the user picked belongs here. Libraries that are
    /// loaded stay loaded.
    /// </summary>
    FFmpegCheck Check(string folder);
}