using PatternHawk.Application.Playback;

namespace PatternHawk.Audio;

/// <summary>
/// The sound settings at work on interleaved stereo: equalizer (RBJ biquads), crossfeed, then Freeverb reverb.
/// Allocation-free once made; one instance per output, called from the audio thread only.
/// </summary>
public sealed class SoundProcessor
{
    private readonly Biquad[] _eq;
    private readonly float _preGain;
    private readonly bool _crossfeed;
    private readonly float _lowPass; // one-pole coefficient, 0: off
    private float _lpL, _lpR;
    private readonly Crossfeed _cross;
    private readonly Freeverb? _reverb;

    public SoundProcessor(SoundSettings settings, int sampleRate)
    {
        Settings = settings.Normalized();
        SampleRate = sampleRate;
        var bands = Settings.BandsDb;
        var eq = new List<Biquad>();
        for (var i = 0; i < bands.Count; i++)
        {
            if (bands[i] == 0) continue;
            var kind = i == 0 ? Biquad.Kind.LowShelf : i == bands.Count - 1 ? Biquad.Kind.HighShelf : Biquad.Kind.Peak;
            eq.Add(new Biquad(kind, SoundSettings.Frequencies[i], bands[i], sampleRate));
        }
        _eq = [.. eq];
        // Boosts would clip loud modules: take back half the largest boost; the soft limit catches the rest.
        _preGain = DbToGain(-Math.Max(0, bands.DefaultIfEmpty(0).Max()) / 2);
        _crossfeed = Settings.Crossfeed;
        _lowPass = Settings.AmigaLowPass ? 1 - MathF.Exp(-2 * MathF.PI * SoundSettings.AmigaLowPassHz / sampleRate) : 0;
        _cross = new Crossfeed(sampleRate);
        _reverb = Settings.Reverb > 0 ? new Freeverb(sampleRate, Settings.Room, Settings.Reverb) : null;
    }

    public SoundSettings Settings { get; }

    public int SampleRate { get; }

    public bool IsFlat => Settings.IsFlat;

    public void Process(Span<float> interleaved)
    {
        if (IsFlat) return;
        for (var i = 0; i + 1 < interleaved.Length; i += 2)
        {
            var l = interleaved[i];
            var r = interleaved[i + 1];
            if (_eq.Length > 0)
            {
                l *= _preGain;
                r *= _preGain;
                foreach (var b in _eq) b.Process(ref l, ref r);
            }
            if (_lowPass > 0)
            {
                _lpL += _lowPass * (l - _lpL);
                _lpR += _lowPass * (r - _lpR);
                l = _lpL;
                r = _lpR;
            }
            if (_crossfeed) _cross.Process(ref l, ref r);
            _reverb?.Process(ref l, ref r);
            interleaved[i] = SoftLimit(l);
            interleaved[i + 1] = SoftLimit(r);
        }
    }

    /// <summary>Forgets the sound so far (the reverb's tail), as when another module starts from silence.</summary>
    public void Reset()
    {
        foreach (var b in _eq) b.Reset();
        _lpL = _lpR = 0;
        _cross.Reset();
        _reverb?.Reset();
    }

    internal static float DbToGain(float db) => MathF.Pow(10, db / 20);

    /// <summary>Untouched below 0.9; above, bends smoothly towards 1 instead of clipping.</summary>
    internal static float SoftLimit(float x)
    {
        const float knee = 0.9f;
        var a = MathF.Abs(x);
        if (a <= knee) return x;
        var over = (a - knee) / (1 - knee);
        var y = knee + (1 - knee) * (over / (1 + over));
        return MathF.CopySign(y, x);
    }

    /// <summary>A second-order filter from the Audio EQ Cookbook (R. Bristow-Johnson), one state per channel.</summary>
    internal sealed class Biquad
    {
        public enum Kind { LowShelf, Peak, HighShelf }

        private readonly float _b0, _b1, _b2, _a1, _a2;
        private float _l1, _l2, _r1, _r2; // transposed direct form II state

        public Biquad(Kind kind, double frequency, double gainDb, int sampleRate)
        {
            var a = Math.Pow(10, gainDb / 40);
            var w0 = 2 * Math.PI * Math.Min(frequency, sampleRate * 0.45) / sampleRate;
            var cos = Math.Cos(w0);
            var sin = Math.Sin(w0);
            double b0, b1, b2, a0, a1, a2;
            if (kind == Kind.Peak)
            {
                var alpha = sin / (2 * 1.0); // Q = 1
                b0 = 1 + alpha * a;
                b1 = -2 * cos;
                b2 = 1 - alpha * a;
                a0 = 1 + alpha / a;
                a1 = -2 * cos;
                a2 = 1 - alpha / a;
            }
            else
            {
                var alpha = sin / 2 * Math.Sqrt(2); // shelf slope S = 1
                var sq = 2 * Math.Sqrt(a) * alpha;
                var sign = kind == Kind.LowShelf ? -1 : 1;
                b0 = a * ((a + 1) + sign * (a - 1) * cos + sq);
                b1 = -2 * sign * a * ((a - 1) + sign * (a + 1) * cos);
                b2 = a * ((a + 1) + sign * (a - 1) * cos - sq);
                a0 = (a + 1) - sign * (a - 1) * cos + sq;
                a1 = 2 * sign * ((a - 1) - sign * (a + 1) * cos);
                a2 = (a + 1) - sign * (a - 1) * cos - sq;
            }
            _b0 = (float)(b0 / a0);
            _b1 = (float)(b1 / a0);
            _b2 = (float)(b2 / a0);
            _a1 = (float)(a1 / a0);
            _a2 = (float)(a2 / a0);
        }

