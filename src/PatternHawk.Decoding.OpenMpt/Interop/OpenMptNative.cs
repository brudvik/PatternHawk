using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace PatternHawk.Decoding.OpenMpt.Interop;

/// <summary>P/Invoke surface of libopenmpt's C API (libopenmpt.h, libopenmpt_ext.h).</summary>
internal static unsafe partial class OpenMptNative
{
    internal const string Lib = "libopenmpt";

    internal const int RenderMasterGainMillibel = 1;
    internal const int RenderStereoSeparationPercent = 2;
    internal const int RenderInterpolationFilterLength = 3;
    internal const int RenderVolumeRampingStrength = 4;

    internal const int CommandNote = 0;
    internal const int CommandInstrument = 1;
    internal const int CommandVolumeEffect = 2;
    internal const int CommandEffect = 3;
    internal const int CommandVolume = 4;
    internal const int CommandParameter = 5;

    internal const ulong ProbeFlagsDefault = 0x3;
    internal const int ProbeResultSuccess = 1;
    internal const int ProbeResultWantMoreData = -1;

    [LibraryImport(Lib)] internal static partial uint openmpt_get_library_version();
    [LibraryImport(Lib)] internal static partial void openmpt_free_string(nint str);
    [LibraryImport(Lib)] internal static partial nint openmpt_get_supported_extensions();

    [LibraryImport(Lib)]
    internal static partial int openmpt_probe_file_header_without_filesize(
        ulong flags, void* data, nuint size, nint logfunc, nint loguser, nint errfunc, nint erruser, int* error, nint* errorMessage);

    [LibraryImport(Lib)]
    internal static partial nint openmpt_module_ext_create_from_memory(
        void* filedata, nuint filesize, nint logfunc, nint loguser, nint errfunc, nint erruser, int* error, nint* errorMessage, nint ctls);

    [LibraryImport(Lib)] internal static partial void openmpt_module_ext_destroy(nint modExt);
    [LibraryImport(Lib)] internal static partial nint openmpt_module_ext_get_module(nint modExt);

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial int openmpt_module_ext_get_interface(nint modExt, string interfaceId, void* iface, nuint ifaceSize);

    [LibraryImport(Lib)] internal static partial int openmpt_module_set_repeat_count(nint mod, int repeatCount);
    [LibraryImport(Lib)] internal static partial double openmpt_module_get_duration_seconds(nint mod);
    [LibraryImport(Lib)] internal static partial double openmpt_module_set_position_seconds(nint mod, double seconds);
    [LibraryImport(Lib)] internal static partial double openmpt_module_get_position_seconds(nint mod);
    [LibraryImport(Lib)] internal static partial double openmpt_module_set_position_order_row(nint mod, int order, int row);
    [LibraryImport(Lib)] internal static partial int openmpt_module_get_num_subsongs(nint mod);
    [LibraryImport(Lib)] internal static partial int openmpt_module_select_subsong(nint mod, int subsong);
    [LibraryImport(Lib)] internal static partial int openmpt_module_set_render_param(nint mod, int param, int value);
    [LibraryImport(Lib)] internal static partial nuint openmpt_module_read_interleaved_float_stereo(nint mod, int samplerate, nuint count, float* buffer);

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial nint openmpt_module_get_metadata(nint mod, string key);

    [LibraryImport(Lib)] internal static partial int openmpt_module_get_current_speed(nint mod);
    [LibraryImport(Lib)] internal static partial double openmpt_module_get_current_tempo2(nint mod);
    [LibraryImport(Lib)] internal static partial int openmpt_module_get_current_order(nint mod);
    [LibraryImport(Lib)] internal static partial int openmpt_module_get_current_pattern(nint mod);
    [LibraryImport(Lib)] internal static partial int openmpt_module_get_current_row(nint mod);
    [LibraryImport(Lib)] internal static partial float openmpt_module_get_current_channel_vu_mono(nint mod, int channel);

    [LibraryImport(Lib)] internal static partial int openmpt_module_get_num_channels(nint mod);
    [LibraryImport(Lib)] internal static partial int openmpt_module_get_num_orders(nint mod);
    [LibraryImport(Lib)] internal static partial int openmpt_module_get_num_patterns(nint mod);
    [LibraryImport(Lib)] internal static partial int openmpt_module_get_num_instruments(nint mod);
    [LibraryImport(Lib)] internal static partial int openmpt_module_get_num_samples(nint mod);
    [LibraryImport(Lib)] internal static partial nint openmpt_module_get_instrument_name(nint mod, int index);
    [LibraryImport(Lib)] internal static partial nint openmpt_module_get_sample_name(nint mod, int index);
    [LibraryImport(Lib)] internal static partial int openmpt_module_get_order_pattern(nint mod, int order);
    [LibraryImport(Lib)] internal static partial int openmpt_module_get_pattern_num_rows(nint mod, int pattern);
    [LibraryImport(Lib)] internal static partial nint openmpt_module_format_pattern_row_channel_command(nint mod, int pattern, int row, int channel, int command);

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial int openmpt_module_ctl_set_boolean(nint mod, string ctl, int value);

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial int openmpt_module_ctl_set_text(nint mod, string ctl, string value);

