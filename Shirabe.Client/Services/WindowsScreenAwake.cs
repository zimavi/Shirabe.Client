using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Shirabe.Client.Services;

/// <summary>
/// The "execution state" of Windows. It belongs to the thread that sets it, which is why every call has to come from the
/// UI thread.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsScreenAwake : IScreenAwake
{
    private const uint Continuous = 0x80000000; // ES_CONTINUOUS: stays until set again
    private const uint SystemRequired = 0x00000001; // ES_SYSTEM_REQUIRED
    private const uint DisplayRequired = 0x00000002; // ES_DISPLAY_REQUIRED

    public Task SetAsync(bool awake)
    {
        return SetThreadExecutionState(awake ? Continuous | SystemRequired | DisplayRequired : Continuous) != 0
            ? Task.CompletedTask
            : Task.FromException(new InvalidOperationException("Windows refused to change the execution state."));
    }

    [DllImport("kernel32.dll")]
    private static extern uint SetThreadExecutionState(uint flags);
}