        public void Process(ref float l, ref float r)
        {
            var yl = _b0 * l + _l1;
            _l1 = _b1 * l - _a1 * yl + _l2;
            _l2 = _b2 * l - _a2 * yl;
            var yr = _b0 * r + _r1;
            _r1 = _b1 * r - _a1 * yr + _r2;
            _r2 = _b2 * r - _a2 * yr;
            l = yl;
            r = yr;
        }

        public void Reset() => _l1 = _l2 = _r1 = _r2 = 0;
    }

    /// <summary>
    /// Each ear hears the other side too, low-passed at 700 Hz and about 0.3 ms late, as from a pair of speakers.
    /// The level is kept: what is added to each side is taken from the whole.
    /// </summary>
    internal sealed class Crossfeed
    {
        private const float Amount = 0.35f;
        private readonly float _lp;
        private readonly float[] _delayL;
        private readonly float[] _delayR;
        private int _pos;
        private float _fl, _fr;

        public Crossfeed(int sampleRate)
        {
            _lp = 1 - MathF.Exp(-2 * MathF.PI * 700f / sampleRate);
            var delay = Math.Max(1, (int)Math.Round(sampleRate * 0.0003));
            _delayL = new float[delay];
            _delayR = new float[delay];
        }

        public void Process(ref float l, ref float r)
        {
            _fl += _lp * (l - _fl);
            _fr += _lp * (r - _fr);
            var fromL = _delayL[_pos];
            var fromR = _delayR[_pos];
            _delayL[_pos] = _fl;
            _delayR[_pos] = _fr;
            _pos = (_pos + 1) % _delayL.Length;
            const float norm = 1 / (1 + Amount);
            var nl = (l + fromR * Amount) * norm;
            var nr = (r + fromL * Amount) * norm;
            l = nl;
            r = nr;
        }

        public void Reset()
        {
            Array.Clear(_delayL);
            Array.Clear(_delayR);
            _fl = _fr = 0;
        }
    }

    /// <summary>
    /// Freeverb (Jezar at Dreampoint, public domain): eight damped comb filters and four all-passes per side, the
    /// right side's slightly longer for width. Tunings are for 44.1 kHz and scaled to the output rate.
    /// </summary>
    internal sealed class Freeverb
    {
        private static readonly int[] CombTuning = [1116, 1188, 1277, 1356, 1422, 1491, 1557, 1617];
        private static readonly int[] AllpassTuning = [556, 441, 341, 225];
        private const int StereoSpread = 23;
        private const float FixedGain = 0.015f;

        private readonly Comb[] _combL, _combR;
        private readonly Allpass[] _allL, _allR;
        private readonly float _wet, _dry;

        public Freeverb(int sampleRate, float room, float mix)
        {
            var scale = sampleRate / 44100.0;
            var feedback = room * 0.28f + 0.7f;
            var damp = 0.5f - room * 0.25f; // bigger rooms keep more of the top
            _combL = CombTuning.Select(t => new Comb(Scaled(t, scale), feedback, damp)).ToArray();
            _combR = CombTuning.Select(t => new Comb(Scaled(t + StereoSpread, scale), feedback, damp)).ToArray();
            _allL = AllpassTuning.Select(t => new Allpass(Scaled(t, scale))).ToArray();
            _allR = AllpassTuning.Select(t => new Allpass(Scaled(t + StereoSpread, scale))).ToArray();
            _wet = mix * 3;
            _dry = 1 - mix * 0.5f;
        }

        private static int Scaled(int samples, double scale) => Math.Max(1, (int)(samples * scale));

        public void Process(ref float l, ref float r)
        {
            var input = (l + r) * FixedGain;
            float outL = 0, outR = 0;
            for (var i = 0; i < _combL.Length; i++)
            {
                outL += _combL[i].Process(input);
                outR += _combR[i].Process(input);
            }
            for (var i = 0; i < _allL.Length; i++)
            {
                outL = _allL[i].Process(outL);
                outR = _allR[i].Process(outR);
            }
            l = l * _dry + outL * _wet;
            r = r * _dry + outR * _wet;
        }

        public void Reset()
        {
            foreach (var c in _combL) c.Reset();
            foreach (var c in _combR) c.Reset();
            foreach (var a in _allL) a.Reset();
            foreach (var a in _allR) a.Reset();
        }

        private sealed class Comb(int size, float feedback, float damp)
        {
            private readonly float[] _buffer = new float[size];
            private int _pos;
            private float _store;

            public float Process(float input)
            {
                var output = _buffer[_pos];
                _store = output * (1 - damp) + _store * damp;
                _buffer[_pos] = input + _store * feedback;
                if (++_pos == _buffer.Length) _pos = 0;
                return output;
            }

            public void Reset()
            {
                Array.Clear(_buffer);
                _store = 0;
            }
        }

        private sealed class Allpass(int size)
        {
            private const float Feedback = 0.5f;
            private readonly float[] _buffer = new float[size];
            private int _pos;

            public float Process(float input)
            {
                var buffered = _buffer[_pos];
                _buffer[_pos] = input + buffered * Feedback;
                if (++_pos == _buffer.Length) _pos = 0;
                return buffered - input;
            }

            public void Reset() => Array.Clear(_buffer);
        }
    }
}
