using System.Runtime.InteropServices;

namespace PatternHawk.Audio.Sdl;

/// <summary>
/// The few SDL3 audio functions PatternHawk needs. The native SDL3 library itself comes from
/// the ppy.SDL3-CS package, which ships it for Windows, Linux and macOS.
/// </summary>
internal static unsafe partial class SdlNative
{
    private const string Lib = "SDL3";

    internal const uint InitAudio = 0x00000010u;
    internal const uint AudioDeviceDefaultPlayback = 0xFFFFFFFFu;
    internal const int AudioF32 = 0x8120; // SDL_AUDIO_F32LE

    [StructLayout(LayoutKind.Sequential)]
    internal struct AudioSpec
    {
        public int Format;
        public int Channels;
        public int Freq;
    }

    [LibraryImport(Lib)]
    [return: MarshalAs(UnmanagedType.U1)]
    internal static partial bool SDL_InitSubSystem(uint flags);

    [LibraryImport(Lib)]
    internal static partial void SDL_QuitSubSystem(uint flags);

    [LibraryImport(Lib)]
    internal static partial nint SDL_GetError();

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    [return: MarshalAs(UnmanagedType.U1)]
    internal static partial bool SDL_SetHint(string name, string value);

    [LibraryImport(Lib)]
    internal static partial nint SDL_OpenAudioDeviceStream(uint devid, AudioSpec* spec, nint callback, nint userdata);

    [LibraryImport(Lib)]
    [return: MarshalAs(UnmanagedType.U1)]
    internal static partial bool SDL_PutAudioStreamData(nint stream, void* buf, int len);

    [LibraryImport(Lib)]
    internal static partial int SDL_GetAudioStreamQueued(nint stream);

    [LibraryImport(Lib)]
    [return: MarshalAs(UnmanagedType.U1)]
    internal static partial bool SDL_ClearAudioStream(nint stream);

    [LibraryImport(Lib)]
    [return: MarshalAs(UnmanagedType.U1)]
    internal static partial bool SDL_ResumeAudioStreamDevice(nint stream);

    [LibraryImport(Lib)]
    [return: MarshalAs(UnmanagedType.U1)]
    internal static partial bool SDL_PauseAudioStreamDevice(nint stream);

    [LibraryImport(Lib)]
    internal static partial void SDL_DestroyAudioStream(nint stream);

    internal static string LastError => Marshal.PtrToStringUTF8(SDL_GetError()) ?? "unknown SDL error";
}
