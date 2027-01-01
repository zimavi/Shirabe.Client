using Concentus;
using Concentus.Enums;
using Concentus.Oggfile;

using Hibiki.Audio;
using Hibiki.Audio.FFmpeg;

namespace Shirabe.Audio;

/// <summary>A smaller copy of a song, as Ogg Opus, for a connection that cannot carry the original.</summary>
public static class OpusCompressor
{
    public const int BitsPerSecond = 160_000;

    private const int Rate = 48_000; // what Opus works at
    private const int Channels = 2;

    /// <summary>Decodes all of it and encodes it again: a few seconds for a song, so not on the UI thread.</summary>
    /// <param name="source">Read from its start, and closed.</param>
    /// <exception cref="IOException">It is not audio that can be decoded.</exception>
    public static byte[] Compress(Stream source, CancellationToken cancellationToken = default)
    {
        using var decoder = FFmpegDecoderBackend.Create()
            .Open(AudioSource.FromStream(source), new AudioFormat(Rate, Channels), cancellationToken);
        var encoder = OpusCodecFactory.CreateEncoder(Rate, Channels, OpusApplication.OPUS_APPLICATION_AUDIO);
        encoder.Bitrate = BitsPerSecond;

        var output = new MemoryStream();
        var ogg = new OpusOggWriteStream(encoder, output);
        var samples = new float[Rate / 10 * Channels];
        int frames;
        while ((frames = decoder.Read(samples)) > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ogg.WriteSamples(samples, 0, frames * Channels);
        }

        ogg.Finish(); // closes the output, whose bytes stay readable
        return output.ToArray();
    }
}