using System.Security.Cryptography;
using PatternHawk.Application.Abstractions;
using PatternHawk.Application.Decoding;
using PatternHawk.Decoding.Sid;
using PatternHawk.Tests.TestData;

namespace PatternHawk.Tests.Sid;

public class SidDecoderTests
{
    private const int Rate = 44100;

    private static float[] Render(IModuleDecoder decoder, double seconds)
    {
        var buffer = new float[(int)(Rate * seconds) * 2];
        var done = 0;
        while (done < buffer.Length / 2)
        {
            var n = decoder.Render(buffer.AsSpan(done * 2, Math.Min(4096, buffer.Length / 2 - done) * 2), Rate);
            if (n == 0) break;
            done += n;
        }
        return buffer[..(done * 2)];
    }

    private static double Rms(float[] s) => Math.Sqrt(s.Select(x => (double)x * x).Average());

    /// <summary>Upward zero crossings per second of the left channel: the pitch of a plain sawtooth.</summary>
    private static double Crossings(float[] s) =>
        Enumerable.Range(1, s.Length / 2 - 1).Count(i => s[(i - 1) * 2] < 0 && s[i * 2] >= 0) / (s.Length / 2.0 / Rate);

    [Fact]
    public void Reads_the_header()
    {
        var tune = SidTune.Parse(SidBuilder.Tune(songs: 3, startSong: 2, mos8580: true, secondSid: 0xD420));
        Assert.False(tune.IsRsid);
        Assert.Equal(0x1000, tune.LoadAddress);
        Assert.Equal(0x1000, tune.InitAddress);
        Assert.Equal(0x1020, tune.PlayAddress);
        Assert.Equal(3, tune.Songs);
        Assert.Equal(1, tune.StartSong);
        Assert.Equal("Test Tune", tune.Title);
        Assert.Equal("PatternHawk", tune.Author);
        Assert.Equal("2026 Test", tune.Released);
        Assert.False(tune.IsNtsc);
        Assert.Equal([0xD400, 0xD420], tune.Chips.Select(c => (int)c.Address));
        Assert.All(tune.Chips, c => Assert.Equal(SidModel.Mos8580, c.Model));
    }

    [Fact]
    public void The_factory_takes_psid_and_rsid_only()
    {
        var factory = new SidDecoderFactory();
        Assert.True(factory.CanDecode(SidBuilder.Tune(), "sid"));
        Assert.True(factory.CanDecode(SidBuilder.Tune(rsid: true), "sid"));
        Assert.False(factory.CanDecode("M.K."u8, "sid"));
        Assert.Throws<ModuleLoadException>(() => factory.Open(new byte[] { (byte)'P', (byte)'S', (byte)'I', (byte)'D', 0, 9 }, "bad.sid"));
    }

    [Fact]
    public void Plays_the_start_song_with_its_info()
    {
        using var decoder = SidDecoder.Open(SidBuilder.Tune(songs: 3, startSong: 2), "test.sid");
        Assert.Equal("Test Tune", decoder.Info.Title);
        Assert.Equal("PatternHawk", decoder.Info.Artist);
        Assert.Equal("sid", decoder.Info.FormatId);
        Assert.Equal(3, decoder.Info.Subsongs);
        Assert.Equal(1, decoder.Info.Subsong);
        Assert.Equal(3, decoder.Info.Channels);
        Assert.Equal(TimeSpan.FromMinutes(3), decoder.Info.Duration);
        Assert.True(Rms(Render(decoder, 0.5)) > 0.02);
    }

    [Fact]
    public void Each_song_is_a_subsong_with_its_own_pitch()
    {
        using var decoder = SidDecoder.Open(SidBuilder.Tune(songs: 2), "test.sid");
        var first = Crossings(Render(decoder, 0.5)[(Rate / 4 * 2)..]);
        decoder.SelectSubsong(1);
        Assert.Equal(1, decoder.Info.Subsong);
        var second = Crossings(Render(decoder, 0.5)[(Rate / 4 * 2)..]);
        // Pitch high byte $10 vs $18: half as high again.
        Assert.InRange(second / first, 1.4, 1.6);
    }

    [Theory]
    [InlineData(false, 50.1)] // PAL frame rate
    [InlineData(true, 59.8)] // CIA timer A at the KERNAL's 60 Hz
    public void Play_is_called_at_the_rate_the_header_asks(bool cia, double perSecond)
    {
        var player = new SidPlayer(SidTune.Parse(SidBuilder.Tune(cia: cia)), Rate);
        player.Start(0);
        player.SkipTo(TimeSpan.FromSeconds(2));
        var calls = player.Machine.Ram[SidBuilder.PlayCounter];
        Assert.InRange(calls / 2.0, perSecond - 1, perSecond + 1);
    }

