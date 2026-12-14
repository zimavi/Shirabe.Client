using System.Runtime.InteropServices;

using Shirabe.Client.Services;

using Xunit;

namespace Shirabe.Tests;

/// <summary>Against the real MediaPlayer framework: the calls are made by hand, so a wrong one crashes.</summary>
public sealed class MacMediaCentreTests
{
    private const string ObjC = "/usr/lib/libobjc.A.dylib";

    [Fact]
    public void A_song_with_a_cover_is_shown_and_a_command_comes_back()
    {
        if (!OperatingSystem.IsMacOS())
        {
            Assert.Skip("Needs macOS.");
            return;
        }

        var cover = Path.Combine(Path.GetTempPath(), $"shirabe-test-{Guid.NewGuid():N}.png");
        File.WriteAllBytes(cover, Convert.FromBase64String(
            "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg=="));
        try
        {
            var centre = new MacMediaCentre();
            var pressed = new List<MediaCommand>();
            centre.Listen((command, _) => pressed.Add(command));

            centre.Show(new NowPlaying("Пісня", ["A", "B"], "Album", 120, 3, 1, true, cover));
            var info = Send(Send(objc_getClass("MPNowPlayingInfoCenter"), Sel("defaultCenter")),
                Sel("nowPlayingInfo"));
            Assert.Equal((nint)7, Count(info, Sel("count")));

            // Asking the artwork for its picture runs our block.
            var artwork = Send(info, Sel("objectForKey:"), Key("MPMediaItemPropertyArtwork"));
            Assert.NotEqual(IntPtr.Zero, SendSize(artwork, Sel("imageWithSize:"), 100, 100));

            var target = Send(Send(objc_getClass("ShirabeMediaTarget"), Sel("alloc")), Sel("init"));
            Send(target, Sel("next:"), IntPtr.Zero);
            Send(target, Sel("seek:"), IntPtr.Zero);
            Assert.Equal([MediaCommand.Next, MediaCommand.Seek], pressed);

            centre.Show(null);
        }
        finally
        {
            File.Delete(cover);
        }
    }

    private static IntPtr Sel(string name) => sel_registerName(name);

    private static IntPtr Key(string name) => Marshal.ReadIntPtr(NativeLibrary.GetExport(
        NativeLibrary.Load("/System/Library/Frameworks/MediaPlayer.framework/MediaPlayer"), name));

    [DllImport(ObjC)]
    private static extern IntPtr objc_getClass([MarshalAs(UnmanagedType.LPUTF8Str)] string name);

    [DllImport(ObjC)]
    private static extern IntPtr sel_registerName([MarshalAs(UnmanagedType.LPUTF8Str)] string name);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern IntPtr Send(IntPtr receiver, IntPtr selector);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern IntPtr Send(IntPtr receiver, IntPtr selector, IntPtr argument);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern nint Count(IntPtr receiver, IntPtr selector);

    // A CGSize is two doubles, passed like two arguments.
    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern IntPtr SendSize(IntPtr receiver, IntPtr selector, double width, double height);
}