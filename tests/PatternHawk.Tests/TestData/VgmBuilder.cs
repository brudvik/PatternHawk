using System.IO.Compression;
using System.Text;

namespace PatternHawk.Tests.TestData;

/// <summary>Builds small VGM files: a square wave on the SN76489, with an optional GD3 tag.</summary>
public static class VgmBuilder
{
    public const int Rate = 44100;

    /// <param name="seconds">How long the tone plays.</param>
    /// <param name="loop">Loop back to the start of the data (then the file states its loop, not its length).</param>
    public static byte[] Tone(double seconds, string? title = null, string? game = null, string? author = null, bool loop = false)
    {
        var data = new List<byte>
        {
            0x50, 0x80 | 0x0E, 0x50, 0x0F, // channel 0 tone: period 0xFE, about 440 Hz
            0x50, 0x90, // channel 0 at full volume
        };
        var samples = (int)(seconds * Rate);
        for (var left = samples; left > 0; left -= 0xFFFF)
        {
            var wait = Math.Min(left, 0xFFFF);
            data.AddRange([0x61, (byte)wait, (byte)(wait >> 8)]);
        }
        data.Add(0x66);

        var gd3 = title is null && game is null && author is null ? [] : Gd3(title ?? "", game ?? "", author ?? "");
        var header = new byte[0x40];
        var total = header.Length + data.Count + gd3.Length;
        Write(header, 0x00, BitConverter.ToInt32("Vgm "u8));
        Write(header, 0x04, total - 4);
        Write(header, 0x08, 0x150);
        Write(header, 0x0C, 3579545); // SN76489 clock
        Write(header, 0x14, gd3.Length == 0 ? 0 : header.Length + data.Count - 0x14);
        Write(header, 0x18, samples);
        Write(header, 0x1C, loop ? header.Length - 0x1C : 0);
        Write(header, 0x20, loop ? samples : 0);
        Write(header, 0x24, 60);
        header[0x28] = 0x09; // SN76489 feedback
        header[0x2A] = 16; // shift register width
        Write(header, 0x34, header.Length - 0x34);
        return [.. header, .. data, .. gd3];
    }

    public static byte[] Gzip(byte[] data)
    {
        var ms = new MemoryStream();
        using (var gz = new GZipStream(ms, CompressionLevel.Fastest, leaveOpen: true)) gz.Write(data);
        return ms.ToArray();
    }

    private static byte[] Gd3(string title, string game, string author)
    {
        // Track, game, system, author: each in English and Japanese; then date, ripper, notes.
        string[] fields = [title, "", game, "", "Sega Master System", "", author, "", "2026", "PatternHawk tests", ""];
        var body = fields.SelectMany(f => Encoding.Unicode.GetBytes(f + "\0")).ToArray();
        var gd3 = new byte[12 + body.Length];
        Write(gd3, 0, BitConverter.ToInt32("Gd3 "u8));
        Write(gd3, 4, 0x100);
        Write(gd3, 8, body.Length);
        body.CopyTo(gd3, 12);
        return gd3;
    }

    private static void Write(byte[] b, int at, int value) => BitConverter.TryWriteBytes(b.AsSpan(at), value);
}