    [Fact]
    public void An_rsid_starts_at_init_and_runs_by_itself()
    {
        using var decoder = SidDecoder.Open(SidBuilder.Tune(rsid: true), "test.sid");
        Assert.Contains("RSID", decoder.Info.FormatName);
        Assert.True(Rms(Render(decoder, 0.5)) > 0.02);
    }

    [Fact]
    public void A_muted_voice_is_silent()
    {
        using var decoder = SidDecoder.Open(SidBuilder.Tune(), "test.sid");
        decoder.SetChannelMuted(0, true);
        Assert.True(Rms(Render(decoder, 0.5)[(Rate / 4 * 2)..]) < 0.002);
        var levels = new float[3];
        decoder.GetChannelLevels(levels);
        Assert.Equal(0, levels[0]);
    }

    [Fact]
    public void Seeking_goes_forward_and_back()
    {
        using var decoder = SidDecoder.Open(SidBuilder.Tune(), "test.sid");
        decoder.Seek(TimeSpan.FromSeconds(10));
        Assert.InRange(decoder.Position.Time.TotalSeconds, 9.99, 10.01);
        decoder.Seek(TimeSpan.FromSeconds(2));
        Assert.InRange(decoder.Position.Time.TotalSeconds, 1.99, 2.01);
        Assert.True(Rms(Render(decoder, 0.2)) > 0.02);
    }

    [Fact]
    public void Two_sids_give_six_voices_in_stereo()
    {
        using var decoder = SidDecoder.Open(SidBuilder.Tune(secondSid: 0xD420), "test.sid");
        Assert.Equal(6, decoder.Info.Channels);
        var s = Render(decoder, 0.5);
        var left = Math.Sqrt(Enumerable.Range(0, s.Length / 2).Average(i => (double)s[i * 2] * s[i * 2]));
        var right = Math.Sqrt(Enumerable.Range(0, s.Length / 2).Average(i => (double)s[i * 2 + 1] * s[i * 2 + 1]));
        Assert.True(left > 0.02); // the tune plays on the first SID, which goes left
        Assert.True(right < left / 10);
    }

    [Fact]
    public void Takes_the_length_from_songlengths_md5_next_to_the_file_and_stops_there()
    {
        var dir = Directory.CreateTempSubdirectory("ph-sid-");
        try
        {
            var data = SidBuilder.Tune(songs: 2);
            var file = Path.Combine(dir.FullName, "MUSICIANS", "T", "Test.sid");
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllBytes(file, data);
            Directory.CreateDirectory(Path.Combine(dir.FullName, "DOCUMENTS"));
            File.WriteAllLines(Path.Combine(dir.FullName, "DOCUMENTS", "Songlengths.md5"),
            [
                "[Database]",
                "; /MUSICIANS/T/Test.sid",
                Convert.ToHexStringLower(MD5.HashData(data)) + "=0:01.500 0:03",
            ]);

            using var decoder = new SidDecoderFactory().Open(new ModuleFile(file, "Test.sid", data));
            Assert.Equal(TimeSpan.FromSeconds(1.5), decoder.Info.Duration);
            Assert.InRange(Render(decoder, 5).Length / 2 / (double)Rate, 1.49, 1.51);
            decoder.SelectSubsong(1);
            Assert.Equal(TimeSpan.FromSeconds(3), decoder.Info.Duration);
        }
        finally
        {
            dir.Delete(true);
        }
    }

    [Fact]
    public void Song_length_lines_are_parsed_old_and_new_style()
    {
        var table = new Dictionary<string, TimeSpan[]>();
        SongLengths.Parse("; /x.sid", table);
        SongLengths.Parse("0123456789abcdef0123456789abcdef=3:12 0:45.500 1:02(G)", table);
        var lengths = Assert.Single(table).Value;
        Assert.Equal([TimeSpan.FromSeconds(192), TimeSpan.FromSeconds(45.5), TimeSpan.FromSeconds(62)], lengths);
    }

    [Fact]
    public void The_registry_lists_sid_and_opens_it_through_the_sid_factory()
    {
        var registry = new DecoderRegistry([new PatternHawk.Decoding.OpenMpt.OpenMptDecoderFactory(), new SidDecoderFactory()]);
        Assert.Contains("sid", registry.Extensions);
        using var decoder = registry.Open(new ModuleFile("x/Test.sid", "Test.sid", SidBuilder.Tune()));
        Assert.IsType<SidDecoder>(decoder);
    }

    [Fact]
    public void With_loop_on_a_song_plays_past_its_length()
    {
        using var decoder = SidDecoder.Open(SidBuilder.Tune(), "test.sid");
        decoder.Apply(new RenderOptions(Loop: true));
        decoder.Seek(TimeSpan.FromMinutes(3) - TimeSpan.FromSeconds(0.1));
        Assert.Equal(Rate / 2, Render(decoder, 0.5).Length / 2);
    }
}
