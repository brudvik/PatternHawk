// Part of PatternHawk's SID player. Copyright (c) 2026 Kjell Arne Brudvik (PatternHawk), MIT licence.
// Written for PatternHawk.

using PatternHawk.Application.Abstractions;
using PatternHawk.Application.Decoding;

namespace PatternHawk.Decoding.Sid;

/// <summary>Commodore 64 SID tunes (PSID and RSID), played by PatternHawk's own C64 emulation.</summary>
public sealed class SidDecoderFactory : IModuleDecoderFactory
{
    public string Name => "PatternHawk SID (cRSID by Hermit)";

    public int Priority => 60;

    public IReadOnlyCollection<string> Extensions { get; } = ["sid"];

    /// <summary>Folders to look for HVSC's Songlengths.md5 and STIL.txt in after the tune's own folders.</summary>
    public static List<string> HvscFolders => HvscFiles.ExtraFolders;

    public bool CanDecode(ReadOnlySpan<byte> header, string extension) => SidTune.HasMagic(header);

    public IModuleDecoder Open(ReadOnlyMemory<byte> data, string fileName) => SidDecoder.Open(data, fileName);

    public IModuleDecoder Open(ModuleFile file) => SidDecoder.Open(file.Data, file.ModuleName, file.SourcePath);
}
