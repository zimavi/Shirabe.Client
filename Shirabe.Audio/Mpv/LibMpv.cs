using System.Reflection;
using System.Runtime.InteropServices;

namespace Shirabe.Audio.Mpv;

/// <summary>The part of libmpv's C API (client.h and stream_cb.h) that Shirabe uses.</summary>
internal static class LibMpv
{
    private const string Library = "mpv";
    private const string LibC = "c";

    public const int FormatFlag = 3;
    public const int FormatDouble = 5;

    public const int EventShutdown = 1;
    public const int EventStartFile = 6;
    public const int EventEndFile = 7;
    public const int EventPlaybackRestart = 21;
    public const int EventPropertyChange = 22;

    public const long ErrorLoadingFailed = -13;
    public const long ErrorUnsupported = -18;
    public const long ErrorGeneric = -20;

    static LibMpv() => NativeLibrary.SetDllImportResolver(typeof(LibMpv).Assembly, Resolve);

    private static IntPtr Resolve(string name, Assembly assembly, DllImportSearchPath? paths)
    {
        var file = name switch
        {
            Library => OperatingSystem.IsWindows() ? "libmpv-2.dll"
                : OperatingSystem.IsMacOS() ? "libmpv.2.dylib"
                : "libmpv.so.2",
            LibC => OperatingSystem.IsMacOS() ? "libSystem.dylib" : "libc.so.6",
            _ => null, // not ours: the default search
        };
        return file is null ? IntPtr.Zero : NativeLibrary.Load(file, assembly, paths);
    }

    /// <summary>libmpv refuses to start unless numbers are formatted the C way, and .NET adopts the user's locale.</summary>
    public static void UseCNumbers()
    {
        if (OperatingSystem.IsWindows()) return;
        setlocale(OperatingSystem.IsMacOS() ? 4 : 1, "C"); // LC_NUMERIC
    }

    [DllImport(LibC)]
    private static extern IntPtr setlocale(int category, [MarshalAs(UnmanagedType.LPUTF8Str)] string locale);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr mpv_create();

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    public static extern int mpv_initialize(IntPtr handle);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    public static extern void mpv_terminate_destroy(IntPtr handle);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    public static extern int mpv_set_option_string(IntPtr handle,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string name, [MarshalAs(UnmanagedType.LPUTF8Str)] string value);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    public static extern int mpv_set_property_string(IntPtr handle,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string name, [MarshalAs(UnmanagedType.LPUTF8Str)] string value);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr mpv_get_property_string(IntPtr handle, [MarshalAs(UnmanagedType.LPUTF8Str)] string name);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    public static extern int mpv_get_property(IntPtr handle, [MarshalAs(UnmanagedType.LPUTF8Str)] string name,
        int format, out double value);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    public static extern void mpv_free(IntPtr data);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    public static extern int mpv_command_string(IntPtr handle, [MarshalAs(UnmanagedType.LPUTF8Str)] string command);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    public static extern int mpv_observe_property(IntPtr handle, ulong replyId,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string name, int format);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr mpv_wait_event(IntPtr handle, double timeout);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    public static extern void mpv_wakeup(IntPtr handle);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr mpv_error_string(int error);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    public static extern int mpv_stream_cb_add_ro(IntPtr handle, [MarshalAs(UnmanagedType.LPUTF8Str)] string protocol,
        IntPtr userData, OpenCallback open);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    public delegate int OpenCallback(IntPtr userData, IntPtr uri, IntPtr info);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    public delegate long ReadCallback(IntPtr cookie, IntPtr buffer, ulong length);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    public delegate long SeekCallback(IntPtr cookie, long offset);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    public delegate long SizeCallback(IntPtr cookie);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    public delegate void CloseCallback(IntPtr cookie);

    [StructLayout(LayoutKind.Sequential)]
    public struct StreamInfo
    {
        public IntPtr Cookie;
        public IntPtr Read;
        public IntPtr Seek;
        public IntPtr Size;
        public IntPtr Close;
        public IntPtr Cancel;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct Event
    {
        public int Id;
        public int Error;
        public ulong ReplyId;
        public IntPtr Data;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct EndFile
    {
        public int Reason;
        public int Error;
        public long EntryId;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct Property
    {
        public IntPtr Name;
        public int Format;
        public IntPtr Data;
    }
}