using System.Text.Json;
using PatternHawk.Decoding.Sid;
using PatternHawk.Tests.TestData;

namespace PatternHawk.Tests.Sid;

/// <summary>RSID tunes with the BASIC flag, run by Microsoft's 6502 BASIC (tools/msbasic).</summary>
public class SidBasicTests
{
    private const int Rate = 44100;

    private static SidPlayer Start(byte[] file, int song = 0)
    {
        var player = new SidPlayer(SidTune.Parse(file), Rate);
        player.Start(song);
        return player;
    }

    /// <summary>Runs until the program is over or the time is up.</summary>
    private static void RunFor(SidPlayer player, double seconds)
    {
        var buffer = new float[Rate / 100 * 2];
        for (var i = 0; i < seconds * 100 && !player.ProgramEnded; i++) player.Render(buffer, Rate / 100);
    }

    private static readonly string[] Note =
    [
        "10 POKE54296,15:POKE54277,0:POKE54278,240",
        "20 POKE54273,PEEK(780)*8+16:POKE54276,33",
    ];

    [Fact]
    public void A_basic_program_plays_and_the_song_ends_with_it()
    {
        using var decoder = SidDecoder.Open(SidBuilder.BasicTune(1, [.. Note, "30 FORI=1TO300:NEXT:POKE54276,32"]), "basic.sid");
        var buffer = new float[Rate / 4 * 2];
        var first = decoder.Render(buffer, Rate);
        var rms = Math.Sqrt(buffer.Take(first * 2).Average(x => (double)x * x));
        Assert.True(rms > 0.02, $"rms {rms} frames {first}");
        var total = first;
        for (var n = first; n > 0 && total < Rate * 20; total += n) n = decoder.Render(buffer, Rate);
        Assert.True(total < Rate * 5, $"played {total / (double)Rate:F1} s");
    }

    [Fact]
    public void A_song_started_again_after_the_program_ended_runs_again()
    {
        // Seeking back or choosing the song again restarts it on the same machine: BASIC must start from cold again.
        var player = Start(SidBuilder.BasicTune(1, "10 POKE49152,PEEK(49152)+1:POKE49153,42", "20 END"));
        RunFor(player, 2);
        Assert.True(player.ProgramEnded);
        player.Start(0);
        RunFor(player, 2);
        Assert.True(player.ProgramEnded);
        Assert.Equal(1, player.Machine.Ram[49152]);
        Assert.Equal(42, player.Machine.Ram[49153]);
    }

    [Fact]
    public void The_song_number_is_in_780_and_sys_42926_keeps_it_there()
    {
        // HVSC's BASIC tunes with several songs start like this: SYS 42926 is NEWSTT in Commodore's BASIC.
        var file = SidBuilder.BasicTune(3, "10 SYS42926:POKE2000,PEEK(780)+1:POKE2001,PEEK(780)", "20 END");
        for (var song = 0; song < 3; song++)
        {
            var player = Start(file, song);
            RunFor(player, 2);
            Assert.True(player.ProgramEnded);
            Assert.Equal(song + 1, player.Machine.Ram[2000]);
            Assert.Equal(song, player.Machine.Ram[2001]);
            Assert.DoesNotContain("?", player.Machine.BasicOutput.ToString());
        }
    }

    [Fact]
    public void Ti_counts_sixty_jiffies_a_second()
    {
        var player = Start(SidBuilder.BasicTune(1, "10 T=TI", "20 IFTI<T+60THEN20"));
        RunFor(player, 5);
        Assert.True(player.ProgramEnded);
        Assert.InRange(player.Elapsed.TotalSeconds, 0.98, 1.05);
    }

    [Fact]
    public void A_program_that_leaves_a_player_in_the_interrupt_plays_on_after_it_ends()
    {
        // INC $2000, JMP $EA31 as the IRQ handler, then END: on a C64 the music goes on at READY.
        var player = Start(SidBuilder.BasicTune(1,
            "10 FORI=0TO5:READA:POKE49152+I,A:NEXT",
            "20 POKE8192,0:POKE56333,127:POKE788,0:POKE789,192:POKE56333,129:END",
            "30 DATA238,0,32,76,49,234"));
        RunFor(player, 1);
        Assert.False(player.ProgramEnded);
        Assert.True(player.Machine.BasicWantsInput, player.Machine.BasicOutput.ToString() + " t=" + player.Elapsed);
        var calls = player.Machine.Ram[0x2000];
        Assert.True(calls is >= 50 and <= 62, $"{calls} calls"); // 60 Hz, less the time the program took
    }

