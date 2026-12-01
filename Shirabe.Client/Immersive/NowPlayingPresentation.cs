using Shirabe.Metadata;

namespace Shirabe.Client.Immersive;

/// <summary>
/// What immersive mode shows about the music. The view takes it from here rather than from the player, so that what is
/// on screen can later depend on the position as well as on the song.
/// </summary>
/// <param name="Subtitle">Stands in for <paramref name="Artists"/> when the song has none to link to.</param>
public sealed record NowPlayingPresentation(
    string Title,
    string? Subtitle,
    IReadOnlyList<CreditedArtist> Artists,
    string? Album,
    string? ArtworkPath)
{
    public bool HasArtists => Artists.Count > 0;
}