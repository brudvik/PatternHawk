using System.Buffers.Binary;
using System.Security.Cryptography;

namespace PatternHawk.Application.Export;

/// <summary>Writes 16-bit stereo PCM to a file as it is rendered. <see cref="Complete"/> finishes the file.</summary>
public interface IAudioFileWriter : IDisposable
{
    /// <summary>Interleaved stereo samples (left, right, left, right ...).</summary>
    void Write(ReadOnlySpan<short> interleaved);

    void Complete();
}

/// <summary>
/// RIFF WAVE, 16-bit PCM stereo, with the tags in a LIST/INFO chunk after the samples. The sizes in the header are
/// filled in when the file is complete.
/// </summary>
public sealed class WavWriter : IAudioFileWriter
{
    private readonly Stream _stream;
    private readonly int _sampleRate;
    private readonly byte[] _info;
    private long _dataBytes;

    public WavWriter(Stream stream, int sampleRate, AudioTags? tags = null)
    {
        _stream = stream;
        _sampleRate = sampleRate;
        _info = tags?.ToWavInfo() ?? [];
        WriteHeader();
    }

    public void Write(ReadOnlySpan<short> interleaved)
    {
        Span<byte> buffer = stackalloc byte[4096];
        while (!interleaved.IsEmpty)
        {
            var n = Math.Min(interleaved.Length, buffer.Length / 2);
            for (var i = 0; i < n; i++) BinaryPrimitives.WriteInt16LittleEndian(buffer[(i * 2)..], interleaved[i]);
            _stream.Write(buffer[..(n * 2)]);
            _dataBytes += n * 2;
            interleaved = interleaved[n..];
        }
    }

    public void Complete()
    {
        _stream.Write(_info);
        _stream.Position = 0;
        WriteHeader(_info.Length);
        _stream.Seek(0, SeekOrigin.End);
        _stream.Flush();
    }

    private void WriteHeader(int infoBytes = 0)
    {
        Span<byte> h = stackalloc byte[44];
        "RIFF"u8.CopyTo(h);
        BinaryPrimitives.WriteUInt32LittleEndian(h[4..], (uint)Math.Min(uint.MaxValue, 36 + _dataBytes + infoBytes));
        "WAVEfmt "u8.CopyTo(h[8..]);
        BinaryPrimitives.WriteUInt32LittleEndian(h[16..], 16);
        BinaryPrimitives.WriteUInt16LittleEndian(h[20..], 1); // PCM
        BinaryPrimitives.WriteUInt16LittleEndian(h[22..], 2);
        BinaryPrimitives.WriteUInt32LittleEndian(h[24..], (uint)_sampleRate);
        BinaryPrimitives.WriteUInt32LittleEndian(h[28..], (uint)(_sampleRate * 4));
        BinaryPrimitives.WriteUInt16LittleEndian(h[32..], 4);
        BinaryPrimitives.WriteUInt16LittleEndian(h[34..], 16);
        "data"u8.CopyTo(h[36..]);
        BinaryPrimitives.WriteUInt32LittleEndian(h[40..], (uint)Math.Min(uint.MaxValue, _dataBytes));
        _stream.Write(h);
    }

    public void Dispose() => _stream.Dispose();
}

/// <summary>
/// A small FLAC encoder: 16-bit stereo, fixed blocks of 4096 samples, fixed linear predictors (order 0–4) with Rice
/// coded residuals in up to 64 partitions, and for each block the best of independent, left/side, side/right and
/// mid/side channels. Lossless, and about as small as <c>flac -2</c>.
/// </summary>
public sealed class FlacWriter : IAudioFileWriter
{
    private const int BlockSize = 4096;
    private const int BitsPerSample = 16;
    private const int MaxRiceParameter = 14;