    [Fact]
    public void A_program_without_its_end_marker_still_runs()
    {
        // Some files in HVSC end right after the last line, without the two zero bytes that end a program.
        var file = SidBuilder.BasicTune(1, "10 POKE2000,42", "20 END");
        var player = Start(file[..^2]);
        RunFor(player, 1);
        Assert.True(player.ProgramEnded);
        Assert.Equal(42, player.Machine.Ram[2000]);
    }

    [Fact]
    public void Print_puts_screen_codes_on_the_screen_where_peek_finds_them()
    {
        // HOME, then reverse on and "A": screen code 1 with the reverse bit, in light blue; then a new line.
        var player = Start(SidBuilder.BasicTune(1,
            "10 PRINTCHR$(147)CHR$(18)\"A\":POKE2000,PEEK(1024):POKE2001,PEEK(55296)AND15:POKE2002,PEEK(214)"));
        RunFor(player, 1);
        Assert.Equal(0x81, player.Machine.Ram[2000]);
        Assert.Equal(14, player.Machine.Ram[2001]);
        Assert.Equal(1, player.Machine.Ram[2002]);
    }

    [Fact]
    public void With_the_screen_moved_to_d400_print_writes_into_the_sid()
    {
        // POKE 648,212 puts the screen on the SID: HOME and "O" (screen code 15) is $D400 = 15.
        var player = Start(SidBuilder.BasicTune(1, "10 POKE648,212:PRINTCHR$(19)\"O\";:POKE648,4"));
        var writes = new List<(int, byte)>();
        player.Machine.IoWritten = (address, value) => writes.Add((address, value));
        RunFor(player, 1);
        Assert.Contains((0xD400, (byte)15), writes);
    }

    [Fact]
    public void A_note_left_on_when_the_program_ends_plays_on()
    {
        using var decoder = SidDecoder.Open(SidBuilder.BasicTune(1, [.. Note, "30 END"]), "basic.sid");
        var buffer = new float[Rate * 2];
        for (var i = 0; i < 3; i++) Assert.Equal(Rate, decoder.Render(buffer, Rate));
        Assert.True(Math.Sqrt(buffer.Average(x => (double)x * x)) > 0.02);
    }

    [Fact]
    public void Page_zero_below_14_is_as_on_a_c64()
    {
        // $0F (GARBFL on a C64) is 4 after RUN, as CRUNCH leaves it; $03-$06 hold the AYINT and GIVAYF vectors.
        var player = Start(SidBuilder.BasicTune(1, "10 POKE2000,PEEK(15):POKE2001,PEEK(4):POKE2002,PEEK(6)"));
        RunFor(player, 1);
        Assert.Equal(4, player.Machine.Ram[2000]);
        Assert.InRange(player.Machine.Ram[2001], 0xA0, 0xBF);
        Assert.InRange(player.Machine.Ram[2002], 0xA0, 0xBF);
    }

    [Fact]
    public void Basic_errors_are_reported_in_its_output()
    {
        var player = Start(SidBuilder.BasicTune(1, "10 GOTO 99"));
        RunFor(player, 1);
        Assert.True(player.ProgramEnded);
        Assert.Contains("UNDEF'D STATEMENT", player.Machine.BasicOutput.ToString());
    }

    /// <summary>
    /// BASIC lines that POKE machine code to an address: a loop as line 1, the bytes as DATA from line 900, 16 to a
    /// line (a line of BASIC holds at most 255 bytes).
    /// </summary>
    private static string[] Code(int at, params byte[] code) =>
        [$"1 FORI=0TO{code.Length - 1}:READA:POKE{at}+I,A:NEXT",
            .. code.Chunk(16).Select((part, i) => $"{900 + i} DATA" + string.Join(',', part))];

    [Fact]
    public void Machine_code_calls_commodores_basic_routines_by_their_c64_addresses()
    {
        // SYS 49152,42,21: the routine reads its own arguments with CHKCOM ($AEFD) and GETBYT ($B79E), as on a C64.
        var file = SidBuilder.BasicTune(1, [.. Code(49152,
            0x20, 0xFD, 0xAE, 0x20, 0x9E, 0xB7, 0x8E, 0x3C, 0x03, // JSR CHKCOM, JSR GETBYT, STX 828
            0x20, 0xFD, 0xAE, 0x20, 0x9E, 0xB7, 0x8E, 0x3D, 0x03, // the same into 829
            0x60), "20 SYS49152,42,7*3:POKE830,1"]);
        var player = Start(file);
        RunFor(player, 2);
        Assert.Equal("READY.", player.Machine.BasicOutput.ToString().Trim());
        Assert.Equal([42, 21, 1], player.Machine.Ram[828..831]);
    }

