using PatternHawk.Application.Decoding;
using PatternHawk.Decoding.OpenMpt.Interop;
using static PatternHawk.Decoding.OpenMpt.Interop.OpenMptNative;

namespace PatternHawk.Decoding.OpenMpt;

/// <summary>Decoders for everything libopenmpt plays (MOD, S3M, XM, IT, MPTM, 669, MTM, MED, OKT…).</summary>
public sealed unsafe class OpenMptDecoderFactory : IModuleDecoderFactory
{
    private readonly Lazy<IReadOnlyCollection<string>> _extensions = new(LoadExtensions);

    public string Name => "libopenmpt";

    public int Priority => 10;

    public IReadOnlyCollection<string> Extensions => _extensions.Value;

    /// <summary>True when the native library could be loaded.</summary>
    public static bool IsAvailable(out string? error) => NativeLibraryLoader.TryLoad(out error);

    /// <summary>libopenmpt's version as "major.minor.patch".</summary>
    public static string LibraryVersion
    {
        get
        {
            var v = openmpt_get_library_version();
            return $"{v >> 24}.{(v >> 16) & 0xFF}.{v & 0xFFFF}";
        }
    }

    public bool CanDecode(ReadOnlySpan<byte> header, string extension)
    {
        if (!IsAvailable(out _)) return false;
        if (header.Length > 0)
        {
            int error = 0;
            nint message = 0;
            int result;
            fixed (byte* p = header)
            {
                result = openmpt_probe_file_header_without_filesize(ProbeFlagsDefault, p, (nuint)header.Length, SilentLogFunc, 0, 0, 0, &error, &message);
            }
            if (message != 0) openmpt_free_string(message);
            if (result == ProbeResultSuccess) return true;
            if (result != ProbeResultWantMoreData) return false;
        }
        return Extensions.Contains(extension.TrimStart('.').ToLowerInvariant());
    }

    public IModuleDecoder Open(ReadOnlyMemory<byte> data, string fileName) => OpenMptDecoder.Open(data, fileName);

    private static IReadOnlyCollection<string> LoadExtensions()
    {
        if (!IsAvailable(out _)) return [];
        var list = TakeString(openmpt_get_supported_extensions());
        return list.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(e => e.ToLowerInvariant())
            .ToHashSet();
    }
}
