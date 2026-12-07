using PatternHawk.Application.Decoding;
using PatternHawk.Decoding.Hively;

namespace PatternHawk.Tests.Hively;

public class HivelyDecoderTests
{
    private const int Rate = 44100;

    private static IModuleDecoder Open(HvlModuleBuilder builder) =>
        new HivelyDecoderFactory().Open(builder.Build(), "test");

    private static float[] RenderAll(IModuleDecoder decoder, int rate = Rate, int chunkFrames = 1000, int maxFrames = Rate * 120)
    {
        var all = new List<float>();
        var buf = new float[chunkFrames * 2];
        while (all.Count / 2 < maxFrames)
        {
            int n = decoder.Render(buf, rate);
            if (n == 0) break;
            all.AddRange(buf.AsSpan(0, n * 2).ToArray());
        }
        return all.ToArray();
    }

    private static float Peak(ReadOnlySpan<float> s)
    {
        float p = 0;
        foreach (var x in s) p = Math.Max(p, Math.Abs(x));
        return p;
    }

    [Theory]
    [InlineData("THX\0", true)]
    [InlineData("THX\u0001", true)]
    [InlineData("HVL\0", true)]
    [InlineData("HVL\u0001", true)]
    [InlineData("THX\u0002", false)]
    [InlineData("HVL\u0002", false)]
    [InlineData("M.K.", false)]
    [InlineData("TH", false)]
    public void Factory_detects_by_magic(string header, bool expected)
    {
        var bytes = header.Select(c => (byte)c).ToList();
        if (bytes.Count >= 4) bytes.AddRange(new byte[12]);
        Assert.Equal(expected, new HivelyDecoderFactory().CanDecode(bytes.ToArray(), "ahx"));
    }

    [Fact]
    public void Factory_metadata()
    {
        var f = new HivelyDecoderFactory();
        Assert.Equal("HivelyTracker", f.Name);
        Assert.Equal(100, f.Priority);
        Assert.Equal(["ahx", "hvl"], f.Extensions.OrderBy(e => e));
        Assert.True(f.CanDecode(HivelyTestModules.AhxFeatures().Build(), "ahx"));
        Assert.True(f.CanDecode(HivelyTestModules.HvlFeatures().Build(), "hvl"));
    }

    [Fact]
    public void Open_rejects_garbage()
    {
        var f = new HivelyDecoderFactory();
        Assert.Throws<ModuleLoadException>(() => f.Open(new byte[] { (byte)'M', (byte)'.', (byte)'K', (byte)'.', 0, 0 }, "x.mod"));
        var truncated = HivelyTestModules.AhxFeatures().Build().AsSpan(0, 10).ToArray();
        Assert.Throws<ModuleLoadException>(() => f.Open(truncated, "x.ahx"));
    }

    [Fact]
    public void Ahx_info()
    {
        using var d = Open(HivelyTestModules.AhxFeatures());
        var i = d.Info;
        Assert.Equal("AHX feature test", i.Title);
        Assert.Equal("", i.Artist);
        Assert.Equal("ahx", i.FormatId);
        Assert.Equal("AHX (Abyss' Highest eXperience)", i.FormatName);
        Assert.Equal("AHX", i.Tracker);
        Assert.Equal(4, i.Channels);
        Assert.Equal(4, i.Orders);
        Assert.Equal(5, i.Patterns);
        Assert.Equal(4, i.Instruments);
        Assert.Equal(["Lead tri", "Square", "Noise drum", "Saw bass"], i.InstrumentNames);
        Assert.Equal(i.InstrumentNames, i.SampleNames);
        Assert.Equal("", i.Message);
        // 244 ticks at 50 Hz (verified against the C replayer's frame count).
        Assert.Equal(TimeSpan.FromSeconds(244 / 50.0), i.Duration);
    }

