using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace PatternHawk.Desktop.Platform;

/// <summary>
/// macOS: MPRemoteCommandCenter for media keys, headphones and Control Centre, and MPNowPlayingInfoCenter for what
/// is shown as playing. Driven through the Objective-C runtime; commands reach a small runtime-made class by
/// target/action, so no blocks are needed.
/// </summary>
[SupportedOSPlatform("macos")]
public sealed unsafe partial class MacMediaSession : IMediaSession
{
    private const string ObjC = "/usr/lib/libobjc.A.dylib";
    private const string MediaPlayerPath = "/System/Library/Frameworks/MediaPlayer.framework/MediaPlayer";
    private const string FoundationPath = "/System/Library/Frameworks/Foundation.framework/Foundation";

    private static MacMediaSession? s_current;

    private readonly nint _mediaPlayer;
    private readonly nint _target;
    private readonly (nint Command, MediaButton Button)[] _commands;

    public event EventHandler<MediaButton>? ButtonPressed;

    private MacMediaSession()
    {
        NativeLibrary.Load(FoundationPath);
        _mediaPlayer = NativeLibrary.Load(MediaPlayerPath);

        var cls = objc_getClass("PatternHawkMediaTarget");
        if (cls == 0)
        {
            cls = objc_allocateClassPair(objc_getClass("NSObject"), "PatternHawkMediaTarget", 0);
            class_addMethod(cls, Sel("handle:"), (nint)(delegate* unmanaged<nint, nint, nint, nint>)&Handle, "q@:@");
            objc_registerClassPair(cls);
        }
        _target = Send(Send(cls, "alloc"), "init");

        var center = Send(objc_getClass("MPRemoteCommandCenter"), "sharedCommandCenter");
        _commands =
        [
            (Send(center, "playCommand"), MediaButton.Play),
            (Send(center, "pauseCommand"), MediaButton.Pause),
            (Send(center, "togglePlayPauseCommand"), MediaButton.PlayPause),
            (Send(center, "stopCommand"), MediaButton.Stop),
            (Send(center, "nextTrackCommand"), MediaButton.Next),
            (Send(center, "previousTrackCommand"), MediaButton.Previous),
        ];
        foreach (var (command, _) in _commands)
        {
            ((delegate* unmanaged<nint, nint, nint, nint, void>)MsgSend)(command, Sel("addTarget:action:"), _target, Sel("handle:"));
            ((delegate* unmanaged<nint, nint, byte, void>)MsgSend)(command, Sel("setEnabled:"), 1);
        }
        s_current = this;
    }

    public static MacMediaSession? TryCreate()
    {
        try
        {
            return new MacMediaSession();
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            System.Diagnostics.Trace.TraceWarning($"Now playing unavailable: {ex.Message}");
            return null;
        }
    }

    public void Update(MediaState state)
    {
        var info = Send(objc_getClass("MPNowPlayingInfoCenter"), "defaultCenter");
        if (state.Status == MediaStatus.Closed)
        {
            ((delegate* unmanaged<nint, nint, nint, void>)MsgSend)(info, Sel("setNowPlayingInfo:"), 0);
            ((delegate* unmanaged<nint, nint, nint, void>)MsgSend)(info, Sel("setPlaybackState:"), 3); // stopped
            return;
        }

        var dict = Send(objc_getClass("NSMutableDictionary"), "dictionary");
        Set(dict, "MPMediaItemPropertyTitle", NsString(state.Title));
        if (state.Artist.Length > 0) Set(dict, "MPMediaItemPropertyArtist", NsString(state.Artist));
        Set(dict, "MPMediaItemPropertyPlaybackDuration", NsNumber(state.Duration.TotalSeconds));
        Set(dict, "MPNowPlayingInfoPropertyElapsedPlaybackTime", NsNumber(state.Position.TotalSeconds));
        Set(dict, "MPNowPlayingInfoPropertyPlaybackRate", NsNumber(state.Status == MediaStatus.Playing ? 1 : 0));
        ((delegate* unmanaged<nint, nint, nint, void>)MsgSend)(info, Sel("setNowPlayingInfo:"), dict);
        var playback = state.Status switch { MediaStatus.Playing => 1, MediaStatus.Paused => 2, _ => 3 };
        ((delegate* unmanaged<nint, nint, nint, void>)MsgSend)(info, Sel("setPlaybackState:"), playback);
    }

