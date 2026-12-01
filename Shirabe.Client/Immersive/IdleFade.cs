namespace Shirabe.Client.Immersive;

/// <summary>
/// Whether the person has left immersive mode alone for long enough that its controls can go out of sight. Times are
/// those of any clock that does not go back.
/// </summary>
public sealed class IdleFade
{
    public static readonly TimeSpan Delay = TimeSpan.FromSeconds(3);

    private TimeSpan _last;

    /// <summary>The person did something.</summary>
    public void Activity(TimeSpan now) => _last = now;

    /// <param name="held">Something keeps the controls in sight; the full delay starts over once it ends.</param>
    public bool IsIdle(TimeSpan now, bool held)
    {
        if (held) _last = now;

        return now - _last >= Delay;
    }
}