    [Fact]
    public void Basic_extensions_add_statements_and_terms_through_igone_and_ieval()
    {
        // Like the music and speech extensions in HVSC: "!" counts in 828, "@" is 7.
        var file = SidBuilder.BasicTune(1, [.. Code(49152,
            0xA9, 0x20, 0x8D, 0x08, 0x03, 0xA9, 0xC0, 0x8D, 0x09, 0x03, // IGONE ($0308) = $C020
            0xA9, 0x40, 0x8D, 0x0A, 0x03, 0xA9, 0xC0, 0x8D, 0x0B, 0x03, // IEVAL ($030A) = $C040
            0x60, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, // RTS, then up to $C020
            // $C020: JSR CHRGET, CMP #"!", BEQ +6, JSR CHRGOT, JMP $A7E7 (run the statement as BASIC would)
            0x20, 0x73, 0x00, 0xC9, 0x21, 0xF0, 0x06, 0x20, 0x79, 0x00, 0x4C, 0xE7, 0xA7,
            0xEE, 0x3C, 0x03, 0x20, 0x73, 0x00, 0x4C, 0xAE, 0xA7, // INC 828, JSR CHRGET, JMP NEWSTT ($A7AE)
            0, 0, 0, 0, 0, 0, 0, 0, 0, 0, // up to $C040
            // $C040: LDA #0, STA VALTYP, JSR CHRGET, CMP #"@", BEQ +6, JSR CHRGOT, JMP $AE8D (BASIC's term)
            0xA9, 0x00, 0x85, 0x0D, 0x20, 0x73, 0x00, 0xC9, 0x40, 0xF0, 0x06, 0x20, 0x79, 0x00, 0x4C, 0x8D, 0xAE,
            0xA0, 0x07, 0x20, 0xA2, 0xB3, 0x4C, 0x73, 0x00), // LDY #7, JSR SNGFLT ($B3A2), JMP CHRGET
            "10 POKE828,0:SYS49152", "20 !:!:!", "30 POKE829,@*3+PEEK(828)"]);
        var player = Start(file);
        RunFor(player, 2);
        Assert.Equal("READY.", player.Machine.BasicOutput.ToString().Trim());
        Assert.Equal([3, 24], player.Machine.Ram[828..830]);
    }

    [Fact]
    public void Reading_the_kernal_calls_as_data_does_not_call_them()
    {
        // A copy of $FF00-$FFFF, with the ROM on and with it off, reads CHROUT ($FFD2) and CHRIN ($FFCF) as data:
        // nothing is printed and the program does not end there.
        var file = SidBuilder.BasicTune(1, [.. Code(49152,
            0xA0, 0x00, 0xB9, 0x00, 0xFF, 0x99, 0x00, 0xC1, 0xC8, 0xD0, 0xF7, // copy $FF00-$FFFF to $C100
            0x78, 0xA9, 0x34, 0x85, 0x01, // SEI, all RAM
            0xB9, 0x00, 0xFF, 0x99, 0x00, 0xC2, 0xC8, 0xD0, 0xF7, // the RAM under it to $C200
            0xA9, 0x37, 0x85, 0x01, 0x58, 0x60), // ROMs back, CLI, RTS
            "10 SYS49152", "20 POKE828,PEEK(49152+256+210)", "30 FORI=1TO100:NEXT:POKE829,1"]);
        var player = Start(file);
        RunFor(player, 2);
        Assert.Equal("READY.", player.Machine.BasicOutput.ToString().Trim());
        Assert.Equal(player.Machine.Peek(0xFFD2), player.Machine.Ram[828]);
        Assert.Equal(1, player.Machine.Ram[829]);
    }

    [Fact]
    public void The_entry_points_match_the_basic_build()
    {
        var dir = AppContext.BaseDirectory;
        while (dir is not null && !File.Exists(Path.Combine(dir, "tools", "msbasic", "entry.json"))) dir = Path.GetDirectoryName(dir);
        Assert.NotNull(dir);
        using var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir, "tools", "msbasic", "entry.json")));
        int Address(string name) => Convert.ToInt32(json.RootElement.GetProperty("entry").GetProperty(name).GetProperty("address").GetString()![1..], 16);
        Assert.Equal(SidPlayer.BasicInit, Address("INIT"));
        Assert.Equal(SidPlayer.BasicRun, Address("C64RUN"));
    }
}