    private readonly Stream _stream;
    private readonly int _sampleRate;
    private readonly int[] _left = new int[BlockSize];
    private readonly int[] _right = new int[BlockSize];
    private readonly int[] _residual = new int[BlockSize];
    private readonly IncrementalHash _md5 = IncrementalHash.CreateHash(HashAlgorithmName.MD5);
    private readonly bool _lastIsStreamInfo;
    private readonly BitWriter _bits = new();
    private int _fill;
    private long _frameNumber;
    private long _totalSamples;
    private int _minFrame = int.MaxValue;
    private int _maxFrame;

    /// <param name="tags">Written as a VORBIS_COMMENT block, and the cover as a PICTURE block.</param>
    public FlacWriter(Stream stream, int sampleRate, AudioTags? tags = null)
    {
        _stream = stream;
        _sampleRate = sampleRate;
        _lastIsStreamInfo = tags is null;
        _stream.Write("fLaC"u8);
        WriteStreamInfo(new byte[16]);
        if (tags is not null)
        {
            var picture = tags.ToFlacPicture();
            WriteMetadataBlock(4, tags.ToVorbisComment(), last: picture is null);
            if (picture is not null) WriteMetadataBlock(6, picture, last: true);
        }
    }

    private void WriteMetadataBlock(int type, byte[] body, bool last)
    {
        Span<byte> head = stackalloc byte[4];
        head[0] = (byte)((last ? 0x80 : 0) | type);
        head[1] = (byte)(body.Length >> 16);
        head[2] = (byte)(body.Length >> 8);
        head[3] = (byte)body.Length;
        _stream.Write(head);
        _stream.Write(body);
    }

    public void Write(ReadOnlySpan<short> interleaved)
    {
        Span<byte> pcm = stackalloc byte[4];
        for (var i = 0; i + 1 < interleaved.Length; i += 2)
        {
            BinaryPrimitives.WriteInt16LittleEndian(pcm, interleaved[i]);
            BinaryPrimitives.WriteInt16LittleEndian(pcm[2..], interleaved[i + 1]);
            _md5.AppendData(pcm);
            _left[_fill] = interleaved[i];
            _right[_fill] = interleaved[i + 1];
            if (++_fill == BlockSize) EncodeFrame();
        }
    }

    public void Complete()
    {
        if (_fill > 0) EncodeFrame();
        var md5 = _md5.GetHashAndReset();
        _stream.Position = 4;
        WriteStreamInfo(md5);
        _stream.Seek(0, SeekOrigin.End);
        _stream.Flush();
    }

    private void WriteStreamInfo(byte[] md5)
    {
        var b = new BitWriter();
        b.Write(_lastIsStreamInfo ? 1u : 0u, 1); // last metadata block?
        b.Write(0, 7); // STREAMINFO
        b.Write(34, 24);
        b.Write(BlockSize, 16);
        b.Write(BlockSize, 16);
        b.Write(_maxFrame == 0 ? 0 : (uint)_minFrame, 24);
        b.Write((uint)_maxFrame, 24);
        b.Write((uint)_sampleRate, 20);
        b.Write(2 - 1, 3);
        b.Write(BitsPerSample - 1, 5);
        b.Write((ulong)_totalSamples >> 32, 4);
        b.Write((uint)_totalSamples, 32);
        foreach (var x in md5) b.Write(x, 8);
        _stream.Write(b.ToArray());
    }

