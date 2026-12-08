using Mediator;
using PatternHawk.Application.Abstractions;
using PatternHawk.Application.Services;

namespace PatternHawk.Application.Features;

/// <summary>A module's loudness over time: <see cref="Peaks"/> from 0 to 1, evenly over <see cref="Length"/>.</summary>
public sealed record WaveformData(float[] Peaks, TimeSpan Length);

/// <summary>
/// Renders a module once, quickly and quietly, for the waveform in the seek bar. It follows the length limit and
/// loop setting as playback does (looping without a limit: one pass), for <paramref name="Subsong"/> (a track of a
/// multi-track game music file, say). Null when the file cannot be played.
/// </summary>
public sealed record GetWaveform(string Path, int Buckets = 600, int Subsong = 0) : IQuery<WaveformData?>;

public sealed class GetWaveformHandler(ModuleService modules, ISettingsStore settings) : IQueryHandler<GetWaveform, WaveformData?>
{
    /// <summary>Low, as only the shape is needed: renders a five-minute module in a fraction of a second.</summary>
    public const int SampleRate = 8000;

    private const int Block = SampleRate / 50; // 20 ms
    private static readonly TimeSpan Longest = TimeSpan.FromMinutes(30);

    public async ValueTask<WaveformData?> Handle(GetWaveform query, CancellationToken ct)
    {
        using var decoder = await modules.OpenAsync(query.Path, ct);
        if (decoder is null) return null;
        var options = settings.Current.Render;
        if (options.MaxLength <= TimeSpan.Zero) options = options with { Loop = false };
        decoder.Apply(options);
        if (query.Subsong > 0) decoder.SelectSubsong(query.Subsong);

        var duration = decoder.Info.Duration;
        var cap = (long)((duration > TimeSpan.Zero && duration < Longest ? duration + TimeSpan.FromSeconds(1) : Longest).TotalSeconds * SampleRate);
        var buffer = new float[Block * 2];
        var blocks = new List<float>();
        long frames = 0;
        while (frames < cap)
        {
            if ((blocks.Count & 255) == 0) ct.ThrowIfCancellationRequested();
            var n = decoder.Render(buffer, SampleRate);
            if (n <= 0) break;
            var peak = 0f;
            foreach (var s in buffer.AsSpan(0, n * 2)) peak = Math.Max(peak, Math.Abs(s));
            blocks.Add(peak);
            frames += n;
        }
        return frames == 0 ? null : new WaveformData(Shape(blocks, query.Buckets), TimeSpan.FromSeconds((double)frames / SampleRate));
    }

    /// <summary>
    /// Peaks per bucket, scaled so the loudest is 1. A square root lifts the quiet parts, as loudness is heard
    /// rather than measured.
    /// </summary>
    public static float[] Shape(IReadOnlyList<float> blocks, int buckets)
    {
        buckets = Math.Clamp(buckets, 1, Math.Max(1, blocks.Count));
        var peaks = new float[buckets];
        for (var b = 0; b < buckets; b++)
        {
            var from = (int)((long)b * blocks.Count / buckets);
            var to = Math.Max(from + 1, (int)((long)(b + 1) * blocks.Count / buckets));
            for (var i = from; i < to && i < blocks.Count; i++) peaks[b] = Math.Max(peaks[b], blocks[i]);
        }
        var max = peaks.Max();
        if (max <= 0) return peaks;
        for (var b = 0; b < buckets; b++) peaks[b] = MathF.Sqrt(Math.Min(1, peaks[b] / max));
        return peaks;
    }
}
