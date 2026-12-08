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

    private TimeSpan _requested; // the limit chosen
    private TimeSpan _limit; // the limit this module ends at: later than chosen when it was lowered while playing
    private bool _loop;
    private int _rate = 44100;
    private ModuleInfo? _restartFor;
    private double? _restart; // where in the song a pass starts again (null: it plays on without starting over)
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
        _rate = sampleRate;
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
        var pass = inner.Info.Duration.TotalSeconds;
        var target = Math.Max(0, position.TotalSeconds);
        if (IsLimited && _loop && pass > 0 && target >= pass && RestartPoint(pass) is { } restart)
        {
            // Past the first pass a looping module plays from its restart point to the end, again and again.
            var loop = pass - restart;
            inner.Seek(TimeSpan.FromSeconds(restart + (target - pass) % loop));
        }
        else
        {
            inner.Seek(TimeSpan.FromSeconds(target)); // game music plays on past its length: no wrapping
        }
        _elapsed = target;
    }

    /// <summary>
    /// Where the song starts over after a pass: found once by playing (silently) across the end of the song.
    /// Null when it does not start over (libgme just plays on), or the loop is too short to tell.
    /// </summary>
    private double? RestartPoint(double pass)
    {
        if (ReferenceEquals(_restartFor, inner.Info)) return _restart;
        _restartFor = inner.Info;
        _restart = null;
        inner.Seek(TimeSpan.FromSeconds(Math.Max(0, pass - 0.05)));
        var buffer = new float[64 * 2]; // small steps: the restart point is found to within 64 frames
        var before = inner.Position.Time.TotalSeconds;
        for (var rendered = 0; rendered < _rate; rendered += 64)
        {
            if (inner.Render(buffer, _rate) == 0) break;
            var now = inner.Position.Time.TotalSeconds;
            if (now < before - 0.5)
            {
                if (pass - now > 0.5) _restart = now;
                break;
            }
            before = now;
        }
        return _restart;
    }

    public void SeekOrder(int order)
    {
        // With Loop on the limit's clock counts every pass: keep the passes already played.
        var passStart = IsLimited && _loop ? Math.Max(0, _elapsed - inner.Position.Time.TotalSeconds) : 0;
        inner.SeekOrder(order);
        _elapsed = passStart + inner.Position.Time.TotalSeconds;
    }

    public void SelectSubsong(int subsong)
    {
        inner.SelectSubsong(subsong);
        _elapsed = 0;
        _limit = _requested;
        _info = null;
    }

    public void Apply(RenderOptions options)
    {
        _requested = options.MaxLength < TimeSpan.Zero ? TimeSpan.Zero : options.MaxLength;
        _loop = options.Loop;
        _limit = _requested;
        _info = null;
        inner.Apply(options);
        // A limit lowered while the module plays still lets it fade out, rather than cutting it off at once.
        if (IsLimited && _elapsed > 0 && _limit.TotalSeconds < _elapsed + FadeSeconds)
            _limit = TimeSpan.FromSeconds(_elapsed + FadeSeconds);
    }

    public void GetChannelLevels(Span<float> levels) => inner.GetChannelLevels(levels);

    public bool SupportsChannelMute => inner.SupportsChannelMute;

    public void SetChannelMuted(int channel, bool muted) => inner.SetChannelMuted(channel, muted);

    public int GetOrderPattern(int order) => inner.GetOrderPattern(order);

    public PatternData? GetPattern(int pattern) => inner.GetPattern(pattern);

    public void Dispose() => inner.Dispose();
}
