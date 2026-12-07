using System.Text;

namespace PatternHawk.Tests.TestData;

/// <summary>Builds small, valid 4-channel ProTracker (M.K.) modules for tests.</summary>
public sealed class ModBuilder
{
    private readonly string _title;
    private readonly List<(string Name, sbyte[] Data, bool Loop)> _samples = [];
    private readonly List<byte[]> _patterns = [];
    private readonly List<int> _orders = [];

    public ModBuilder(string title = "test song") => _title = title;

    /// <summary>A 64-byte looping square wave.</summary>
    public ModBuilder AddSquareSample(string name = "square")
    {
        var data = new sbyte[64];
        for (var i = 0; i < data.Length; i++) data[i] = (sbyte)(i < 32 ? 100 : -100);
        _samples.Add((name, data, true));
        return this;
    }

    /// <summary>Adds a pattern; <paramref name="notes"/> are (row, channel, period, sample).</summary>
    public ModBuilder AddPattern(params (int Row, int Channel, int Period, int Sample)[] notes) =>
        AddPatternWithEffects(notes.Select(n => (n.Row, n.Channel, n.Period, n.Sample, 0, 0)).ToArray());

    /// <summary>Adds a pattern; <paramref name="notes"/> are (row, channel, period, sample, effect, parameter).</summary>
    public ModBuilder AddPatternWithEffects(params (int Row, int Channel, int Period, int Sample, int Effect, int Param)[] notes)
    {
        var p = new byte[64 * 4 * 4];
        foreach (var (row, ch, period, sample, effect, param) in notes)
        {
            var o = (row * 4 + ch) * 4;
            p[o] = (byte)((sample & 0xF0) | ((period >> 8) & 0x0F));
            p[o + 1] = (byte)(period & 0xFF);
            p[o + 2] = (byte)(((sample & 0x0F) << 4) | (effect & 0x0F));
            p[o + 3] = (byte)param;
        }
        _patterns.Add(p);
        return this;
    }

    public ModBuilder Orders(params int[] orders)
    {
        _orders.AddRange(orders);
        return this;
    }

    public byte[] Build()
    {
        using var ms = new MemoryStream();
        Write(ms, _title, 20);
        for (var i = 0; i < 31; i++)
        {
            if (i < _samples.Count)
            {
                var (name, data, loop) = _samples[i];
                Write(ms, name, 22);
                WriteWordBe(ms, data.Length / 2);
                ms.WriteByte(0);   // finetune
                ms.WriteByte(64);  // volume
                WriteWordBe(ms, 0);
                WriteWordBe(ms, loop ? data.Length / 2 : 1);
            }
            else
            {
                ms.Write(new byte[22]);
                WriteWordBe(ms, 0);
                ms.WriteByte(0);
                ms.WriteByte(0);
                WriteWordBe(ms, 0);
                WriteWordBe(ms, 1);
            }
        }
        var orders = _orders.Count > 0 ? _orders : Enumerable.Range(0, _patterns.Count).ToList();
        ms.WriteByte((byte)orders.Count);
        ms.WriteByte(127);
        var table = new byte[128];
        for (var i = 0; i < orders.Count; i++) table[i] = (byte)orders[i];
        ms.Write(table);
        ms.Write("M.K."u8);
        foreach (var p in _patterns) ms.Write(p);
        foreach (var (_, data, _) in _samples)
            foreach (var s in data) ms.WriteByte((byte)s);
        return ms.ToArray();
    }

    /// <summary>One pattern, a note on every channel at row 0 and a second note on row 32.</summary>
    public static byte[] Simple(string title = "test song") =>
        new ModBuilder(title)
            .AddSquareSample()
            .AddPattern((0, 0, 428, 1), (0, 1, 340, 1), (0, 2, 286, 1), (0, 3, 214, 1), (32, 0, 381, 1))
            .Build();

    private static void Write(Stream s, string text, int length)
    {
        var bytes = new byte[length];
        Encoding.ASCII.GetBytes(text, 0, Math.Min(text.Length, length), bytes, 0);
        s.Write(bytes);
    }

    private static void WriteWordBe(Stream s, int value)
    {
        s.WriteByte((byte)(value >> 8));
        s.WriteByte((byte)value);
    }
}
