using PatternHawk.Application.Decoding;
using PatternHawk.Decoding.OpenMpt;
using PatternHawk.Tests.TestData;

namespace PatternHawk.Tests.OpenMpt;

public class OpenMptDecoderTests
{
    private static IModuleDecoder OpenSimple() => new OpenMptDecoderFactory().Open(ModBuilder.Simple("hello hawk"), "hello.mod");

    private static float Peak(IModuleDecoder d, int frames)
    {
        var buf = new float[frames * 2];
        var n = d.Render(buf, 48000);
        return buf.AsSpan(0, n * 2).ToArray().Select(Math.Abs).DefaultIfEmpty(0).Max();
    }

    [Fact]
    public void Library_is_available()
    {
        Assert.True(OpenMptDecoderFactory.IsAvailable(out var error), error);
        Assert.StartsWith("0.", OpenMptDecoderFactory.LibraryVersion);
    }

    [Fact]
    public void Factory_lists_the_classic_formats_and_probes_headers()
    {
        var f = new OpenMptDecoderFactory();
        foreach (var ext in new[] { "mod", "s3m", "xm", "it" }) Assert.Contains(ext, f.Extensions);
        Assert.True(f.CanDecode(ModBuilder.Simple(), "mod"));
        Assert.False(f.CanDecode(new byte[2048], "txt"));
    }

    [Fact]
    public void Reads_module_info()
    {
        using var d = OpenSimple();
        Assert.Equal("hello hawk", d.Info.Title);
        Assert.Equal("mod", d.Info.FormatId);
        Assert.Equal(4, d.Info.Channels);
        Assert.Equal("square", d.Info.SampleNames[0]);
        // 64 rows × speed 6 × 20 ms = 7.68 s
        Assert.InRange(d.Info.Duration.TotalSeconds, 7.5, 7.9);
    }

    [Fact]
    public void Renders_sound()
    {
        using var d = OpenSimple();
        Assert.True(Peak(d, 4800) > 0.01f);
    }

    [Fact]
    public void Muting_every_channel_is_silent()
    {
        using var d = OpenSimple();
        Assert.True(d.SupportsChannelMute);
        for (var c = 0; c < 4; c++) d.SetChannelMuted(c, true);
        Assert.True(Peak(d, 4800) < 1e-4f);
    }

    [Fact]
    public void Formats_pattern_cells()
    {
        using var d = OpenSimple();
        Assert.Equal(0, d.GetOrderPattern(0));
        var p = d.GetPattern(0)!;
        Assert.Equal(64, p.Rows);
        Assert.Equal(4, p.Channels);
        Assert.NotEqual("", p[0, 0].Note);
        Assert.Equal("01", p[0, 0].Instrument);
        Assert.Equal("", p[1, 0].Note);
        Assert.Null(d.GetPattern(99));
    }

    [Fact]
    public void Ends_unless_looping()
    {
        using var d = OpenSimple();
        var buf = new float[48000 * 2];
        var total = 0;
        int n;
        while ((n = d.Render(buf, 48000)) > 0) total += n;
        Assert.InRange(total / 48000.0, 7.5, 7.9);

        using var looping = OpenSimple();
        looping.Apply(RenderOptions.Default with { Loop = true });
        total = 0;
        for (var i = 0; i < 10; i++) total += looping.Render(buf, 48000);
        Assert.Equal(480000, total);
    }

    [Fact]
    public void Seeks_and_reports_position()
    {
        using var d = OpenSimple();
        d.Seek(TimeSpan.FromSeconds(3.84));
        var pos = d.Position;
        Assert.InRange(pos.Row, 31, 33);
        Assert.Equal(6, pos.Speed);
    }

    [Fact]
    public void Rejects_garbage()
    {
        Assert.Throws<ModuleLoadException>(() => new OpenMptDecoderFactory().Open(new byte[100], "junk.mod"));
    }

    [Fact]
    public void Jumps_to_an_order_position()
    {
        var data = new ModBuilder("orders").AddSquareSample()
            .AddPattern((0, 0, 428, 1)).AddPattern((0, 1, 340, 1)).Orders(0, 1, 0, 1).Build();
        using var d = new OpenMptDecoderFactory().Open(data, "orders.mod");
        d.SeekOrder(2);
        Assert.Equal(2, d.Position.Order);
        Assert.Equal(0, d.Position.Row);
        Assert.InRange(d.Position.Time.TotalSeconds, 15.2, 15.5); // two patterns of 64 rows at 0.12 s
        d.SeekOrder(99); // out of range: ignored
        Assert.Equal(2, d.Position.Order);
    }

    [Fact]
    public void An_order_never_reached_is_a_second_song()
    {
        // Pattern 0 jumps back to order 0 at its last row (Bxx), so order 1 is never reached: its own song.
        var data = new ModBuilder("two songs").AddSquareSample()
            .AddPatternWithEffects((0, 0, 428, 1, 0, 0), (63, 0, 0, 0, 0xB, 0))
            .AddPattern((0, 1, 340, 1))
            .Orders(0, 1).Build();
        using var d = new OpenMptDecoderFactory().Open(data, "two.mod");
        Assert.Equal(2, d.Info.Subsongs);
        d.SelectSubsong(1);
        Assert.Equal(1, d.Info.Subsong);
        Assert.Equal(1, d.Position.Order);
        Assert.InRange(d.Info.Duration.TotalSeconds, 7.6, 7.8);
    }

    /// <summary>Upward zero crossings per second in the left channel: the pitch of a plain wave.</summary>
    private static double Frequency(float[] stereo, int frames, int rate)
    {
        var crossings = 0;
        for (var i = 1; i < frames; i++)
            if (stereo[(i - 1) * 2] < 0 && stereo[i * 2] >= 0) crossings++;
        return crossings * (double)rate / frames;
    }

    [Fact]
    public void An_instrument_plays_alone_at_c5_and_the_song_stays_silent()
    {
        using var d = OpenSimple();
        var preview = Assert.IsAssignableFrom<IInstrumentPreview>(d);
        Assert.Equal(31, preview.PreviewCount); // a MOD always has 31 sample slots
        Assert.True(preview.StartPreview(0));

        // The song's four channels play other notes (periods 428, 340, 286, 214); alone, C-5 is the sample at
        // 8363 Hz: a 64-sample square wave at about 130.7 Hz.
        var buf = new float[48000 * 2];
        var n = d.Render(buf, 48000);
        Assert.Equal(48000, n);
        Assert.InRange(Frequency(buf, n, 48000), 128, 133);

        Assert.True(preview.StartPreview(0, 72)); // an octave up
        n = d.Render(buf, 48000);
        Assert.InRange(Frequency(buf, n, 48000), 255, 268);
        Assert.False(preview.StartPreview(31));
    }
}
