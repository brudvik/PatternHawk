using System.Text;

namespace PatternHawk.Tests.TestData;

/// <summary>
/// Builds small PSID/RSID files: init starts a sawtooth on voice 1 (each song a different pitch), play counts calls.
/// With clearsCassetteBuffer, init first zeroes $0334-$03BF.
/// </summary>
public static class SidBuilder
{
    /// <summary>Where play counts its calls.</summary>
    public const int PlayCounter = 0x2000;

    public static byte[] Tune(int songs = 1, bool rsid = false, bool cia = false, int startSong = 1, string title = "Test Tune", bool mos8580 = false, int secondSid = 0,
        bool clearsCassetteBuffer = false)
    {
        var header = new byte[0x7C];
        Encoding.ASCII.GetBytes(rsid ? "RSID" : "PSID").CopyTo(header, 0);
        Big(header, 0x04, secondSid != 0 ? 3 : 2); // version
        Big(header, 0x06, 0x7C); // data offset
        Big(header, 0x08, 0); // load address: from the data
        Big(header, 0x0A, clearsCassetteBuffer ? 0x1024 : 0x1000); // init
        Big(header, 0x0C, rsid ? 0 : 0x1020); // play
        Big(header, 0x0E, songs);
        Big(header, 0x10, startSong);
        if (cia && !rsid) header[0x15] = 0x01; // song 1: CIA timer
        Encoding.Latin1.GetBytes(title).CopyTo(header, 0x16);
        Encoding.Latin1.GetBytes("PatternHawk").CopyTo(header, 0x36);
        Encoding.Latin1.GetBytes("2026 Test").CopyTo(header, 0x56);
        header[0x77] = (byte)((mos8580 ? 2 : 1) << 4 | 0x04); // model, PAL
        if (secondSid != 0) header[0x7A] = (byte)((secondSid - 0xD000) >> 4);
        byte[] code =
        [
            0x0A, 0x0A, 0x0A, 0x69, 0x10, // ASL ASL ASL ADC #$10: song × 8 + $10 is the pitch (high byte)
            0x8D, 0x01, 0xD4, // STA $D401
            0xA9, 0x0F, 0x8D, 0x18, 0xD4, // LDA #$0F STA $D418 volume
            0xA9, 0x00, 0x8D, 0x05, 0xD4, // LDA #$00 STA $D405 attack/decay
            0xA9, 0xF0, 0x8D, 0x06, 0xD4, // LDA #$F0 STA $D406 sustain 15
            0xA9, 0x21, 0x8D, 0x04, 0xD4, // LDA #$21 STA $D404 sawtooth + gate
            0x60, // RTS
            0xEA, 0xEA, 0xEA, // padding to $1020
            0xEE, 0x00, 0x20, // play: INC $2000
            0x60, // RTS
            // $1024, init when clearsCassetteBuffer: zero $0334-$03BF (as many tunes do), then the init above
            0xA8, 0xA2, 0x8C, 0xA9, 0x00, // TAY LDX #$8C LDA #0
            0x9D, 0x33, 0x03, 0xCA, 0xD0, 0xFA, // STA $0333,X DEX BNE
            0x98, 0x4C, 0x00, 0x10, // TYA JMP $1000
        ];
        return [.. header, 0x00, 0x10, .. code];
    }

    /// <summary>
    /// An RSID with the BASIC flag: the lines ("10 POKE54296,15") are tokenised as C64 BASIC V2 does and loaded at
    /// $0801.
    /// </summary>
    public static byte[] BasicTune(int songs, params string[] lines)
    {
        var header = new byte[0x7C];
        Encoding.ASCII.GetBytes("RSID").CopyTo(header, 0);
        Big(header, 0x04, 2);
        Big(header, 0x06, 0x7C);
        Big(header, 0x0E, songs);
        Big(header, 0x10, 1);
        Encoding.Latin1.GetBytes("Basic Tune").CopyTo(header, 0x16);
        header[0x77] = 0x10 | 0x04 | 0x02; // 6581, PAL, the BASIC flag
        var program = new List<byte> { 0x01, 0x08 }; // load address $0801
        var address = 0x0801;
        foreach (var line in lines)
        {
            var space = line.IndexOf(' ');
            var body = Crunch(line[(space + 1)..]);
            address += 4 + body.Count + 1;
            program.AddRange([(byte)address, (byte)(address >> 8)]);
            var number = int.Parse(line[..space]);
            program.AddRange([(byte)number, (byte)(number >> 8)]);
            program.AddRange(body);
            program.Add(0);
        }
        program.AddRange([0, 0]);
        return [.. header, .. program];
    }

    private static readonly string[] Tokens =
        ("END FOR NEXT DATA INPUT# INPUT DIM READ LET GOTO RUN IF RESTORE GOSUB RETURN REM STOP ON WAIT LOAD SAVE " +
         "VERIFY DEF POKE PRINT# PRINT CONT LIST CLR CMD SYS OPEN CLOSE GET NEW TAB( TO FN SPC( THEN NOT STEP + - * / " +
         "^ AND OR > = < SGN INT ABS USR FRE POS SQR RND LOG EXP COS SIN TAN ATN PEEK LEN STR$ VAL ASC CHR$ LEFT$ " +
         "RIGHT$ MID$ GO").Split(' ');

    /// <summary>Tokenises a line as C64 BASIC V2 does: keywords outside quotes, nothing after DATA or REM.</summary>
    private static List<byte> Crunch(string text)
    {
        var result = new List<byte>();
        bool quote = false, data = false, rem = false;
        for (var i = 0; i < text.Length;)
        {
            var c = text[i];
            if (quote || rem || (data && c != ':'))
            {
                if (c == '"') quote = !quote;
                result.Add((byte)c);
                i++;
                continue;
            }
            if (c == '"') quote = true;
            if (c == ':') data = false;
            var token = Array.FindIndex(Tokens, t => string.CompareOrdinal(text, i, t, 0, t.Length) == 0);
            if (token < 0 || c == ' ')
            {
                result.Add((byte)c);
                i++;
                continue;
            }
            result.Add((byte)(0x80 + token));
            i += Tokens[token].Length;
            data = Tokens[token] == "DATA";
            rem = Tokens[token] == "REM";
        }
        return result;
    }

    /// <summary>An RSID of the given machine code, loaded at $1000 and started there.</summary>
    public static byte[] Rsid(params byte[] code)
    {
        var header = new byte[0x7C];
        Encoding.ASCII.GetBytes("RSID").CopyTo(header, 0);
        Big(header, 0x04, 2);
        Big(header, 0x06, 0x7C);
        Big(header, 0x0A, 0x1000); // init
        Big(header, 0x0E, 1);
        Big(header, 0x10, 1);
        header[0x77] = 0x14; // 6581, PAL
        return [.. header, 0x00, 0x10, .. code];
    }

    private static void Big(byte[] b, int at, int value)
    {
        b[at] = (byte)(value >> 8);
        b[at + 1] = (byte)value;
    }
}