    private void EncodeFrame()
    {
        var n = _fill;
        var left = _left.AsSpan(0, n);
        var right = _right.AsSpan(0, n);
        var side = new int[n];
        var mid = new int[n];
        for (var i = 0; i < n; i++)
        {
            side[i] = left[i] - right[i];
            mid[i] = (left[i] + right[i]) >> 1;
        }

        // Cost of each channel on its own, then the cheapest pairing.
        var (lBits, lOrder) = BestFixed(left, BitsPerSample);
        var (rBits, rOrder) = BestFixed(right, BitsPerSample);
        var (sBits, sOrder) = BestFixed(side, BitsPerSample + 1);
        var (mBits, mOrder) = BestFixed(mid, BitsPerSample);
        var choices = new (long Bits, int Assignment)[]
        {
            (lBits + rBits, 1), // independent
            (lBits + sBits, 8), // left/side
            (sBits + rBits, 9), // side/right
            (mBits + sBits, 10), // mid/side
        };
        var assignment = choices.MinBy(c => c.Bits).Assignment;

        var b = _bits;
        b.Clear();
        b.Write(0b11111111111110, 14);
        b.Write(0, 1);
        b.Write(0, 1); // fixed block size
        b.Write(n == BlockSize ? 12u : 7u, 4); // 4096, or the size as 16 bits after the header
        b.Write(SampleRateCode(), 4);
        b.Write((uint)assignment, 4);
        b.Write(0b100, 3); // 16 bits per sample
        b.Write(0, 1);
        b.WriteUtf8Number((ulong)_frameNumber);
        if (n != BlockSize) b.Write((uint)(n - 1), 16);
        var rate = SampleRateCode();
        if (rate == 12) b.Write((uint)(_sampleRate / 1000), 8);
        b.Write(Crc8(b.Bytes), 8);

        switch (assignment)
        {
            case 1: WriteSubframe(left, BitsPerSample, lOrder); WriteSubframe(right, BitsPerSample, rOrder); break;
            case 8: WriteSubframe(left, BitsPerSample, lOrder); WriteSubframe(side, BitsPerSample + 1, sOrder); break;
            case 9: WriteSubframe(side, BitsPerSample + 1, sOrder); WriteSubframe(right, BitsPerSample, rOrder); break;
            default: WriteSubframe(mid, BitsPerSample, mOrder); WriteSubframe(side, BitsPerSample + 1, sOrder); break;
        }
        b.PadToByte();
        b.Write(Crc16(b.Bytes), 16);

        var frame = b.Bytes;
        _stream.Write(frame);
        _minFrame = Math.Min(_minFrame, frame.Length);
        _maxFrame = Math.Max(_maxFrame, frame.Length);
        _totalSamples += n;
        _frameNumber++;
        _fill = 0;
    }

    private uint SampleRateCode() => _sampleRate switch
    {
        88200 => 1, 176400 => 2, 192000 => 3, 8000 => 4, 16000 => 5, 22050 => 6, 24000 => 7,
        32000 => 8, 44100 => 9, 48000 => 10, 96000 => 11,
        _ when _sampleRate % 1000 == 0 && _sampleRate / 1000 <= 255 => 12,
        _ => 0, // taken from STREAMINFO
    };

    /// <summary>The cheapest fixed predictor for a channel, in bits; order -1 means verbatim.</summary>
    private (long Bits, int Order) BestFixed(ReadOnlySpan<int> x, int bps)
    {
        var best = (Bits: 8L + (long)x.Length * bps, Order: -1);
        for (var order = 0; order <= 4 && order < x.Length; order++)
        {
            Residual(x, order, _residual);
            var (riceBits, _, _) = BestRice(_residual.AsSpan(0, x.Length - order), x.Length, order);
            if (riceBits < 0) continue;
            var bits = 8L + (long)order * bps + 6 + riceBits;
            if (bits < best.Bits) best = (bits, order);
        }
        return best;
    }

    private void WriteSubframe(ReadOnlySpan<int> x, int bps, int order)
    {
        var b = _bits;
        if (order < 0)
        {
            b.Write(0b00000010, 8); // verbatim, no wasted bits
            foreach (var v in x) b.WriteSigned(v, bps);
            return;
        }
        b.Write((uint)(0b00010000 | (order << 1)), 8); // fixed, given order
        for (var i = 0; i < order; i++) b.WriteSigned(x[i], bps);
        Residual(x, order, _residual);
        var residual = _residual.AsSpan(0, x.Length - order);
        var (_, partitionOrder, parameters) = BestRice(residual, x.Length, order);
        b.Write(0, 2); // Rice, 4-bit parameters
        b.Write((uint)partitionOrder, 4);
        var offset = 0;
        for (var p = 0; p < parameters.Length; p++)
        {
            var count = (x.Length >> partitionOrder) - (p == 0 ? order : 0);
            var k = parameters[p];
            b.Write((uint)k, 4);
            for (var i = 0; i < count; i++) b.WriteRice(residual[offset + i], k);
            offset += count;
        }
    }