    /// <summary>The title MPNowPlayingInfoCenter holds now (for tests).</summary>
    public string? CurrentTitle()
    {
        var info = Send(Send(objc_getClass("MPNowPlayingInfoCenter"), "defaultCenter"), "nowPlayingInfo");
        if (info == 0) return null;
        var title = ((delegate* unmanaged<nint, nint, nint, nint>)MsgSend)(info, Sel("objectForKey:"), Key("MPMediaItemPropertyTitle"));
        return title == 0 ? null : Marshal.PtrToStringUTF8(Send(title, "UTF8String"));
    }

    /// <summary>Raises a command as if the system had sent it (for tests).</summary>
    public void Simulate(MediaButton button) => ButtonPressed?.Invoke(this, button);

    private void Set(nint dict, string key, nint value) =>
        ((delegate* unmanaged<nint, nint, nint, nint, void>)MsgSend)(dict, Sel("setObject:forKey:"), value, Key(key));

    /// <summary>MediaPlayer's NSString key constants, read from the framework.</summary>
    private nint Key(string name) => *(nint*)NativeLibrary.GetExport(_mediaPlayer, name);

    private static nint NsString(string s)
    {
        var utf8 = Marshal.StringToCoTaskMemUTF8(s);
        try { return ((delegate* unmanaged<nint, nint, nint, nint>)MsgSend)(objc_getClass("NSString"), Sel("stringWithUTF8String:"), utf8); }
        finally { Marshal.FreeCoTaskMem(utf8); }
    }

    private static nint NsNumber(double value) =>
        ((delegate* unmanaged<nint, nint, double, nint>)MsgSend)(objc_getClass("NSNumber"), Sel("numberWithDouble:"), value);

    [UnmanagedCallersOnly]
    private static nint Handle(nint self, nint cmd, nint evt)
    {
        try
        {
            if (s_current is { } session && evt != 0)
            {
                var command = Send(evt, "command");
                foreach (var (c, button) in session._commands)
                    if (c == command) session.ButtonPressed?.Invoke(session, button);
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.TraceWarning($"Media command failed: {ex.Message}");
        }
        return 0; // MPRemoteCommandHandlerStatusSuccess
    }

    public void Dispose()
    {
        foreach (var (command, _) in _commands)
            ((delegate* unmanaged<nint, nint, nint, void>)MsgSend)(command, Sel("removeTarget:"), _target);
        Update(MediaState.Closed);
        Send(_target, "release");
        if (ReferenceEquals(s_current, this)) s_current = null;
    }

    private static readonly nint MsgSend = NativeLibrary.GetExport(NativeLibrary.Load(ObjC), "objc_msgSend");

    private static nint Send(nint receiver, string selector) =>
        ((delegate* unmanaged<nint, nint, nint>)MsgSend)(receiver, Sel(selector));

    private static nint Sel(string name) => sel_registerName(name);

    [LibraryImport(ObjC, StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint objc_getClass(string name);

    [LibraryImport(ObjC, StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint sel_registerName(string name);

    [LibraryImport(ObjC, StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint objc_allocateClassPair(nint superclass, string name, nint extraBytes);

    [LibraryImport(ObjC)]
    private static partial void objc_registerClassPair(nint cls);

    [LibraryImport(ObjC, StringMarshalling = StringMarshalling.Utf8)]
    [return: MarshalAs(UnmanagedType.U1)]
    private static partial bool class_addMethod(nint cls, nint name, nint imp, string types);
}
