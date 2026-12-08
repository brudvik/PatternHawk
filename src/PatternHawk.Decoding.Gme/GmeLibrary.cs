using System.Runtime.InteropServices;
using System.Text;

namespace PatternHawk.Decoding.Gme;

/// <summary>
/// Game_Music_Emu (libgme, LGPL), loaded at run time so PatternHawk works without it: on Windows the DLL built by
/// build/fetch-gme.ps1, on Linux and macOS the system's (libgme0, game-music-emu). Works with 0.6.3 and later.
/// </summary>
internal sealed unsafe class GmeLibrary
{
    private static readonly Lazy<GmeLibrary?> Instance = new(TryLoad);

    public static GmeLibrary? Shared => Instance.Value;

    public delegate* unmanaged[Cdecl]<void*, nint, nint*, int, nint> OpenData;
    public delegate* unmanaged[Cdecl]<nint, int> TrackCount;
    public delegate* unmanaged[Cdecl]<nint, int, nint> StartTrack;
    public delegate* unmanaged[Cdecl]<nint, int, short*, nint> Play;
    public delegate* unmanaged[Cdecl]<nint, void> Delete;
    public delegate* unmanaged[Cdecl]<nint, int, void> SetFade;
    public delegate* unmanaged[Cdecl]<nint, int, int, void> SetFadeMsecs; // 0.6.4 and later; may be null
    public delegate* unmanaged[Cdecl]<nint, int, void> SetAutoloadPlaybackLimit; // may be null
    public delegate* unmanaged[Cdecl]<nint, int> TrackEnded;
    public delegate* unmanaged[Cdecl]<nint, int> Tell;
    public delegate* unmanaged[Cdecl]<nint, int, nint> Seek;
    public delegate* unmanaged[Cdecl]<nint, Info**, int, nint> TrackInfo;
    public delegate* unmanaged[Cdecl]<Info*, void> FreeInfo;
    public delegate* unmanaged[Cdecl]<nint, int> VoiceCount;
    public delegate* unmanaged[Cdecl]<nint, int, nint> VoiceName;
    public delegate* unmanaged[Cdecl]<nint, int, void> MuteVoices;
    public delegate* unmanaged[Cdecl]<nint, nint> Type;
    public delegate* unmanaged[Cdecl]<nint, nint> TypeSystem;
    public delegate* unmanaged[Cdecl]<void*, nint> IdentifyHeader;

    /// <summary>
    /// gme_info_t: times in milliseconds (-1: unknown), then strings. In 0.6.3 the two ints after play_length were
    /// reserved; the layout is otherwise the same.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct Info
    {
        public int Length, IntroLength, LoopLength, PlayLength, FadeLength, IsUtf8;
        public fixed int Reserved[10];
        public nint System, Game, Song, Author, Copyright, Comment, Dumper;
    }

    /// <summary>A gme_err_t: null for success, otherwise the error text.</summary>
    public static string? Error(nint error) => error == 0 ? null : Marshal.PtrToStringAnsi(error);

    /// <summary>A string from libgme: UTF-8 when it is valid UTF-8, otherwise Latin-1 (the old rips).</summary>
    public static string Text(nint p)
    {
        if (p == 0) return "";
        var bytes = MemoryMarshal.CreateReadOnlySpanFromNullTerminated((byte*)p);
        try
        {
            return new UTF8Encoding(false, true).GetString(bytes).Trim();
        }
        catch (DecoderFallbackException)
        {
            return Encoding.Latin1.GetString(bytes).Trim();
        }
    }

