using System.Buffers.Binary;
using System.Security.Cryptography;
using PatternHawk.Application.Export;

namespace PatternHawk.Tests.Application;

public sealed class AudioFileWriterTests
{
    /// <summary>Test signals that push an encoder: silence, a sine, full-scale noise, the extremes, odd lengths.</summary>
    public static IEnumerable<(string Name, short[] Samples)> Signals()
    {
        var random = new Random(7);
        short[] Make(int frames, Func<int, int, int> f)
        {
            var s = new short[frames * 2];
            for (var i = 0; i < frames; i++)
            {
                s[i * 2] = (short)Math.Clamp(f(i, 0), short.MinValue, short.MaxValue);
                s[i * 2 + 1] = (short)Math.Clamp(f(i, 1), short.MinValue, short.MaxValue);
            }
            return s;
        }
        yield return ("silence", Make(10000, (_, _) => 0));
        yield return ("sine", Make(44100, (i, c) => (int)(20000 * Math.Sin(i * (c == 0 ? 0.05 : 0.031)))));
        yield return ("noise", Make(9000, (_, _) => random.Next(short.MinValue, short.MaxValue + 1)));
        yield return ("extremes", Make(8193, (i, c) => (i / 3 + c) % 2 == 0 ? short.MinValue : short.MaxValue));
        yield return ("mono-ish", Make(5000, (i, c) => (int)(12000 * Math.Sin(i * 0.01)) + c));
        yield return ("tiny", Make(7, (i, c) => i * 1000 - c * 3000));
        // Over 128 blocks, so frame numbers take more than one byte.
        yield return ("long", Make(600_000, (i, c) => (int)(9000 * Math.Sin(i * 0.002 * (c + 1))) + random.Next(-200, 200)));
    }

    private static byte[] Encode(Func<Stream, IAudioFileWriter> create, short[] samples)
    {
        var ms = new MemoryStream();
        using (var w = create(new NonClosing(ms)))
        {
            // In uneven pieces, as the renderer hands them over.
            for (var at = 0; at < samples.Length;)
            {
                var n = Math.Min(samples.Length - at, 2 * (777 + at % 300));
                w.Write(samples.AsSpan(at, n));
                at += n;
            }
            w.Complete();
        }
        return ms.ToArray();
    }

    [Fact]
    public void Wav_holds_the_samples_after_a_correct_header()
    {
        var (_, samples) = Signals().First(s => s.Name == "sine");
        var wav = Encode(s => new WavWriter(s, 44100), samples);
        Assert.Equal("RIFF", System.Text.Encoding.ASCII.GetString(wav, 0, 4));
        Assert.Equal((uint)(wav.Length - 8), BinaryPrimitives.ReadUInt32LittleEndian(wav.AsSpan(4)));
        Assert.Equal((uint)(samples.Length * 2), BinaryPrimitives.ReadUInt32LittleEndian(wav.AsSpan(40)));
        Assert.Equal(samples[123], BinaryPrimitives.ReadInt16LittleEndian(wav.AsSpan(44 + 123 * 2)));
    }

    [Fact]
    public void Flac_streaminfo_counts_the_samples_and_signs_them_with_md5()
    {
        foreach (var (name, samples) in Signals())
        {
            var flac = Encode(s => new FlacWriter(s, 44100), samples);
            Assert.Equal("fLaC", System.Text.Encoding.ASCII.GetString(flac, 0, 4));
            var info = flac.AsSpan(8, 34);
            var rate = (info[10] << 12) | (info[11] << 4) | (info[12] >> 4);
            var total = ((long)(info[13] & 0x0F) << 32) | BinaryPrimitives.ReadUInt32BigEndian(info[14..]);
            Assert.Equal(44100, rate);
            Assert.Equal(samples.Length / 2, total);

            var pcm = new byte[samples.Length * 2];
            for (var i = 0; i < samples.Length; i++) BinaryPrimitives.WriteInt16LittleEndian(pcm.AsSpan(i * 2), samples[i]);
            Assert.True(MD5.HashData(pcm).AsSpan().SequenceEqual(info[18..34]), name);
            Assert.Equal(0xFF, flac[42]); // the first frame starts right after STREAMINFO
            Assert.Equal(0xF8, flac[43]);
        }
    }

    [Fact]
    public void Flac_is_smaller_than_wav_for_music_like_signals()
    {
        var (_, samples) = Signals().First(s => s.Name == "sine");
        var flac = Encode(s => new FlacWriter(s, 44100), samples);
        Assert.True(flac.Length < samples.Length * 2 / 3, $"{flac.Length} bytes");
    }

    /// <summary>
    /// Developer check: writes the test signals as FLAC and WAV so an independent decoder can compare them.
    /// Runs when PATTERNHAWK_EXPORT_AUDIO names a folder.
    /// </summary>
    [Fact]
    public void Export_signals_for_an_outside_decoder()
    {
        var dir = Environment.GetEnvironmentVariable("PATTERNHAWK_EXPORT_AUDIO");
        if (string.IsNullOrWhiteSpace(dir)) return;
        Directory.CreateDirectory(dir);
        foreach (var (name, samples) in Signals())
        {
            File.WriteAllBytes(Path.Combine(dir, name + ".flac"), Encode(s => new FlacWriter(s, 44100), samples));
            File.WriteAllBytes(Path.Combine(dir, name + ".wav"), Encode(s => new WavWriter(s, 44100), samples));
        }
    }

    private sealed class NonClosing(Stream inner) : Stream
    {
        public override bool CanRead => inner.CanRead;
        public override bool CanSeek => inner.CanSeek;
        public override bool CanWrite => inner.CanWrite;
        public override long Length => inner.Length;
        public override long Position { get => inner.Position; set => inner.Position = value; }
        public override void Flush() => inner.Flush();
        public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, count);
        public override long Seek(long offset, SeekOrigin origin) => inner.Seek(offset, origin);
        public override void SetLength(long value) => inner.SetLength(value);
        public override void Write(byte[] buffer, int offset, int count) => inner.Write(buffer, offset, count);
        public override void Write(ReadOnlySpan<byte> buffer) => inner.Write(buffer);
    }
}
