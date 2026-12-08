namespace PatternHawk.Application.Export;

/// <summary>A video's picture and sound: frame size, frames per second, and the sound's sample rate (stereo).</summary>
public sealed record VideoFormat(int Width, int Height, int FramesPerSecond, int SampleRate)
{
    /// <summary>Sound frames (stereo pairs) that go with one picture.</summary>
    public int AudioFramesPerVideoFrame => SampleRate / FramesPerSecond;
}

/// <summary>Writes an MP4 file (H.264 picture, AAC sound) one frame at a time.</summary>
public interface IVideoWriter : IDisposable
{
    /// <summary>
    /// One picture, 32-bit BGRA rows from the top (alpha ignored), and the sound that plays while it shows:
    /// <see cref="VideoFormat.AudioFramesPerVideoFrame"/> stereo frames of 16-bit samples.
    /// </summary>
    void WriteFrame(ReadOnlySpan<byte> bgra, ReadOnlySpan<short> interleavedStereo);

    /// <summary>Finishes the file; without it the file is incomplete.</summary>
    void Complete();
}

/// <summary>
/// Makes MP4 videos with what the system has: Media Foundation on Windows, ffmpeg (if installed) elsewhere. Nothing
/// is shipped with PatternHawk for it.
/// </summary>
public interface IVideoEncoder
{
    bool IsAvailable { get; }

    /// <summary>What encodes, for messages: "Media Foundation", "ffmpeg".</summary>
    string? Name { get; }

    /// <exception cref="InvalidOperationException">No encoder, or it refused the format.</exception>
    IVideoWriter Create(string path, VideoFormat format);
}
