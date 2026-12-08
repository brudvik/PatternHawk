using PatternHawk.Application.Playback;
using PatternHawk.Audio;

namespace PatternHawk.Tests.Audio;

public class SoundProcessorTests
{
    private const int Rate = 48000;

    /// <summary>Peak level in dB of a sine through the processor, once it has settled.</summary>
    private static double GainDb(SoundProcessor p, double frequency, double amplitude = 0.25, bool leftOnly = false, int channel = 0)
    {
        var frames = Rate; // one second: half to settle, half to measure
        var buffer = new float[frames * 2];
        for (var i = 0; i < frames; i++)
        {
            var s = (float)(amplitude * Math.Sin(2 * Math.PI * frequency * i / Rate));
            buffer[i * 2] = s;
            buffer[i * 2 + 1] = leftOnly ? 0 : s;
        }
        p.Process(buffer);
        var peak = 0f;
        for (var i = frames / 2; i < frames; i++) peak = Math.Max(peak, Math.Abs(buffer[i * 2 + channel]));
        return 20 * Math.Log10(peak / amplitude);
    }

    private static SoundSettings Eq(params float[] bands) => new(SoundSettings.Custom, bands, 0, 0.5f, false);

    [Fact]
    public void Flat_leaves_the_sound_alone()
    {
        var p = new SoundProcessor(SoundSettings.Flat, Rate);
        Assert.True(p.IsFlat);
        float[] data = [0.5f, -0.25f, 1.5f, -2f];
        p.Process(data);
        Assert.Equal([0.5f, -0.25f, 1.5f, -2f], data);
    }

    [Fact]
    public void Each_band_lifts_or_cuts_its_own_frequencies()
    {
        // +6 dB of bass: half of it is taken back up front, so bass ends 3 dB up and the rest 3 dB down.
        var bass = new SoundProcessor(Eq(6, 0, 0, 0, 0), Rate);
        Assert.InRange(GainDb(bass, 30), 2.0, 3.5);
        Assert.InRange(GainDb(bass, 3000), -3.3, -2.7);

        var mid = new SoundProcessor(Eq(0, 0, -9, 0, 0), Rate);
        Assert.InRange(GainDb(mid, 1000), -9.5, -8.5);
        Assert.InRange(GainDb(mid, 60), -1, 0.1);

        var treble = new SoundProcessor(Eq(0, 0, 0, 0, -12), Rate);
        Assert.InRange(GainDb(treble, 18000), -12.5, -10);
        Assert.InRange(GainDb(treble, 200), -0.5, 0.1);
    }

    [Fact]
    public void The_amiga_500_preset_takes_the_top_away()
    {
        var p = new SoundProcessor(SoundSettings.ForPreset(SoundSettings.Amiga500), Rate);
        var low = GainDb(p, 100);
        p.Reset();
        var at8k = GainDb(p, 8000);
        p.Reset();
        var at12k = GainDb(p, 12000);
        Assert.True(low - at8k > 6, $"8 kHz only {low - at8k:0.0} dB down");
        Assert.True(low - at12k > 9, $"12 kHz only {low - at12k:0.0} dB down");
    }

    [Fact]
    public void Crossfeed_puts_the_bass_of_one_side_in_the_other_but_little_of_the_top()
    {
        var p = new SoundProcessor(new SoundSettings(SoundSettings.Custom, [0, 0, 0, 0, 0], 0, 0.5f, true), Rate);
        var lowInRight = GainDb(p, 150, leftOnly: true, channel: 1);
        p.Reset();
        var highInRight = GainDb(p, 10000, leftOnly: true, channel: 1);
        Assert.InRange(lowInRight, -12, -9); // about 0.35 of it, scaled to keep the level
        Assert.True(highInRight < lowInRight - 15, $"{highInRight:0.0} dB of the top leaked over");
    }

    [Fact]
    public void Reverb_leaves_a_tail_after_a_click_and_reset_clears_it()
    {
        var p = new SoundProcessor(new SoundSettings(SoundSettings.Custom, [0, 0, 0, 0, 0], 0.4f, 0.7f, false), Rate);
        var buffer = new float[Rate * 2];
        buffer[0] = buffer[1] = 1;
        p.Process(buffer);
        var tail = buffer.Skip(Rate / 5 * 2).Take(Rate / 5 * 2).Max(Math.Abs); // 200-400 ms after
        Assert.True(tail > 0.001f, $"tail {tail}");

        p.Reset();
        var silence = new float[4096];
        p.Process(silence);
        Assert.All(silence, s => Assert.Equal(0f, s));
    }

    [Fact]
    public void Loud_boosted_music_is_bent_below_full_scale_instead_of_clipped()
    {
        var p = new SoundProcessor(Eq(12, 12, 12, 12, 12), Rate);
        var buffer = Enumerable.Range(0, 9600).Select(i => (float)Math.Sin(i * 0.05)).ToArray();
        p.Process(buffer);
        Assert.All(buffer, s => Assert.InRange(s, -1f, 1f));
        Assert.Equal(0.5f, SoundProcessor.SoftLimit(0.5f));
        Assert.InRange(SoundProcessor.SoftLimit(5f), 0.98f, 1f);
        Assert.Equal(-SoundProcessor.SoftLimit(1.3f), SoundProcessor.SoftLimit(-1.3f));
    }

    [Fact]
    public void Settings_are_kept_in_range_and_presets_found_by_name()
    {
        var odd = new SoundSettings("", [40, -40], float.NaN, 3, false).Normalized();
        Assert.Equal([12f, -12f, 0f, 0f, 0f], odd.BandsDb);
        Assert.Equal((SoundSettings.Off, 0f, 1f), (odd.Preset, odd.Reverb, odd.Room));
        Assert.True(SoundSettings.ForPreset(SoundSettings.Headphones).Crossfeed);
        Assert.Same(SoundSettings.Flat, SoundSettings.ForPreset("no such"));
        Assert.Equal(4, SoundSettings.Presets.Count);
    }
}
