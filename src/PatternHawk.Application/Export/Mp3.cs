namespace PatternHawk.Application.Export;

/// <summary>
/// An MP3 encoder. LAME is a separate native library, so it may be missing (a Linux build without libmp3lame0);
/// export then offers FLAC and WAV only.
/// </summary>
public interface IMp3Encoder
{
    bool IsAvailable { get; }

    /// <summary>The encoder's own version, for the About dialog and bug reports; null when it is missing.</summary>
    string? Version { get; }

    /// <summary>
    /// A writer that encodes 16-bit stereo to constant-bitrate MP3, with <paramref name="tags"/> as ID3v2 in front.
    /// The stream must be seekable.
    /// </summary>
    /// <exception cref="InvalidOperationException">No encoder, or it refused the settings.</exception>
    IAudioFileWriter Create(Stream stream, int sampleRate, int kilobitsPerSecond, AudioTags? tags = null);
}

public static class Mp3Bitrate
{
    public const int Default = 320;

    /// <summary>The choices offered: good, very good, best.</summary>
    public static IReadOnlyList<int> Choices { get; } = [192, 256, 320];

    /// <summary>A saved or asked-for value, kept to one of <see cref="Choices"/>.</summary>
    public static int Normalize(int kbps) => Choices.Contains(kbps) ? kbps : Default;
}