    [Fact]
    public void Hvl_info()
    {
        using var d = Open(HivelyTestModules.HvlFeatures());
        var i = d.Info;
        Assert.Equal("HVL feature test", i.Title);
        Assert.Equal("hvl", i.FormatId);
        Assert.Equal("HivelyTracker", i.FormatName);
        Assert.Equal("HivelyTracker", i.Tracker);
        Assert.Equal(6, i.Channels);
        Assert.Equal(3, i.Orders);
        Assert.Equal(5, i.Patterns);
        Assert.Equal(4, i.Instruments);
        Assert.Equal(TimeSpan.FromSeconds(228 / 50.0), i.Duration);
    }

    [Fact]
    public void Speed_multiplier_affects_duration_and_tempo()
    {
        using var d = Open(HivelyTestModules.AhxV0SpeedMultiplier());
        Assert.Equal(TimeSpan.FromSeconds(96 / 100.0), d.Info.Duration);
        Assert.Equal(100, d.Position.Tempo);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Render_produces_sound_and_ends(bool ahx)
    {
        using var d = Open(ahx ? HivelyTestModules.AhxFeatures() : HivelyTestModules.HvlFeatures());
        var pcm = RenderAll(d, chunkFrames: 777);
        Assert.True(Peak(pcm) > 0.1f);
        Assert.All(pcm, x => Assert.InRange(x, -1f, 1f));
        // Frames rendered = whole ticks until the end of the song.
        Assert.Equal((long)Math.Round(d.Info.Duration.TotalSeconds * 50) * (Rate / 50), pcm.Length / 2);
        Assert.Equal(0, d.Render(new float[512], Rate));
    }

    [Fact]
    public void Render_matches_raw_replayer_output()
    {
        var data = HivelyTestModules.HvlFeatures().Build();
        var raw = HivelyGoldenTests.RenderPort(data, Rate, 0, 100000);
        using var d = new HivelyDecoderFactory().Open(data, "x.hvl");
        d.Apply(RenderOptions.Default with { StereoSeparationPercent = 100 });
        var pcm = RenderAll(d, chunkFrames: 333);
        Assert.Equal(raw.Length / 2, pcm.Length);
        for (int i = 0; i < pcm.Length; i++)
            Assert.Equal((short)(raw[2 * i] | (raw[2 * i + 1] << 8)) / 32768f, pcm[i]);
    }

    [Fact]
    public void Loop_keeps_rendering_past_the_end()
    {
        using var d = Open(HivelyTestModules.AhxFeatures());
        d.Apply(RenderOptions.Default with { Loop = true });
        int target = (int)(d.Info.Duration.TotalSeconds * Rate * 2.5);
        var pcm = RenderAll(d, maxFrames: target);
        Assert.True(pcm.Length / 2 >= target);
        Assert.True(Peak(pcm.AsSpan(pcm.Length - Rate)) > 0.05f);
    }

    [Fact]
    public void Seek_fast_forwards_to_the_same_position()
    {
        using var reference = Open(HivelyTestModules.HvlFeatures());
        var buf = new float[(Rate / 50) * 2];
        for (int i = 0; i < 100; i++) reference.Render(buf, Rate); // 100 ticks = 2 s
        var expected = reference.Position;

        using var d = Open(HivelyTestModules.HvlFeatures());
        d.Render(buf, Rate);
        d.Seek(TimeSpan.FromSeconds(2));
        var p = d.Position;
        Assert.Equal(expected.Order, p.Order);
        Assert.Equal(expected.Row, p.Row);
        Assert.Equal(expected.Speed, p.Speed);
        Assert.Equal(2.0, p.Time.TotalSeconds, 3);
        Assert.True(d.Render(buf, Rate) > 0);

        d.Seek(TimeSpan.Zero);
        Assert.Equal(0, d.Position.Order);
        Assert.Equal(TimeSpan.Zero, d.Position.Time);

        d.Seek(TimeSpan.FromMinutes(10)); // past the end
        Assert.Equal(0, d.Render(buf, Rate));
    }

    [Fact]
    public void Mute_silences_voices()
    {
        using var all = Open(HivelyTestModules.AhxFeatures());
        Assert.True(all.SupportsChannelMute);
        for (int c = 0; c < 4; c++) all.SetChannelMuted(c, true);
        Assert.Equal(0f, Peak(RenderAll(all)));

        using var one = Open(HivelyTestModules.AhxFeatures());
        using var none = Open(HivelyTestModules.AhxFeatures());
        one.SetChannelMuted(0, true);
        var a = RenderAll(one);
        var b = RenderAll(none);
        Assert.Equal(a.Length, b.Length);
        Assert.NotEqual(a, b);
        Assert.True(Peak(a) > 0.05f);
    }

    [Fact]
    public void Channel_levels_follow_voice_volume()
    {
        using var d = Open(HivelyTestModules.HvlFeatures());
        var buf = new float[2000];
        d.Render(buf, Rate);
        d.Render(buf, Rate);
        var levels = new float[8];
        d.GetChannelLevels(levels);
        Assert.Contains(levels.Take(6), l => l > 0);
        Assert.All(levels, l => Assert.InRange(l, 0f, 1f));
        Assert.Equal(0f, levels[6]);

        d.SetChannelMuted(0, true);
        d.GetChannelLevels(levels);
        Assert.Equal(0f, levels[0]);
    }

    [Fact]
    public void Stereo_separation_zero_is_mono()
    {
        foreach (var builder in new[] { HivelyTestModules.AhxFeatures(), HivelyTestModules.HvlFeatures() })
        {
            using var d = Open(builder);
            d.Apply(RenderOptions.Default with { StereoSeparationPercent = 0 });
            var pcm = RenderAll(d);
            float maxDiff = 0;
            for (int i = 0; i < pcm.Length; i += 2) maxDiff = Math.Max(maxDiff, Math.Abs(pcm[i] - pcm[i + 1]));
            Assert.True(maxDiff < 0.01f, $"L/R differ by {maxDiff}");
            Assert.True(Peak(pcm) > 0.05f);
        }
    }

    [Fact]
    public void Changing_sample_rate_reinitialises()
    {
        using var d = Open(HivelyTestModules.AhxFeatures());
        var pcm = RenderAll(d, rate: 22050);
        Assert.Equal((long)Math.Round(d.Info.Duration.TotalSeconds * 50) * (22050 / 50), pcm.Length / 2);
        Assert.True(Peak(pcm) > 0.1f);
    }

    [Fact]
    public void Position_reports_order_row_speed_and_time()
    {
        using var d = Open(HivelyTestModules.AhxFeatures());
        var p0 = d.Position;
        Assert.Equal(0, p0.Order);
        Assert.Equal(0, p0.Row);
        Assert.Equal(6, p0.Speed);
        Assert.Equal(50, p0.Tempo);
        var buf = new float[(Rate / 50) * 2 * 6 * 3]; // 3 rows at speed 6
        d.Render(buf, Rate);
        var p = d.Position;
        Assert.Equal(0, p.Order);
        Assert.Equal(p.Order, p.Pattern);
        Assert.Equal(3, p.Row);
        Assert.Equal(TimeSpan.FromSeconds(18 / 50.0), p.Time);
    }

    [Fact]
    public void Order_maps_to_itself()
    {
        using var d = Open(HivelyTestModules.AhxFeatures());
        Assert.Equal(0, d.GetOrderPattern(0));
        Assert.Equal(3, d.GetOrderPattern(3));
        Assert.Equal(-1, d.GetOrderPattern(4));
        Assert.Equal(-1, d.GetOrderPattern(-1));
        Assert.Null(d.GetPattern(4));
        Assert.Null(d.GetPattern(-1));
    }

    [Fact]
    public void Ahx_pattern_formatting()
    {
        using var d = Open(HivelyTestModules.AhxFeatures());
        var p = d.GetPattern(1)!;
        Assert.Equal(1, p.Index);
        Assert.Equal(16, p.Rows);
        Assert.Equal(4, p.Channels);

        // Channel 1 plays the lead track transposed by +5: C-3 -> F-3.
        Assert.Equal(new PatternCell("F-3", "01", "", ""), p[0, 1]);
        Assert.Equal(new PatternCell("A-3", "", "", "308"), p[2, 1]);
        Assert.Equal(new PatternCell("", "", "", "103"), p[6, 1]);
        Assert.Equal(new PatternCell("F-4", "01", "", "ED2"), p[8, 1]);
        Assert.Equal(PatternCell.Empty, p[1, 1]);
        // Channel 2: square track transposed by -3: C-2 -> A-1.
        Assert.Equal(new PatternCell("A-1", "02", "", ""), p[0, 2]);
        Assert.Equal(new PatternCell("", "", "", "910"), p[4, 2]);
        // Channel 3: bass +12: C-1 -> C-2.
        Assert.Equal(new PatternCell("C-2", "04", "", ""), p[0, 3]);
        // Channel 0: drums, F-3 (note 30) untransposed, with EC2.
        Assert.Equal(new PatternCell("F-3", "03", "", "EC2"), p[8, 0]);
    }

    [Fact]
    public void Hvl_pattern_formatting_uses_both_effect_columns()
    {
        using var d = Open(HivelyTestModules.HvlFeatures());
        var p = d.GetPattern(0)!;
        Assert.Equal(6, p.Channels);
        Assert.Equal(new PatternCell("C-3", "01", "EF1", "740"), p[0, 0]);
        Assert.Equal(new PatternCell("", "", "420", "7C0"), p[12, 0]);
        Assert.Equal(new PatternCell("C-4", "01", "EF1", "740"), p[0, 4]); // +12
        Assert.Equal(new PatternCell("", "", "E24", "450"), p[6, 1]);

        var last = d.GetPattern(2)!;
        Assert.Equal(new PatternCell("", "", "B00", ""), last[7, 0]);
    }

    [Theory]
    [InlineData(1, "C-1")]
    [InlineData(2, "C#1")]
    [InlineData(12, "B-1")]
    [InlineData(13, "C-2")]
    [InlineData(60, "B-5")]
    [InlineData(61, "???")]
    [InlineData(0, "???")]
    public void Note_names(int note, string expected) => Assert.Equal(expected, HivelyDecoder.FormatNote(note));

    [Fact]
    public void Jumps_to_an_order_position_with_the_time_played_until_there()
    {
        using var d = Open(HivelyTestModules.HvlFeatures());
        Assert.True(d.Info.Orders > 1);
        var last = d.Info.Orders - 1;
        d.SeekOrder(last);
        Assert.Equal(last, d.Position.Order);
        Assert.True(d.Position.Time > TimeSpan.Zero);
        var buf = new float[2000];
        Assert.True(d.Render(buf, Rate) > 0);
        d.SeekOrder(0);
        Assert.Equal(0, d.Position.Order);
    }

    [Fact]
    public void Plays_a_subsong_from_its_own_start()
    {
        using var d = Open(HivelyTestModules.AhxV0SpeedMultiplier());
        Assert.Equal(2, d.Info.Subsongs);
        Assert.Equal(0, d.Info.Subsong);
        var first = d.Info;

        d.SelectSubsong(1);
        Assert.Equal(1, d.Info.Subsong);
        Assert.NotSame(first, d.Info);
        Assert.Equal(1, d.Position.Order); // the subsong starts at position 1
        Assert.True(d.Info.Duration < first.Duration);
        Assert.True(d.Render(new float[2000], Rate) > 0);

        d.SelectSubsong(5); // no such song: ignored
        Assert.Equal(1, d.Info.Subsong);
    }
}
