namespace PatternHawk.Audio;

/// <summary>Where rendered audio goes: the sound card, or nowhere (tests, headless).</summary>
public interface IAudioSink : IDisposable
{
    int SampleRate { get; }

    /// <summary>Stereo frames written but not yet played.</summary>
    int QueuedFrames { get; }

    void Write(ReadOnlySpan<float> interleavedStereo);

    void Pause();

    void Resume();

    /// <summary>Drops everything queued (used on seek, stop and track change).</summary>
    void Clear();
}
