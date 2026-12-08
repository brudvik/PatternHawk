namespace PatternHawk.Application.Decoding;

/// <summary>
/// Holds a module to <see cref="RenderOptions.MaxLength"/>: with Loop on it repeats until the limit, and a module
/// longer than the limit (or of unknown length) stops there. Either way the last <see cref="FadeSeconds"/> fade out
/// and then it ends like any song, so the playlist goes on. Its info gives the limit as the length, which the
/// progress bar, the crossfade and the export progress all use. With no limit, or a module that ends earlier by
/// itself, everything passes straight through.
/// </summary>
public sealed class LengthLimitedDecoder(IModuleDecoder inner) : IModuleDecoder
{
    public const double FadeSeconds = 5;

    private TimeSpan _limit;
    private bool _loop;
    private double _elapsed; // seconds rendered since the start (or since a seek)
    private ModuleInfo? _innerInfo;
    private ModuleInfo? _info;

    public IModuleDecoder Inner => inner;

    /// <summary>The limit applies to this module (it would play longer, or loops).</summary>
    public bool IsLimited =>
        _limit > TimeSpan.Zero && (_loop || inner.Info.Duration <= TimeSpan.Zero || inner.Info.Duration > _limit);

    public ModuleInfo Info
    {
        get
        {
            var current = inner.Info;
            if (!ReferenceEquals(current, _innerInfo))
            {
                _innerInfo = current;
                _info = null;
            }
            return _info ??= IsLimited ? current with { Duration = _limit } : current;
        }
    }

    public PlaybackPosition Position
    {
        get
        {
            var p = inner.Position;
            return IsLimited ? p with { Time = TimeSpan.FromSeconds(_elapsed) } : p;
        }
    }

    public int Render(Span<float> interleavedStereo, int sampleRate)
    {
        if (!IsLimited)
        {
            var frames = inner.Render(interleavedStereo, sampleRate);
            _elapsed += frames / (double)sampleRate;
            return frames;
        }

        var limit = (long)(_limit.TotalSeconds * sampleRate);
        var done = (long)Math.Round(_elapsed * sampleRate);
        var left = limit - done;
        if (left <= 0) return 0;
        var n = inner.Render(interleavedStereo[..(int)(Math.Min(interleavedStereo.Length / 2, left) * 2)], sampleRate);
        if (n == 0) return 0; // ended by itself before the limit

        var fade = Math.Max(1, Math.Min((long)(FadeSeconds * sampleRate), limit / 4));
        for (var i = 0; i < n; i++)
        {
            var remaining = limit - (done + i);
            if (remaining >= fade) continue;
            var gain = remaining / (float)fade;
            interleavedStereo[i * 2] *= gain;
            interleavedStereo[i * 2 + 1] *= gain;
        }
        _elapsed += n / (double)sampleRate;
        return n;
    }

    public void Seek(TimeSpan position)
    {
        var pass = inner.Info.Duration;
        // A looping module is the same song over and over: seek within one pass.
        inner.Seek(IsLimited && _loop && pass > TimeSpan.Zero ? TimeSpan.FromTicks(position.Ticks % pass.Ticks) : position);
        _elapsed = Math.Max(0, position.TotalSeconds);
    }

    public void SeekOrder(int order)
    {
        inner.SeekOrder(order);
        _elapsed = inner.Position.Time.TotalSeconds;
    }

    public void SelectSubsong(int subsong)
    {
        inner.SelectSubsong(subsong);
        _elapsed = 0;
    }

    public void Apply(RenderOptions options)
    {
        _limit = options.MaxLength < TimeSpan.Zero ? TimeSpan.Zero : options.MaxLength;
        _loop = options.Loop;
        _info = null;
        inner.Apply(options);
    }

    public void GetChannelLevels(Span<float> levels) => inner.GetChannelLevels(levels);

    public bool SupportsChannelMute => inner.SupportsChannelMute;

    public void SetChannelMuted(int channel, bool muted) => inner.SetChannelMuted(channel, muted);

    public int GetOrderPattern(int order) => inner.GetOrderPattern(order);

    public PatternData? GetPattern(int pattern) => inner.GetPattern(pattern);

    public void Dispose() => inner.Dispose();
}
