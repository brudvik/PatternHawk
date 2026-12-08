using PatternHawk.Application.Decoding;
using PatternHawk.Decoding.Gme;
using PatternHawk.Decoding.OpenMpt;
using PatternHawk.Decoding.Hively;
using PatternHawk.Tests.TestData;

namespace PatternHawk.Tests.Gme;

/// <summary>Game music through libgme, with VGM files made here (CI installs libgme on every platform).</summary>
public class GmeDecoderTests
{
    private static GmeDecoder Open(byte[] data, string name = "tune.vgm")
    {
        Assert.True(GmeDecoderFactory.IsAvailable, "libgme was not found");
        return GmeDecoder.Open(data, name);
    }

    private static (int Frames, float Peak) RenderAll(IModuleDecoder d, int rate = 48000, int max = 48000 * 60)
    {
        var buffer = new float[2048];
        var frames = 0;
        var peak = 0f;
        while (frames < max)
        {
            var n = d.Render(buffer, rate);
            if (n == 0) break;
            frames += n;
            for (var i = 0; i < n * 2; i++) peak = Math.Max(peak, Math.Abs(buffer[i]));
        }
        return (frames, peak);
    }

    [Fact]
    public void A_vgm_plays_its_length_and_a_fade_then_ends()
    {
        using var d = Open(VgmBuilder.Tone(2, "Green Hill", "Sonic Test", "Composer X"));
        Assert.Equal(("Green Hill", "Composer X", "vgm"), (d.Info.Title, d.Info.Artist, d.Info.FormatId));
        Assert.Contains("Sonic Test", d.Info.Message);
        Assert.Contains("Ripped by PatternHawk tests", d.Info.Message);
        Assert.Equal(TimeSpan.FromSeconds(2) + GmeDecoder.Fade, d.Info.Duration);
        Assert.Equal(0, d.Info.Orders);
        Assert.True(d.Info.Channels >= 4); // the SN76489's three squares and noise
        Assert.Null(d.GetPattern(0));

        var (frames, peak) = RenderAll(d);
        Assert.True(peak > 0.05f, $"silent: peak {peak}");
        // The tone stops after 2 s and silence ends the track early; it never runs past length + fade.
        Assert.InRange(frames / 48000.0, 1.9, 10.5);
    }

    [Fact]
    public void Loop_plays_on_past_the_length_and_seek_moves_the_clock()
    {
        using var d = Open(VgmBuilder.Tone(3, "Loop", loop: true));
        d.Apply(new RenderOptions(Loop: true));
        var (frames, _) = RenderAll(d, max: 48000 * 15);
        Assert.InRange(frames, 48000 * 15 - 2048, 48000 * 15 + 2048); // still going after the length and the fade

        d.Seek(TimeSpan.FromSeconds(1));
        Assert.InRange(d.Position.Time.TotalSeconds, 0.9, 1.2);
    }

    [Fact]
    public void A_vgz_is_unpacked_and_the_rate_may_change_while_playing()
    {
        using var d = Open(VgmBuilder.Gzip(VgmBuilder.Tone(2, "Packed")), "tune.vgz");
        Assert.Equal(("Packed", "vgz"), (d.Info.Title, d.Info.FormatId));
        var buffer = new float[2048];
        Assert.Equal(1024, d.Render(buffer, 44100));
        Assert.Equal(1024, d.Render(buffer, 48000)); // made anew at 48 kHz, in the same place
        Assert.InRange(d.Position.Time.TotalMilliseconds, 20, 60);
    }

    [Fact]
    public void Muting_every_voice_silences_it()
    {
        using var d = Open(VgmBuilder.Tone(1));
        for (var c = 0; c < d.Info.Channels; c++) d.SetChannelMuted(c, true);
        Assert.Equal(0f, RenderAll(d, max: 24000).Peak);
    }

    [Fact]
    public void The_registry_picks_libgme_for_game_music_by_header_and_extension()
    {
        var registry = new DecoderRegistry([new OpenMptDecoderFactory(), new HivelyDecoderFactory(), new GmeDecoderFactory()]);
        Assert.True(GmeDecoderFactory.IsAvailable, "libgme was not found");
        Assert.True(registry.IsModuleName("Mario.nsf"));
        Assert.True(registry.IsModuleName("chrono.spc"));
        Assert.True(registry.IsModuleName("track.vgz"));
        using var d = registry.Open(new PatternHawk.Application.Abstractions.ModuleFile("x.vgm", "x.vgm", VgmBuilder.Tone(1, "Via registry")));
        Assert.Equal("Via registry", d.Info.Title);

        var gme = new GmeDecoderFactory();
        Assert.False(gme.CanDecode(VgmBuilder.Gzip([1, 2, 3]), "gz")); // gzip that is not a .vgz
        Assert.False(gme.CanDecode("M.K."u8, "mod"));
        Assert.Throws<ModuleLoadException>(() => GmeDecoder.Open(new byte[64], "empty.nsf"));
    }
}
