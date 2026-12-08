using System.Text;

namespace PatternHawk.Tests.TestData;

/// <summary>Builds small PSID/RSID files: init starts a sawtooth on voice 1 (each song a different pitch), play counts calls.</summary>
public static class SidBuilder
{
    /// <summary>Where play counts its calls.</summary>
    public const int PlayCounter = 0x2000;

    public static byte[] Tune(int songs = 1, bool rsid = false, bool cia = false, int startSong = 1, string title = "Test Tune", bool mos8580 = false, int secondSid = 0)
    {
        var header = new byte[0x7C];
        Encoding.ASCII.GetBytes(rsid ? "RSID" : "PSID").CopyTo(header, 0);
        Big(header, 0x04, secondSid != 0 ? 3 : 2); // version
        Big(header, 0x06, 0x7C); // data offset
        Big(header, 0x08, 0); // load address: from the data
        Big(header, 0x0A, 0x1000); // init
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
        ];
        return [.. header, 0x00, 0x10, .. code];
    }

    private static void Big(byte[] b, int at, int value)
    {
        b[at] = (byte)(value >> 8);
        b[at + 1] = (byte)value;
    }
}
