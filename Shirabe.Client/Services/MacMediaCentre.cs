using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Shirabe.Client.Services;

/// <summary>
/// The media controls of macOS: <c>MPRemoteCommandCenter</c> for the keys and <c>MPNowPlayingInfoCenter</c> for what
/// Control Center shows, both through the Objective-C runtime. The system has one of each, so make one of these.
/// </summary>
[SupportedOSPlatform("macos")]
public sealed class MacMediaCentre : IMediaCentre
{
    private const string ObjC = "/usr/lib/libobjc.A.dylib";
    private const string CoreFoundation = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
    private const string MediaPlayer = "/System/Library/Frameworks/MediaPlayer.framework/MediaPlayer";
    private const string AppKit = "/System/Library/Frameworks/AppKit.framework/AppKit";
    private const uint Utf8 = 0x08000100; // kCFStringEncodingUTF8
    private const string TargetClass = "ShirabeMediaTarget";

    // The selector of each command on our target, and the command centre's property for it.
    private static readonly (MediaCommand Command, string Action, string Property)[] Commands =
    [
        (MediaCommand.Play, "play:", "playCommand"),
        (MediaCommand.Pause, "pause:", "pauseCommand"),
        (MediaCommand.Toggle, "toggle:", "togglePlayPauseCommand"),
        (MediaCommand.Next, "next:", "nextTrackCommand"),
        (MediaCommand.Previous, "previous:", "previousTrackCommand"),
        (MediaCommand.Seek, "seek:", "changePlaybackPositionCommand"),
    ];

    // Static, as the code macOS calls back into is: the delegates must never be collected.
    private static readonly CommandCallback OnCommand = HandleCommand;
    private static readonly ArtworkCallback OnArtwork = static (_, _) => _image;
    private static Action<MediaCommand, double>? _handler;
    private static IntPtr _image;

    private readonly IntPtr _framework = NativeLibrary.Load(MediaPlayer);
    private IntPtr _target;
    private IntPtr _artwork;
    private IntPtr _artworkBlock;
    private string? _artworkPath;

    public MacMediaCentre() => NativeLibrary.Load(AppKit); // NSImage

    private delegate nint CommandCallback(IntPtr self, IntPtr selector, IntPtr commandEvent);

    private delegate IntPtr ArtworkCallback(IntPtr block, Size size);

    public void Listen(Action<MediaCommand, double> handler)
    {
        _handler = handler;
        if (_target != IntPtr.Zero) return;

        var pool = objc_autoreleasePoolPush();
        try
        {
            _target = Send(Send(Class(), "alloc"), "init");
            var centre = Send(objc_getClass("MPRemoteCommandCenter"), "sharedCommandCenter");
            foreach (var (_, action, property) in Commands)
                SendVoid(Send(centre, property), sel_registerName("addTarget:action:"), _target,
                    sel_registerName(action));
        }
        finally
        {
            objc_autoreleasePoolPop(pool);
        }
    }

    public void Show(NowPlaying? song)
    {
        var pool = objc_autoreleasePoolPush();
        try
        {
            var centre = Send(objc_getClass("MPNowPlayingInfoCenter"), "defaultCenter");
            if (song is null)
            {
                SendVoid(centre, sel_registerName("setNowPlayingInfo:"), IntPtr.Zero);
                SendState(centre, sel_registerName("setPlaybackState:"), 3); // stopped
                return;
            }

            var info = Send(Send(objc_getClass("NSMutableDictionary"), "alloc"), "init");
            SetText(info, "MPMediaItemPropertyTitle", song.Title);
            if (song.Artists.Count > 0)
                SetText(info, "MPMediaItemPropertyArtist", string.Join(", ", song.Artists));
            if (!string.IsNullOrWhiteSpace(song.Album)) SetText(info, "MPMediaItemPropertyAlbumTitle", song.Album);
            if (song.Duration > 0) SetNumber(info, "MPMediaItemPropertyPlaybackDuration", song.Duration);
            SetNumber(info, "MPNowPlayingInfoPropertyElapsedPlaybackTime", song.Position);
            SetNumber(info, "MPNowPlayingInfoPropertyPlaybackRate", song.IsPlaying ? song.Speed : 0);
            if (Artwork(song.ArtworkPath) is var artwork && artwork != IntPtr.Zero)
                Set(info, "MPMediaItemPropertyArtwork", artwork);

            SendVoid(centre, sel_registerName("setNowPlayingInfo:"), info); // copies it
            SendVoid(info, sel_registerName("release"));
            // macOS does not work this out from the audio, and gives the media keys to the app that is playing.
            SendState(centre, sel_registerName("setPlaybackState:"), song.IsPlaying ? 1 : 2);
        }
        finally
        {
            objc_autoreleasePoolPop(pool);
        }
    }

    // The cover of the song shown, made once per file. Zero without a readable picture.
    private IntPtr Artwork(string? path)
    {
        if (path == _artworkPath) return _artwork;
        _artworkPath = path;

        // Autoreleased, not released: macOS may still be reading the one before.
        if (_artwork != IntPtr.Zero) Send(_artwork, "autorelease");
        if (_image != IntPtr.Zero) Send(_image, "autorelease");
        _artwork = _image = IntPtr.Zero;
        if (path is null) return IntPtr.Zero;

        var file = Text(path);
        _image = Send(Send(objc_getClass("NSImage"), "alloc"), sel_registerName("initWithContentsOfFile:"), file);
        CFRelease(file);
        if (_image == IntPtr.Zero) return IntPtr.Zero;

        if (_artworkBlock == IntPtr.Zero) _artworkBlock = Block(Marshal.GetFunctionPointerForDelegate(OnArtwork));
        return _artwork = SendArtwork(Send(objc_getClass("MPMediaItemArtwork"), "alloc"),
            sel_registerName("initWithBoundsSize:requestHandler:"), new Size(600, 600), _artworkBlock);
    }