    private static GmeLibrary? TryLoad()
    {
        foreach (var candidate in Candidates())
        {
            if (!NativeLibrary.TryLoad(candidate, out var h)) continue;
            try
            {
                return new GmeLibrary
                {
                    OpenData = (delegate* unmanaged[Cdecl]<void*, nint, nint*, int, nint>)NativeLibrary.GetExport(h, "gme_open_data"),
                    TrackCount = (delegate* unmanaged[Cdecl]<nint, int>)NativeLibrary.GetExport(h, "gme_track_count"),
                    StartTrack = (delegate* unmanaged[Cdecl]<nint, int, nint>)NativeLibrary.GetExport(h, "gme_start_track"),
                    Play = (delegate* unmanaged[Cdecl]<nint, int, short*, nint>)NativeLibrary.GetExport(h, "gme_play"),
                    Delete = (delegate* unmanaged[Cdecl]<nint, void>)NativeLibrary.GetExport(h, "gme_delete"),
                    SetFade = (delegate* unmanaged[Cdecl]<nint, int, void>)NativeLibrary.GetExport(h, "gme_set_fade"),
                    SetFadeMsecs = (delegate* unmanaged[Cdecl]<nint, int, int, void>)Optional(h, "gme_set_fade_msecs"),
                    SetAutoloadPlaybackLimit = (delegate* unmanaged[Cdecl]<nint, int, void>)Optional(h, "gme_set_autoload_playback_limit"),
                    TrackEnded = (delegate* unmanaged[Cdecl]<nint, int>)NativeLibrary.GetExport(h, "gme_track_ended"),
                    Tell = (delegate* unmanaged[Cdecl]<nint, int>)NativeLibrary.GetExport(h, "gme_tell"),
                    Seek = (delegate* unmanaged[Cdecl]<nint, int, nint>)NativeLibrary.GetExport(h, "gme_seek"),
                    TrackInfo = (delegate* unmanaged[Cdecl]<nint, Info**, int, nint>)NativeLibrary.GetExport(h, "gme_track_info"),
                    FreeInfo = (delegate* unmanaged[Cdecl]<Info*, void>)NativeLibrary.GetExport(h, "gme_free_info"),
                    VoiceCount = (delegate* unmanaged[Cdecl]<nint, int>)NativeLibrary.GetExport(h, "gme_voice_count"),
                    VoiceName = (delegate* unmanaged[Cdecl]<nint, int, nint>)NativeLibrary.GetExport(h, "gme_voice_name"),
                    MuteVoices = (delegate* unmanaged[Cdecl]<nint, int, void>)NativeLibrary.GetExport(h, "gme_mute_voices"),
                    Type = (delegate* unmanaged[Cdecl]<nint, nint>)NativeLibrary.GetExport(h, "gme_type"),
                    TypeSystem = (delegate* unmanaged[Cdecl]<nint, nint>)NativeLibrary.GetExport(h, "gme_type_system"),
                    IdentifyHeader = (delegate* unmanaged[Cdecl]<void*, nint>)NativeLibrary.GetExport(h, "gme_identify_header"),
                };
            }
            catch (EntryPointNotFoundException)
            {
                NativeLibrary.Free(h);
            }
        }
        return null;
    }

    private static void* Optional(nint h, string name) => NativeLibrary.TryGetExport(h, name, out var p) ? (void*)p : null;

    private static IEnumerable<string> Candidates()
    {
        var baseDir = AppContext.BaseDirectory;
        string[] files = OperatingSystem.IsWindows() ? ["libgme.dll", "gme.dll"]
            : OperatingSystem.IsMacOS() ? ["libgme.0.dylib", "libgme.dylib"]
            : ["libgme.so.0", "libgme.so"];
        var arch = RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant();
        var os = OperatingSystem.IsWindows() ? "win" : OperatingSystem.IsMacOS() ? "osx" : "linux";
        foreach (var f in files)
        {
            yield return Path.Combine(baseDir, f);
            yield return Path.Combine(baseDir, "runtimes", RuntimeInformation.RuntimeIdentifier, "native", f);
            yield return Path.Combine(baseDir, "runtimes", $"{os}-{arch}", "native", f);
        }
        foreach (var f in files) yield return f; // the system's search path
        if (OperatingSystem.IsMacOS())
        {
            yield return "/opt/homebrew/lib/libgme.0.dylib";
            yield return "/usr/local/lib/libgme.0.dylib";
        }
    }
}
