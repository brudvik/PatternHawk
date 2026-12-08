using PatternHawk.Application.Decoding;

namespace PatternHawk.Decoding.Gme;

/// <summary>
/// Decoders for game music through libgme. Offers its formats only when the library could be loaded, so without it
/// PatternHawk neither lists nor imports them.
/// </summary>
public sealed unsafe class GmeDecoderFactory : IModuleDecoderFactory
{
    /// <summary>Every extension libgme plays.</summary>
    public static IReadOnlyList<string> AllExtensions { get; } = ["nsf", "nsfe", "spc", "vgm", "vgz", "gbs", "gym", "hes", "kss", "ay", "sap"];

    /// <summary>Header magic for each format (GYM files may lack theirs, so the extension is enough for them).</summary>
    private static readonly (string Format, byte[] Magic)[] Magics =
    [
        ("nsf", "NESM\x1A"u8.ToArray()),
        ("nsfe", "NSFE"u8.ToArray()),
        ("spc", "SNES-SPC700"u8.ToArray()),
        ("vgm", "Vgm "u8.ToArray()),
        ("gbs", "GBS"u8.ToArray()),
        ("gym", "GYMX"u8.ToArray()),
        ("hes", "HESM"u8.ToArray()),
        ("kss", "KSCC"u8.ToArray()),
        ("kss", "KSSX"u8.ToArray()),
        ("ay", "ZXAYEMUL"u8.ToArray()),
        ("sap", "SAP\r\n"u8.ToArray()),
    ];

    public string Name => "Game_Music_Emu";

    public int Priority => 50;

    public IReadOnlyCollection<string> Extensions => IsAvailable ? AllExtensions : [];

    /// <summary>True when libgme could be loaded.</summary>
    public static bool IsAvailable => GmeLibrary.Shared is not null;

    public bool CanDecode(ReadOnlySpan<byte> header, string extension)
    {
        if (!IsAvailable) return false;
        var ext = extension.TrimStart('.').ToLowerInvariant();
        if (header is [0x1F, 0x8B, ..]) return ext == "vgz"; // gzip: only a VGZ is ours
        foreach (var (_, magic) in Magics)
            if (header.StartsWith(magic)) return true;
        return ext == "gym" && header.Length > 0; // old GYM files have no header
    }

    public IModuleDecoder Open(ReadOnlyMemory<byte> data, string fileName) => GmeDecoder.Open(data, fileName);

    /// <summary>The format id from the (unpacked) data, or else the extension ("vgz" stays "vgz").</summary>
    internal static string FormatOf(ReadOnlySpan<byte> data, string extension)
    {
        var ext = extension.TrimStart('.').ToLowerInvariant();
        if (ext == "vgz") return "vgz";
        foreach (var (format, magic) in Magics)
            if (data.StartsWith(magic)) return format;
        return AllExtensions.Contains(ext) ? ext : "gme";
    }
}