    // An NSObject subclass whose methods are the handlers of the commands, registered once in the process.
    private static IntPtr Class()
    {
        var existing = objc_getClass(TargetClass);
        if (existing != IntPtr.Zero) return existing;

        var created = objc_allocateClassPair(objc_getClass("NSObject"), TargetClass, 0);
        var method = Marshal.GetFunctionPointerForDelegate(OnCommand);
        foreach (var (_, action, _) in Commands)
            class_addMethod(created, sel_registerName(action), method, "q@:@"); // NSInteger (id, SEL, id)
        objc_registerClassPair(created);
        return created;
    }

    private static nint HandleCommand(IntPtr self, IntPtr selector, IntPtr commandEvent)
    {
        foreach (var (command, action, _) in Commands)
        {
            if (selector != sel_registerName(action)) continue;

            // A message to nothing answers 0, so a missing event is a seek to the start.
            var seconds = command == MediaCommand.Seek
                ? SendForDouble(commandEvent, sel_registerName("positionTime"))
                : 0;
            _handler?.Invoke(command, seconds);
        }

        return 0; // MPRemoteCommandHandlerStatusSuccess
    }

    // A block that captures nothing: what Objective-C wants where the API takes a closure. Never freed.
    private static IntPtr Block(IntPtr invoke)
    {
        var system = NativeLibrary.Load("/usr/lib/libSystem.B.dylib");
        var descriptor = Marshal.AllocHGlobal(Marshal.SizeOf<BlockDescriptor>());
        Marshal.StructureToPtr(new BlockDescriptor { Size = (nuint)Marshal.SizeOf<BlockLiteral>() }, descriptor, false);
        var block = Marshal.AllocHGlobal(Marshal.SizeOf<BlockLiteral>());
        Marshal.StructureToPtr(new BlockLiteral
        {
            Isa = NativeLibrary.GetExport(system, "_NSConcreteGlobalBlock"),
            Flags = 1 << 28, // BLOCK_IS_GLOBAL
            Invoke = invoke,
            Descriptor = descriptor,
        }, block, false);
        return block;
    }

    // The keys of the dictionary are constants the framework exports.
    private void Set(IntPtr dictionary, string keyName, IntPtr value) =>
        SendVoid(dictionary, sel_registerName("setObject:forKey:"), value,
            Marshal.ReadIntPtr(NativeLibrary.GetExport(_framework, keyName)));

    private void SetText(IntPtr dictionary, string keyName, string value)
    {
        var text = Text(value);
        Set(dictionary, keyName, text);
        CFRelease(text); // the dictionary holds it
    }

    private void SetNumber(IntPtr dictionary, string keyName, double value) =>
        Set(dictionary, keyName,
            SendNumber(objc_getClass("NSNumber"), sel_registerName("numberWithDouble:"), value));

    // A CFString is an NSString.
    private static IntPtr Text(string value) => CFStringCreateWithCString(IntPtr.Zero, value, Utf8);

    private static IntPtr Send(IntPtr receiver, string selector) => Send(receiver, sel_registerName(selector));

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct Size(double Width, double Height);

    [StructLayout(LayoutKind.Sequential)]
    private struct BlockLiteral
    {
        public IntPtr Isa;
        public int Flags;
        public int Reserved;
        public IntPtr Invoke;
        public IntPtr Descriptor;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BlockDescriptor
    {
        public nuint Reserved;
        public nuint Size;
    }

    [DllImport(ObjC)]
    private static extern IntPtr objc_getClass([MarshalAs(UnmanagedType.LPUTF8Str)] string name);

    [DllImport(ObjC)]
    private static extern IntPtr sel_registerName([MarshalAs(UnmanagedType.LPUTF8Str)] string name);

    [DllImport(ObjC)]
    private static extern IntPtr objc_allocateClassPair(IntPtr superclass,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string name, nint extraBytes);

    [DllImport(ObjC)]
    private static extern byte class_addMethod(IntPtr type, IntPtr selector, IntPtr implementation,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string types);

    [DllImport(ObjC)]
    private static extern void objc_registerClassPair(IntPtr type);

    [DllImport(ObjC)]
    private static extern IntPtr objc_autoreleasePoolPush();

    [DllImport(ObjC)]
    private static extern void objc_autoreleasePoolPop(IntPtr pool);

    // objc_msgSend has no signature of its own: each shape of call needs its own declaration, or arm64 passes the
    // arguments wrongly.
    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern IntPtr Send(IntPtr receiver, IntPtr selector);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern IntPtr Send(IntPtr receiver, IntPtr selector, IntPtr argument);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern void SendVoid(IntPtr receiver, IntPtr selector);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern void SendVoid(IntPtr receiver, IntPtr selector, IntPtr argument);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern void SendVoid(IntPtr receiver, IntPtr selector, IntPtr first, IntPtr second);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern void SendState(IntPtr receiver, IntPtr selector, nint state);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern IntPtr SendNumber(IntPtr receiver, IntPtr selector, double value);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern double SendForDouble(IntPtr receiver, IntPtr selector);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern IntPtr SendArtwork(IntPtr receiver, IntPtr selector, Size size, IntPtr block);

    [DllImport(CoreFoundation)]
    private static extern IntPtr CFStringCreateWithCString(IntPtr allocator,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string text, uint encoding);

    [DllImport(CoreFoundation)]
    private static extern void CFRelease(IntPtr value);
}