namespace Shirabe.Client.Services;

/// <summary>
/// Asks the system not to dim, lock or sleep the screen. The system forgets the request by itself when the app ends.
/// </summary>
public interface IScreenAwake
{
    /// <summary>
    /// Makes or withdraws the request; asking for what is already so does nothing. Call on the UI thread, one call after
    /// the other has finished.
    /// </summary>
    Task SetAsync(bool awake);

    /// <summary>What does this on this platform, or null where there is no support for it.</summary>
    static IScreenAwake? ForThisPlatform()
    {
        if (OperatingSystem.IsWindows()) return new WindowsScreenAwake();
        if (OperatingSystem.IsMacOS()) return new MacScreenAwake();
        return OperatingSystem.IsLinux() ? new LinuxScreenAwake() : null;
    }
}