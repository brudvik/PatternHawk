using PatternHawk.Application.Decoding;

namespace PatternHawk.Decoding.Hively;

/// <summary>Decoders for AHX ("THX") and HivelyTracker ("HVL") modules.</summary>
public sealed class HivelyDecoderFactory : IModuleDecoderFactory
{
    public string Name => "HivelyTracker";

    public IReadOnlyCollection<string> Extensions { get; } = ["ahx", "hvl"];

    public int Priority => 100;

    public bool CanDecode(ReadOnlySpan<byte> header, string extension)
    {
        if (header.Length < 4 || header[3] > 1) return false;
        return (header[0] == 'T' && header[1] == 'H' && header[2] == 'X') ||
               (header[0] == 'H' && header[1] == 'V' && header[2] == 'L');
    }

    public IModuleDecoder Open(ReadOnlyMemory<byte> data, string fileName) => HivelyDecoder.Open(data);
}
