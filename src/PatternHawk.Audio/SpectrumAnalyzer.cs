namespace PatternHawk.Audio;

/// <summary>Turns a block of samples into log-spaced band levels (0..1) for the spectrum display.</summary>
public sealed class SpectrumAnalyzer
{
    private readonly int _size;
    private readonly float[] _window;
    private readonly float[] _re;
    private readonly float[] _im;
    private readonly float[] _smoothed;

    public SpectrumAnalyzer(int size = 2048, int bands = 32)
    {
        if (size < 64 || (size & (size - 1)) != 0) throw new ArgumentException("Size must be a power of two ≥ 64.", nameof(size));
        _size = size;
        _window = new float[size];
        for (var i = 0; i < size; i++) _window[i] = 0.5f - 0.5f * MathF.Cos(2 * MathF.PI * i / (size - 1));
        _re = new float[size];
        _im = new float[size];
        _smoothed = new float[bands];
    }

    public int Size => _size;

    public int Bands => _smoothed.Length;

    /// <summary>Analyzes the last <see cref="Size"/> samples and returns smoothed band levels.</summary>
    public ReadOnlySpan<float> Analyze(ReadOnlySpan<float> samples, int sampleRate, float decay = 0.82f)
    {
        var n = Math.Min(samples.Length, _size);
        Array.Clear(_re);
        Array.Clear(_im);
        var offset = samples.Length - n;
        for (var i = 0; i < n; i++) _re[i] = samples[offset + i] * _window[i];
        Fft(_re, _im);

        const float minHz = 40f;
        var maxHz = Math.Min(16000f, sampleRate / 2f);
        var bands = _smoothed.Length;
        for (var b = 0; b < bands; b++)
        {
            var lo = minHz * MathF.Pow(maxHz / minHz, (float)b / bands);
            var hi = minHz * MathF.Pow(maxHz / minHz, (float)(b + 1) / bands);
            var i0 = Math.Max(1, (int)(lo * _size / sampleRate));
            var i1 = Math.Max(i0 + 1, (int)(hi * _size / sampleRate));
            var peak = 0f;
            for (var i = i0; i < i1 && i < _size / 2; i++)
                peak = Math.Max(peak, _re[i] * _re[i] + _im[i] * _im[i]);
            var db = 10f * MathF.Log10(peak / (_size * 0.25f) + 1e-12f);
            var level = Math.Clamp((db + 60f) / 60f, 0f, 1f);
            _smoothed[b] = Math.Max(level, _smoothed[b] * decay);
        }
        return _smoothed;
    }

    /// <summary>
    /// Lets the levels fall as if the sound had stopped, without analyzing anything: for while nothing plays.
    /// Levels that are almost gone become zero, so <see cref="IsQuiet"/> turns true.
    /// </summary>
    public ReadOnlySpan<float> Fade(float decay = 0.6f)
    {
        for (var b = 0; b < _smoothed.Length; b++)
        {
            var level = _smoothed[b] * decay;
            _smoothed[b] = level < 0.001f ? 0 : level;
        }
        return _smoothed;
    }

    /// <summary>Whether every band is at zero.</summary>
    public bool IsQuiet => !_smoothed.AsSpan().ContainsAnyExcept(0f);

    private static void Fft(float[] re, float[] im)
    {
        var n = re.Length;
        for (int i = 1, j = 0; i < n; i++)
        {
            var bit = n >> 1;
            for (; (j & bit) != 0; bit >>= 1) j ^= bit;
            j ^= bit;
            if (i < j)
            {
                (re[i], re[j]) = (re[j], re[i]);
                (im[i], im[j]) = (im[j], im[i]);
            }
        }
        for (var len = 2; len <= n; len <<= 1)
        {
            var ang = -2 * MathF.PI / len;
            float wr = MathF.Cos(ang), wi = MathF.Sin(ang);
            for (var i = 0; i < n; i += len)
            {
                float cr = 1, ci = 0;
                for (var k = 0; k < len / 2; k++)
                {
                    var a = i + k;
                    var b = a + len / 2;
                    var tr = re[b] * cr - im[b] * ci;
                    var ti = re[b] * ci + im[b] * cr;
                    re[b] = re[a] - tr;
                    im[b] = im[a] - ti;
                    re[a] += tr;
                    im[a] += ti;
                    var ncr = cr * wr - ci * wi;
                    ci = cr * wi + ci * wr;
                    cr = ncr;
                }
            }
        }
    }
}
