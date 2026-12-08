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
    public void A_tune_whose_init_clears_the_cassette_buffer_still_has_its_play_called()
    {
        // The driver lives outside $0000-$03FF, which the PSID format leaves to the tune (HVSC has many that clear
        // $0334-$03BF in init; with the driver there they were silent).
        var player = new SidPlayer(SidTune.Parse(SidBuilder.Tune(clearsCassetteBuffer: true)), Rate);
        player.Start(0);
        player.SkipTo(TimeSpan.FromSeconds(2));
        Assert.InRange(player.Machine.Ram[SidBuilder.PlayCounter] / 2.0, 49, 51);
    }

    [Fact]
    public void An_rsid_starts_at_init_and_runs_by_itself()
    {
        using var decoder = SidDecoder.Open(SidBuilder.Tune(rsid: true), "test.sid");
        Assert.Contains("RSID", decoder.Info.FormatName);
        Assert.True(Rms(Render(decoder, 0.5)) > 0.02);
    }

    [Fact]
    public void An_rsid_handler_may_end_where_the_kernal_scans_the_keyboard()
    {
        // The handler counts at $2000 and ends with JMP $EA7B, as several HVSC tunes' handlers do.
        byte[] code =
        [
            0x78, 0xA9, 0x0E, 0x8D, 0x14, 0x03, 0xA9, 0x10, 0x8D, 0x15, 0x03, // SEI; $0314 = $100E
            0x58, 0x60, 0xEA, // CLI RTS
            0xEE, 0x00, 0x20, 0x4C, 0x7B, 0xEA, // $100E: INC $2000, JMP $EA7B
        ];
        var player = new SidPlayer(SidTune.Parse(SidBuilder.Rsid(code)), Rate);
        player.Start(0);
        player.SkipTo(TimeSpan.FromSeconds(2));
        Assert.InRange(player.Machine.Ram[0x2000] / 2.0, 55, 65); // the KERNAL's 60 Hz timer
    }

    [Fact]
    public void An_rsid_init_that_returns_with_its_own_code_under_the_kernal_plays_on()
    {
        // Init banks the KERNAL out, puts SEI and a loop where the KERNAL's reset loop is ($FCE2), takes the
        // interrupt itself ($FFFE) and returns. A return to $FCE2 ran that loop and the tune stopped.
        byte[] code =
        [
            0x78, 0xA9, 0x35, 0x85, 0x01, // SEI; $01 = $35
            0xA9, 0x78, 0x8D, 0xE2, 0xFC, 0xA9, 0x4C, 0x8D, 0xE3, 0xFC, // $FCE2: SEI, JMP $FCE3
            0xA9, 0xE3, 0x8D, 0xE4, 0xFC, 0xA9, 0xFC, 0x8D, 0xE5, 0xFC,
            0xA9, 0x28, 0x8D, 0xFE, 0xFF, 0xA9, 0x10, 0x8D, 0xFF, 0xFF, // $FFFE = $1028
            0x58, 0x60, 0xEA, 0xEA, 0xEA, // CLI RTS
            0x48, 0xEE, 0x00, 0x20, 0xAD, 0x0D, 0xDC, 0x68, 0x40, // $1028: PHA, INC $2000, LDA $DC0D, PLA, RTI
        ];
        var player = new SidPlayer(SidTune.Parse(SidBuilder.Rsid(code)), Rate);
        player.Start(0);
        player.SkipTo(TimeSpan.FromSeconds(2));
        Assert.InRange(player.Machine.Ram[0x2000] / 2.0, 55, 65);
    }

    [Fact]
    public void A_damaged_song_length_is_skipped_not_thrown()
    {
        var db = new SongLengths.Database();
        SongLengths.Parse("0123456789abcdef0123456789abcdef=0:99999999999999 3:00", db);
        Assert.Equal([TimeSpan.FromMinutes(3)], db.Lengths["0123456789abcdef0123456789abcdef"]);
    }

    [Fact]
    public void A_sid_address_named_twice_makes_one_chip()
    {
        var file = SidBuilder.Tune(secondSid: 0xD420);
        file[0x05] = 4; // version 4: a third SID at $7B
        file[0x7B] = file[0x7A];
        Assert.Equal(2, SidTune.Parse(file).Chips.Count);
    }

    [Fact]
    public void Free_pages_named_over_the_tune_are_not_trusted_with_the_driver()
    {
        var file = SidBuilder.Tune();
        file[0x78] = 0x10; // "page $10 is free": the tune's own code is there
        file[0x79] = 0x01;
        var player = new SidPlayer(SidTune.Parse(file), Rate);
        player.Start(0);
        player.SkipTo(TimeSpan.FromSeconds(2));
        Assert.InRange(player.Machine.Ram[SidBuilder.PlayCounter] / 2.0, 49, 51);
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
    public void Song_length_lines_are_parsed_old_and_new_style_with_the_path_before_them()
    {
        var table = new SongLengths.Database();
        var path = SongLengths.Parse("; /x.sid", table);
        SongLengths.Parse("0123456789abcdef0123456789abcdef=3:12 0:45.500 1:02(G)", table, path);
        var lengths = Assert.Single(table.Lengths).Value;
        Assert.Equal([TimeSpan.FromSeconds(192), TimeSpan.FromSeconds(45.5), TimeSpan.FromSeconds(62)], lengths);
        Assert.Equal("/x.sid", table.Paths["0123456789abcdef0123456789abcdef"]);
    }

    private static readonly string[] StilText =
    [
        "#  STIL v85 - SID Tune Information List",
        "",
        "/MUSICIANS/T/Stil.sid",
        "  TITLE: Popcorn",
        " ARTIST: Gershon Kingsley",
        "COMMENT: Two lines of",
        "         comment.",
        "(#2)",
        "  TITLE: Axel F [from Beverly Hills Cop]",
        "",
        "/MUSICIANS/T/Other.sid",
        "COMMENT: Not this one.",
    ];

    [Fact]
    public void Stil_entries_hold_the_files_fields_and_each_songs_own()
    {
        var entry = Stil.Parse(StilText)["/MUSICIANS/T/Stil.sid"];
        Assert.Equal(["Title: Popcorn", "Artist: Gershon Kingsley", "Comment: Two lines of comment."], Stil.Describe(entry.For(0)));
        Assert.Equal("Title: Axel F [from Beverly Hills Cop]", Stil.Describe(entry.For(1)).Last());
    }

    [Fact]
    public void Stil_text_is_added_to_the_message_of_a_tune_in_an_unpacked_hvsc()
    {
        var dir = Directory.CreateTempSubdirectory("ph-stil-");
        try
        {
            var data = SidBuilder.Tune(songs: 2, title: "Stil In Tree");
            var file = Path.Combine(dir.FullName, "MUSICIANS", "T", "Stil.sid");
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllBytes(file, data);
            Directory.CreateDirectory(Path.Combine(dir.FullName, "DOCUMENTS"));
            File.WriteAllLines(Path.Combine(dir.FullName, "DOCUMENTS", "STIL.txt"), StilText);

            using var decoder = new SidDecoderFactory().Open(new ModuleFile(file, "Stil.sid", data));
            Assert.Contains("Title: Popcorn", decoder.Info.Message);
            Assert.DoesNotContain("Axel F", decoder.Info.Message);
            decoder.SelectSubsong(1);
            Assert.Contains("Axel F", decoder.Info.Message);
        }
        finally
        {
            dir.Delete(true);
        }
    }

    [Fact]
    public void Downloaded_documents_give_a_loose_file_its_length_and_stil_text_through_its_md5()
    {
        var dir = Directory.CreateTempSubdirectory("ph-hvsc-");
        var documents = Path.Combine(dir.FullName, "data");
        SidDecoderFactory.HvscFolders.Add(documents);
        try
        {
            var data = SidBuilder.Tune(title: "Loose Stil Tune");
            var file = Path.Combine(dir.FullName, "downloads", "popcorn.sid");
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllBytes(file, data);
            Directory.CreateDirectory(documents);
            File.WriteAllLines(Path.Combine(documents, "Songlengths.md5"),
                ["[Database]", "; /MUSICIANS/T/Stil.sid", Convert.ToHexStringLower(MD5.HashData(data)) + "=2:05"]);
            File.WriteAllLines(Path.Combine(documents, "STIL.txt"), StilText);

            using var decoder = new SidDecoderFactory().Open(new ModuleFile(file, "popcorn.sid", data));
            Assert.Equal(TimeSpan.FromSeconds(125), decoder.Info.Duration);
            Assert.Contains("Artist: Gershon Kingsley", decoder.Info.Message);
        }
        finally
        {
            SidDecoderFactory.HvscFolders.Remove(documents);
            dir.Delete(true);
        }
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