    private static void Residual(ReadOnlySpan<int> x, int order, int[] r)
    {
        for (var i = order; i < x.Length; i++)
        {
            r[i - order] = order switch
            {
                0 => x[i],
                1 => x[i] - x[i - 1],
                2 => x[i] - 2 * x[i - 1] + x[i - 2],
                3 => x[i] - 3 * x[i - 1] + 3 * x[i - 2] - x[i - 3],
                _ => x[i] - 4 * x[i - 1] + 6 * x[i - 2] - 4 * x[i - 3] + x[i - 4],
            };
        }
    }

    /// <summary>
    /// The partition order and Rice parameters that code the residual in the fewest bits (-1: none fits). Bits are
    /// estimated from each partition's sum, as libFLAC does: count × (k + 1) + sum / 2^k.
    /// </summary>
    private static (long Bits, int PartitionOrder, int[] Parameters) BestRice(ReadOnlySpan<int> residual, int blockSize, int order)
    {
        var maxOrder = 0;
        while (maxOrder < 6 && blockSize % (1 << (maxOrder + 1)) == 0 && (blockSize >> (maxOrder + 1)) > order) maxOrder++;

        // Sums and largest values for the finest partitions; coarser ones add them up.
        var parts = 1 << maxOrder;
        var sums = new long[parts];
        var maxima = new long[parts];
        var counts = new int[parts];
        var offset = 0;
        for (var p = 0; p < parts; p++)
        {
            var count = (blockSize >> maxOrder) - (p == 0 ? order : 0);
            long sum = 0, max = 0;
            foreach (var v in residual.Slice(offset, count))
            {
                var u = Zigzag(v);
                sum += u;
                if (u > max) max = u;
            }
            (sums[p], maxima[p], counts[p]) = (sum, max, count);
            offset += count;
        }

        var best = (Bits: -1L, PartitionOrder: 0, Parameters: Array.Empty<int>());
        for (var po = maxOrder; po >= 0; po--)
        {
            var n = 1 << po;
            var parameters = new int[n];
            long total = 0;
            var fits = true;
            for (var p = 0; p < n && fits; p++)
            {
                var (k, bits) = Choose(sums[p], counts[p]);
                // A quotient this long would make one value cost tens of kilobits: not worth coding this way.
                if ((maxima[p] >> k) > 1 << 16) fits = false;
                parameters[p] = k;
                total += bits;
            }
            if (fits && (best.Bits < 0 || total < best.Bits)) best = (total, po, parameters);
            if (po == 0) break;
            for (var p = 0; p < n / 2; p++)
            {
                sums[p] = sums[2 * p] + sums[2 * p + 1];
                maxima[p] = Math.Max(maxima[2 * p], maxima[2 * p + 1]);
                counts[p] = counts[2 * p] + counts[2 * p + 1];
            }
        }
        return best;
    }

    private static (int K, long Bits) Choose(long sum, int count)
    {
        var bestK = 0;
        var bestBits = long.MaxValue;
        for (var k = 0; k <= MaxRiceParameter; k++)
        {
            var bits = 4 + (long)count * (k + 1) + (sum >> k);
            if (bits < bestBits)
            {
                bestBits = bits;
                bestK = k;
            }
            else
            {
                break; // the cost falls, then rises
            }
        }
        return (bestK, bestBits);
    }

    private static long Zigzag(int v) => v >= 0 ? (long)v << 1 : ((long)-v << 1) - 1;