    /// <summary>Takes ownership of a string libopenmpt allocated and frees it.</summary>
    internal static string TakeString(nint ptr)
    {
        if (ptr == 0) return string.Empty;
        try { return Marshal.PtrToStringUTF8(ptr) ?? string.Empty; }
        finally { openmpt_free_string(ptr); }
    }

    /// <summary>libopenmpt's silent log function, so nothing is written to stderr.</summary>
    internal static nint SilentLogFunc => NativeLibraryLoader.GetExport("openmpt_log_func_silent");
}

/// <summary>openmpt_module_ext_interface_interactive: 16 function pointers.</summary>
[StructLayout(LayoutKind.Sequential)]
internal unsafe struct InteractiveInterface
{
    public nint SetCurrentSpeed;
    public nint SetCurrentTempo;
    public nint SetTempoFactor;
    public nint GetTempoFactor;
    public nint SetPitchFactor;
    public nint GetPitchFactor;
    public delegate* unmanaged[Cdecl]<nint, double, int> SetGlobalVolume;
    public nint GetGlobalVolume;
    public nint SetChannelVolume;
    public nint GetChannelVolume;
    public delegate* unmanaged[Cdecl]<nint, int, int, int> SetChannelMuteStatus;
    public delegate* unmanaged[Cdecl]<nint, int, int> GetChannelMuteStatus;
    public nint SetInstrumentMuteStatus;
    public nint GetInstrumentMuteStatus;
    public delegate* unmanaged[Cdecl]<nint, int, int, double, double, int> PlayNote;
    public delegate* unmanaged[Cdecl]<nint, int, int> StopNote;
}

/// <summary>openmpt_module_ext_interface_interactive2 (libopenmpt 0.6 and later): 6 function pointers.</summary>
[StructLayout(LayoutKind.Sequential)]
internal unsafe struct Interactive2Interface
{
    public delegate* unmanaged[Cdecl]<nint, int, int> NoteOff;
    public nint NoteFade;
    public nint SetChannelPanning;
    public nint GetChannelPanning;
    public nint SetNoteFinetune;
    public nint GetNoteFinetune;
}

/// <summary>
/// Finds libopenmpt: the bundled copy under runtimes/&lt;rid&gt;/native next to the app,
/// then the system library (libopenmpt.so.0, Homebrew's libopenmpt.dylib).
/// </summary>
internal static class NativeLibraryLoader
{
    private static nint _handle;

#pragma warning disable CA2255 // registering the resolver before any P/Invoke is the intended use
    [ModuleInitializer]
    internal static void Register() =>
        NativeLibrary.SetDllImportResolver(typeof(NativeLibraryLoader).Assembly, Resolve);

    internal static nint GetExport(string name)
    {
        EnsureLoaded();
        return NativeLibrary.GetExport(_handle, name);
    }

    internal static bool TryLoad(out string? error)
    {
        try
        {
            EnsureLoaded();
            error = null;
            return true;
        }
        catch (DllNotFoundException ex)
        {
            error = ex.Message;
            return false;
        }
    }

    private static void EnsureLoaded()
    {
        if (_handle != 0) return;
        _handle = Resolve(OpenMptNative.Lib, typeof(NativeLibraryLoader).Assembly, null);
        if (_handle == 0)
            throw new DllNotFoundException(
                "libopenmpt was not found. On Windows run build/fetch-native.ps1; on Linux install libopenmpt (e.g. 'apt install libopenmpt0'); on macOS 'brew install libopenmpt'.");
    }

    private static nint Resolve(string name, Assembly assembly, DllImportSearchPath? path)
    {
        if (name != OpenMptNative.Lib) return 0;
        if (_handle != 0) return _handle;

        foreach (var candidate in Candidates())
        {
            if (NativeLibrary.TryLoad(candidate, out var h))
            {
                _handle = h;
                return h;
            }
        }
        return 0;
    }

    private static IEnumerable<string> Candidates()
    {
        var baseDir = AppContext.BaseDirectory;
        var rid = RuntimeInformation.RuntimeIdentifier;
        string[] files = OperatingSystem.IsWindows() ? ["libopenmpt.dll"]
            : OperatingSystem.IsMacOS() ? ["libopenmpt.0.dylib", "libopenmpt.dylib"]
            : ["libopenmpt.so.0", "libopenmpt.so"];
        var arch = RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant();
        var os = OperatingSystem.IsWindows() ? "win" : OperatingSystem.IsMacOS() ? "osx" : "linux";

        foreach (var f in files)
        {
            yield return Path.Combine(baseDir, f);
            yield return Path.Combine(baseDir, "runtimes", rid, "native", f);
            yield return Path.Combine(baseDir, "runtimes", $"{os}-{arch}", "native", f);
        }
        foreach (var f in files) yield return f; // system search path
        if (OperatingSystem.IsMacOS())
        {
            yield return "/opt/homebrew/lib/libopenmpt.dylib";
            yield return "/usr/local/lib/libopenmpt.dylib";
        }
    }
}
