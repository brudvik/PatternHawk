using System.Text;

namespace PatternHawk.Tests.TestData;

/// <summary>Builds small NSF files: every track plays a square wave on the NES's first pulse channel.</summary>
public static class NsfBuilder
{
    public static byte[] Tones(int tracks, string game = "Test Game")
    {
        var header = new byte[0x80];
        "NESM\x1A"u8.CopyTo(header);
        header[0x05] = 1; // version
        header[0x06] = (byte)tracks;
        header[0x07] = 1; // first track
        Word(header, 0x08, 0x8000); // load
        Word(header, 0x0A, 0x8000); // init
        Word(header, 0x0C, 0x8014); // play
        Encoding.ASCII.GetBytes(game).AsSpan(0, Math.Min(31, game.Length)).CopyTo(header.AsSpan(0x0E));
        Encoding.ASCII.GetBytes("PatternHawk").CopyTo(header.AsSpan(0x2E));
        Word(header, 0x6E, 16639); // NTSC play rate in µs
        Word(header, 0x78, 19997); // PAL
        byte[] code =
        [
            0xA9, 0x01, 0x8D, 0x15, 0x40, // LDA #1   STA $4015  pulse 1 on
            0xA9, 0xBF, 0x8D, 0x00, 0x40, // LDA #$BF STA $4000  duty 50%, constant volume 15
            0xA9, 0xFD, 0x8D, 0x02, 0x40, // LDA #$FD STA $4002  period low
            0xA9, 0x00, 0x8D, 0x03, 0x40, // LDA #0   STA $4003  period high (about 440 Hz)
            0x60, // RTS (init ends here; play is the RTS too)
        ];
        return [.. header, .. code];
    }

    private static void Word(byte[] b, int at, int value)
    {
        b[at] = (byte)value;
        b[at + 1] = (byte)(value >> 8);
    }
}
