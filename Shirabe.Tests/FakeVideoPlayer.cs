using Shirabe.Core.Media;
using Shirabe.Core.Playback;

namespace Shirabe.Tests;

internal sealed class FakeVideoPlayer : IVideoPlayer
{
    public List<IMediaSource?> Loads { get; } = [];

    public VideoDetails? Video { get; private set; }

    public string? UnplayableFile { get; private set; }

    public bool Active { get; private set; }

    public int MaxWidth { get; set; }

    public int MaxHeight { get; set; }

    public TimeSpan Offset { get; set; }

    public bool HardwareDecoding { get; set; }

    /// <summary>The picture the next <see cref="TryGetFrame"/> hands out, once.</summary>
    public IVideoFrame? Frame { get; set; }

    public event EventHandler? VideoChanged;

    public event EventHandler<string>? Failed;

    /// <summary>Says that the loaded source turned out to have this video, or none.</summary>
    public void Show(VideoDetails? video, string? unplayable = null)
    {
        (Video, UnplayableFile) = (video, unplayable);
        VideoChanged?.Invoke(this, EventArgs.Empty);
    }

    public void Fail(string reason) => Failed?.Invoke(this, reason);

    public Task LoadAsync(IMediaSource? source, CancellationToken cancellationToken = default)
    {
        Loads.Add(source);
        return Task.CompletedTask;
    }

    public Task SetActiveAsync(bool active)
    {
        Active = active;
        return Task.CompletedTask;
    }

    public IVideoFrame? TryGetFrame()
    {
        var frame = Frame;
        Frame = null;
        return frame;
    }

    public void Dispose()
    {
    }
}