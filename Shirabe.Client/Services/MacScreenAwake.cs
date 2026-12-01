using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Shirabe.Client.Services;

/// <summary>A power assertion of macOS that keeps the display from idle sleep.</summary>
[SupportedOSPlatform("macos")]
public sealed class MacScreenAwake : IScreenAwake
{
    private const string IOKit = "/System/Library/Frameworks/IOKit.framework/IOKit";
    private const string CoreFoundation = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
    private const uint Utf8 = 0x08000100; // kCFStringEncodingUTF8
    private const uint LevelOn = 255; // kIOPMAssertionLevelOn

    private uint? _assertion;

    public Task SetAsync(bool awake)
    {
        if (awake == _assertion is not null) return Task.CompletedTask;

        if (_assertion is { } held)
        {
            _assertion = null;
            return Check(IOPMAssertionRelease(held), "release");
        }

        var type = CFStringCreateWithCString(IntPtr.Zero, "PreventUserIdleDisplaySleep", Utf8);
        var name = CFStringCreateWithCString(IntPtr.Zero, "Shirabe is showing the song that is playing", Utf8);
        try
        {
            var result = IOPMAssertionCreateWithName(type, LevelOn, name, out var assertion);
            if (result == 0) _assertion = assertion;
            return Check(result, "create");
        }
        finally
        {
            if (type != IntPtr.Zero) CFRelease(type);
            if (name != IntPtr.Zero) CFRelease(name);
        }
    }

    private static Task Check(int result, string action) => result == 0
        ? Task.CompletedTask
        : Task.FromException(
            new InvalidOperationException($"macOS could not {action} the power assertion (0x{result:X8})."));

    [DllImport(CoreFoundation)]
    private static extern IntPtr CFStringCreateWithCString(IntPtr allocator,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string text, uint encoding);

    [DllImport(CoreFoundation)]
    private static extern void CFRelease(IntPtr value);

    [DllImport(IOKit)]
    private static extern int IOPMAssertionCreateWithName(IntPtr type, uint level, IntPtr name, out uint assertion);

    [DllImport(IOKit)]
    private static extern int IOPMAssertionRelease(uint assertion);
}