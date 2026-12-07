namespace PatternHawk.Audio;

/// <summary>
/// A sink that plays nothing. It drains in real time, so the engine runs at normal speed
/// (useful when no sound device exists, and in tests). Set <see cref="Unthrottled"/> to drain instantly.
/// </summary>
public sealed class NullAudioSink(int sampleRate = 48000) : IAudioSink
{
    private readonly object _gate = new();
    private long _queued;
    private long _lastTicks = Environment.TickCount64;
    private bool _paused = true;

    public int SampleRate { get; } = sampleRate;

    public bool Unthrottled { get; init; }

    public long FramesWritten { get; private set; }

    public float PeakLevel { get; private set; }

    public int QueuedFrames
    {
        get
        {
            lock (_gate)
            {
                Drain();
                return (int)_queued;
            }
        }
    }

    public void Write(ReadOnlySpan<float> interleavedStereo)
    {
        var peak = 0f;
        foreach (var s in interleavedStereo) peak = Math.Max(peak, Math.Abs(s));
        lock (_gate)
        {
            Drain();
            _queued += interleavedStereo.Length / 2;
            FramesWritten += interleavedStereo.Length / 2;
            PeakLevel = Math.Max(PeakLevel, peak);
        }
    }

    public void Pause()
    {
        lock (_gate) { Drain(); _paused = true; }
    }

    public void Resume()
    {
        lock (_gate) { Drain(); _paused = false; }
    }

    public void Clear()
    {
        lock (_gate) { _queued = 0; }
    }

    private void Drain()
    {
        var now = Environment.TickCount64;
        if (!_paused)
        {
            _queued = Unthrottled ? 0 : Math.Max(0, _queued - (now - _lastTicks) * SampleRate / 1000);
        }
        _lastTicks = now;
    }

    public void Dispose()
    {
    }
}