    private static uint Crc8(ReadOnlySpan<byte> data)
    {
        uint crc = 0;
        foreach (var x in data)
        {
            crc ^= x;
            for (var i = 0; i < 8; i++) crc = (crc & 0x80) != 0 ? ((crc << 1) ^ 0x07) & 0xFF : (crc << 1) & 0xFF;
        }
        return crc;
    }

    private static uint Crc16(ReadOnlySpan<byte> data)
    {
        uint crc = 0;
        foreach (var x in data)
        {
            crc ^= (uint)x << 8;
            for (var i = 0; i < 8; i++) crc = (crc & 0x8000) != 0 ? ((crc << 1) ^ 0x8005) & 0xFFFF : (crc << 1) & 0xFFFF;
        }
        return crc;
    }

    public void Dispose()
    {
        _md5.Dispose();
        _stream.Dispose();
    }

    /// <summary>Writes bits most significant first.</summary>
    private sealed class BitWriter
    {
        private byte[] _buffer = new byte[1 << 16];
        private int _length;
        private ulong _acc; // the bits not yet stored, right-aligned
        private int _count;

        /// <summary>Everything written so far (on a byte boundary).</summary>
        public byte[] Bytes
        {
            get
            {
                if (_count != 0) throw new InvalidOperationException("Not on a byte boundary.");
                return _buffer.AsSpan(0, _length).ToArray();
            }
        }

        public byte[] ToArray() => Bytes;

        public void Clear()
        {
            _length = 0;
            _acc = 0;
            _count = 0;
        }

        /// <summary>Writes the low <paramref name="bits"/> (up to 32) of <paramref name="value"/>.</summary>
        public void Write(ulong value, int bits)
        {
            if (bits > 32)
            {
                Write(value >> 32, bits - 32);
                bits = 32;
            }
            _acc = (_acc << bits) | (value & ((1UL << bits) - 1));
            _count += bits;
            while (_count >= 8)
            {
                _count -= 8;
                Put((byte)(_acc >> _count));
            }
            _acc &= (1UL << _count) - 1;
        }

        public void Write(uint value, int bits) => Write((ulong)value, bits);

        public void Write(int value, int bits) => Write((ulong)(uint)value, bits);

        public void WriteSigned(int value, int bits) => Write((ulong)value & ((1UL << bits) - 1), bits);

        public void WriteRice(int value, int k)
        {
            var u = (ulong)Zigzag(value);
            var q = u >> k;
            while (q >= 32)
            {
                Write(0UL, 32);
                q -= 32;
            }
            // q zeros, a one, then the k low bits, in one go when they fit.
            var bits = (int)q + 1 + k;
            if (bits <= 32) Write((1UL << k) | (u & ((1UL << k) - 1)), bits);
            else
            {
                Write(1UL, (int)q + 1);
                Write(u & ((1UL << k) - 1), k);
            }
        }

        /// <summary>The frame number as FLAC writes it: in the UTF-8 pattern, up to 36 bits.</summary>
        public void WriteUtf8Number(ulong v)
        {
            if (v < 0x80)
            {
                Write(v, 8);
                return;
            }
            var bytes = v < 0x800 ? 2 : v < 0x10000 ? 3 : v < 0x200000 ? 4 : v < 0x4000000 ? 5 : v < 0x80000000 ? 6 : 7;
            var lead = (ulong)(0xFF00 >> bytes) & 0xFF;
            Write(lead | (v >> (6 * (bytes - 1))), 8);
            for (var i = bytes - 2; i >= 0; i--) Write(0x80 | ((v >> (6 * i)) & 0x3F), 8);
        }

        public void PadToByte()
        {
            if (_count > 0) Write(0UL, 8 - _count);
        }

        private void Put(byte b)
        {
            if (_length == _buffer.Length) Array.Resize(ref _buffer, _buffer.Length * 2);
            _buffer[_length++] = b;
        }
    }
}
