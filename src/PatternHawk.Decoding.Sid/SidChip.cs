// Part of PatternHawk's SID player. Copyright (c) 2026 Kjell Arne Brudvik (PatternHawk), MIT licence, for the
// adaptation; based on cRSID 1.4 by Hermit (Mihaly Horvath), whose licence asks that he is credited as the
// original author. When reusing this file, credit both: Hermit for cRSID, PatternHawk for the port and changes.
// See THIRD-PARTY-LICENSE.txt in this folder.
//
// SID chip emulation, ported from cRSID 1.4 by Hermit (Mihaly Horvath), https://csdb.dk/release/?id=248030.
// cRSID's licence asks only that he is mentioned as the original author; see THIRD-PARTY-LICENSE.txt.
//
// Who wrote what, so it stays clear:
// - Hermit (cRSID, C64/SID.c, SIDwaves.h, SIDfilter.h): the envelope generator (cRSID_emulateADSRs), the oversampled
//   waveform generator (cRSID_emulateHQwaves, HQcombinedWF), the filter (in cRSID_emulateSIDoutputStage), and every
//   table in SidTables.cs. The voices' sound comes from his work; the ported code keeps his logic and constants and
//   is marked "From cRSID" below.
// - PatternHawk (marked "PatternHawk:" below): everything else, including substantial changes to how the chip is
//   driven and mixed. Those changes are what made RSID tunes, $D418 digis and 8580 tunes sound right; each was
//   measured against reference renders (sidplayfp/reSIDfp) of a corpus of 45 hard HVSC tunes.
//
// PatternHawk's larger adaptations, and why:
// 1. Cycle-exact clocking. cRSID runs the chip once per CPU instruction and reads the registers once per output
//    sample. Here the chip is clocked by the machine's cycle counter and catches up whenever a register is written
//    or a sample is taken (CatchUp), so every write lands on the cycle it happens. Needed for RSID tunes, whose
//    timing comes from their own interrupts and cycle-counted code.
// 2. A different mixer and volume model (Waves, TakeSample, OutputStage). cRSID splits the volume register into a
//    slow part that sets the volume and a fast part played as a fourth "digi" voice, and reads the filter-mode bits
//    once per sample. That keeps 4-bit digis audible but breaks 8-bit digis (Mahoney's technique, which switches
//    volume and filter modes thousands of times a second) and smears volume changes. Here, as in the real chip,
//    the volume multiplies the whole mix at each oversampling step, including a DC offset of the mixer (large on
//    the 6581, small on the 8580: the reason $D418 digis are heard at all), and the filter's outputs are weighted by
//    how long each mode bit was on, times the volume, within the sample. Measured on the corpus (pitch-class
//    similarity to the reference, 1.0 = same notes): 8580 tunes went from about 0.45-0.70 to 0.95-0.99, an 8-bit
//    digi tune from 0.66 to 0.99, and 6581 tunes stayed at 0.94-0.98 once the DC offset was tuned (MixerDc6581).
// 3. The DC that this leaves in the output is removed by a 16 Hz high-pass in SidPlayer, the capacitor on the C64's
//    audio output. cRSID leaves a DC offset in its output.
// 4. Filter coefficients scaled to the output rate (cRSID's cutoff tables are for 44.1 kHz only).
// 5. Muting single voices; register reads (OSC3/ENV3 as cRSID, paddles, read-back of write-only registers).

namespace PatternHawk.Decoding.Sid;

internal sealed class SidChip
{
    private const int Noise = 0x80, Pulse = 0x40, Saw = 0x20, Tri = 0x10;
    private const int Test = 0x08, Ring = 0x04, Sync = 0x02, Gate = 0x01;
    private const int StateGate = 0x01, StateAttack = 0x80, StateDecaySustain = 0x40, StateHoldZeroN = 0x10;

    private static readonly short[] PrescalePeriods = [9, 32, 63, 95, 149, 220, 267, 313, 392, 977, 1954, 3126, 3907, 11720, 19532, 31251];

    private static readonly byte[] ExponentPeriods = BuildExponentPeriods();

    private readonly byte[] _regs = new byte[0x20];
    private readonly byte[] _adsrState = new byte[3];
    private readonly ushort[] _rateCounter = new ushort[3];
    private readonly byte[] _envelope = new byte[3];
    private readonly byte[] _exponentCounter = new byte[3];
    private readonly int[] _phase = new int[3];
    private readonly int[] _prevPhase = new int[3];
    private readonly uint[] _noise = new uint[3];
    private readonly uint[] _prevWave = new uint[3];
    private readonly bool[] _muted = new bool[3];
    private bool _syncRise;
    private uint _ringMsb;
    private uint _lastWave3;

    private int _prevLowPass, _prevBandPass;
    // PatternHawk: sums over the oversampling steps of the sample being built (see adaptation 2 in the file header).
    private long _nonFilteredSum; // (unfiltered voices + mixer DC) × volume
    private long _filterInputSum; // filtered voices, before the filter
    private long _highPassWeight, _bandPassWeight, _lowPassWeight; // volume × filter-mode bit
    private int _chunks;

    private readonly int _stepCycles;
    private readonly int _mixerDc;

    /// <summary>
    /// PatternHawk: the mixer's DC offset per model, in voice-output units (one voice spans ±0x8000). Multiplied by the
    /// volume it makes $D418 writes audible. Measured against sidplayfp on 300 tunes picked at random from HVSC and
    /// the SID corpus: with the 6581's at 0x14000, 4-bit digis on it play as loud as the music around them (at
    /// 0x5000 they were three to five times too quiet, and speech such as Impossible Mission's nearly gone), and
    /// tunes that mix digis with voices follow the reference more closely (Skate or Die's intro from 0.49 to 0.96
    /// in loudness correlation). The 8580's is much smaller, as on the real chips; changing it barely matters.
    /// </summary>
    internal static int MixerDc6581 = 0x14000, MixerDc8580 = 0x2000;

    /// <summary>
    /// PatternHawk: the 8580's output relative to the 6581's. cRSID gives both the same scale, which made 8580 tunes
    /// about a quarter louder than 6581 tunes next to sidplayfp (median over 300 HVSC tunes: 1.36 against 1.08,
    /// with little spread), so playing one after the other changed the loudness.
    /// </summary>
    private const int Gain8580Numerator = 4, Gain8580Denominator = 5;
    private readonly ushort[] _cutoff;
    private readonly ushort[] _resonances;
    private long _clockedTo; // machine cycle the chip has caught up to
    private int _leftover; // cycles not yet run because they are fewer than one step
    // PatternHawk: samples are finished on the chip's own clock (see CatchUp), queued until the player takes them.
    private readonly double _cyclesPerSample;
    private double _nextSampleAt; // chip cycles (since reset) at which the sample being built is finished
    private long _chipCycles; // cycles the chip has run since reset
    private readonly Queue<int> _ready = new();
    private int _lastSample;

    public SidChip(SidModel model, int sampleRate, double cpuClock, int attenuation)
    {
        Model = model;
        Attenuation = attenuation;
        // cRSID's waveforms run in steps of about a seventh of a sample (3 cycles at 44.1 kHz): his OVERSAMPLING_RATIO.
        _stepCycles = Math.Max(1, (int)(cpuClock / sampleRate / 7));
        _cyclesPerSample = cpuClock / sampleRate;
        var table = model == SidModel.Mos8580 ? SidTables.CutoffMul8580_44100Hz : SidTables.CutoffMul6581_44100Hz;
        // PatternHawk: cRSID's cutoff tables are for 44.1 kHz; the filter runs once per output sample, so for another
        // rate the coefficients are scaled by 44100 / rate.
        _cutoff = table.Select(c => (ushort)Math.Min(4095, Math.Round(c * 44100.0 / sampleRate))).ToArray();
        _resonances = model == SidModel.Mos8580 ? SidTables.Resonances8580 : SidTables.Resonances6581;
        _mixerDc = model == SidModel.Mos8580 ? MixerDc8580 : MixerDc6581;
        Reset();
    }

    public SidModel Model { get; }

    /// <summary>Divides the output so several SIDs together do not clip.</summary>
    public int Attenuation { get; set; }

    /// <summary>The machine's cycle counter, read when the chip catches up.</summary>
    public Func<long>? Now { get; set; }

    /// <summary>The last output, before attenuation (for level meters).</summary>
    public int Level { get; private set; }

    public void Reset()
    {
        Array.Clear(_regs);
        for (var v = 0; v < 3; v++)
        {
            _adsrState[v] = 0;
            _rateCounter[v] = 0;
            _envelope[v] = 0;
            _exponentCounter[v] = 0;
            _phase[v] = _prevPhase[v] = 0;
            _noise[v] = 0x7FFFFF;
            _prevWave[v] = 0;
        }
        _syncRise = false;
        _ringMsb = 0;
        _prevLowPass = _prevBandPass = 0;
        _nonFilteredSum = _filterInputSum = 0;
        _highPassWeight = _bandPassWeight = _lowPassWeight = 0;
        _chunks = 0;
        _leftover = 0;
        _chipCycles = 0;
        _nextSampleAt = _cyclesPerSample;
        _ready.Clear();
        _lastSample = 0;
        _clockedTo = Now?.Invoke() ?? 0;
    }

    public void SetMuted(int voice, bool muted)
    {
        if (voice is >= 0 and < 3) _muted[voice] = muted;
    }

    public bool IsMuted(int voice) => voice is >= 0 and < 3 && _muted[voice];

    /// <summary>A voice's envelope, 0..1.</summary>
    public float VoiceLevel(int voice) => _envelope[voice] / 255f;

    // PatternHawk: nothing can be heard: the volume is 0 or every envelope has died away.
    public bool IsSilent => (_regs[0x18] & 0x0F) == 0 || (_envelope[0] | _envelope[1] | _envelope[2]) == 0;

    // PatternHawk: register access. The chip first catches up, so a write takes effect on the cycle it happens.
    public void Write(int reg, byte value)
    {
        CatchUp();
        _regs[reg & 0x1F] = value;
    }

    public byte Read(int reg)
    {
        reg &= 0x1F;
        if (reg is 0x1B or 0x1C) CatchUp();
        return reg switch
        {
            0x19 or 0x1A => 0xFF, // paddles: nothing connected
            0x1B => (byte)(_lastWave3 >> 8), // OSC3
            0x1C => _envelope[2], // ENV3
            _ => _regs[reg], // write-only registers read back what was last written (as on a fading data bus)
        };
    }

    /// <summary>
    /// PatternHawk: runs the chip up to the machine's current cycle, in steps of <see cref="_stepCycles"/> (cRSID's
    /// oversampling step), each running cRSID's envelope and waveform code for that many cycles. Whenever the chip's
    /// own clock passes a sample boundary the sample is finished and queued. The samples therefore follow the chip's
    /// clock, not the CPU's progress: the CPU can stand still for up to 43 cycles in a bad line, or overshoot the
    /// player's target by an instruction, and no sample is lost or stretched (an earlier version took samples at the
    /// player's targets and lost one in every bad line, a click 50 times a second).
    /// </summary>
    public void CatchUp()
    {
        var now = Now?.Invoke() ?? _clockedTo;
        var cycles = (int)Math.Min(int.MaxValue, now - _clockedTo) + _leftover;
        _clockedTo = now;
        while (cycles >= _stepCycles)
        {
            Envelopes(_stepCycles);
            Waves(_stepCycles);
            cycles -= _stepCycles;
            _chipCycles += _stepCycles;
            if (_chipCycles >= _nextSampleAt)
            {
                _nextSampleAt += _cyclesPerSample;
                _ready.Enqueue(FinishSample());
            }
        }
        _leftover = cycles;
    }

    /// <summary>
    /// The next output sample, once the chip has caught up with the machine. Should the player ask before the chip's
    /// clock has finished one, the last is repeated.
    /// </summary>
    public int TakeSample()
    {
        CatchUp();
        if (_ready.TryDequeue(out var sample)) _lastSample = sample;
        return _lastSample;
    }

    /// <summary>
    /// The sample just built. The waveforms are averaged over it, as cRSID's HQ mode does.
    /// PatternHawk (adaptation 2): so are the volume and the filter-mode bits, each step's mix having been multiplied
    /// by the volume of that step, so fast $D418 writes are heard as they happen instead of only the value at the
    /// sample point.
    /// </summary>
    private int FinishSample()
    {
        var n = Math.Max(1, _chunks);
        var nonFiltered = (int)(_nonFilteredSum / n);
        var filterInput = (int)(_filterInputSum / n);
        var highPass = (int)(_highPassWeight / n);
        var bandPass = (int)(_bandPassWeight / n);
        var lowPass = (int)(_lowPassWeight / n);
        _nonFilteredSum = _filterInputSum = 0;
        _highPassWeight = _bandPassWeight = _lowPassWeight = 0;
        _chunks = 0;
        return OutputStage(nonFiltered, filterInput, highPass, bandPass, lowPass);
    }

    // ---------------- Envelopes (ADSR) ----------------

    /// <summary>From cRSID: cRSID_emulateADSRs (SID.c), unchanged apart from C# syntax.</summary>
    private void Envelopes(int cycles)
    {
        for (var v = 0; v < 3; v++)
        {
            var b = v * 7;
            var ad = _regs[b + 5];
            var sr = _regs[b + 6];
            var state = _adsrState[v];
            var prevGate = state & StateGate;
            if (prevGate != (_regs[b + 4] & Gate))
            {
                state = prevGate != 0
                    ? (byte)(state & ~(StateGate | StateAttack | StateDecaySustain))
                    : (byte)(StateGate | StateAttack | StateDecaySustain | StateHoldZeroN);
            }

            int period = (state & StateAttack) != 0 ? PrescalePeriods[ad >> 4]
                : (state & StateDecaySustain) != 0 ? PrescalePeriods[ad & 0x0F]
                : PrescalePeriods[sr & 0x0F];

            int rate = _rateCounter[v] + cycles;
            if (rate >= 0x8000) rate -= 0x8000; // wraps around: the ADSR delay bug
            if (period <= rate && rate < period + cycles)
            {
                rate -= period;
                if ((state & StateAttack) != 0 || ++_exponentCounter[v] == ExponentPeriods[_envelope[v]])
                {
                    _exponentCounter[v] = 0;
                    if ((state & StateHoldZeroN) != 0)
                    {
                        if ((state & StateAttack) != 0)
                        {
                            _envelope[v]++;
                            if (_envelope[v] == 0xFF) state = (byte)(state & ~StateAttack);
                        }
                        else if ((state & StateDecaySustain) == 0 || _envelope[v] != (sr & 0xF0) + (sr >> 4))
                        {
                            _envelope[v]--;
                            if (_envelope[v] == 0) state = (byte)(state & ~StateHoldZeroN);
                        }
                    }
                }
            }
            _rateCounter[v] = (ushort)rate;
            _adsrState[v] = state;
        }
    }

    // ---------------- Waveforms (cRSID's high-quality, oversampled path) ----------------

    /// <summary>
    /// From cRSID: cRSID_emulateHQwaves (SID.c). PatternHawk changes: muted voices are skipped at the mix (their
    /// oscillators still run, for sync and ring modulation), and the step's sums go to the sample's accumulators.
    /// </summary>
    private void Waves(int cycles)
    {
        var filterSwitch = _regs[0x17];
        var volumeBand = _regs[0x18];
        long filterInput = 0, nonFiltered = 0;
        uint wave = 0;

        for (var v = 0; v < 3; v++)
        {
            var b = v * 7;
            var wf = _regs[b + 4];
            var test = (wf & Test) != 0;
            var step = ((_regs[b + 1] << 8) + _regs[b]) * cycles;

            ref var phase = ref _phase[v];
            if (test || ((wf & Sync) != 0 && _syncRise))
            {
                phase = 0;
            }
            else
            {
                phase += step;
                if (phase >= 0x1000000) phase -= 0x1000000;
            }
            phase &= 0xFFFFFF;
            var msb = (uint)phase & 0x800000;
            _syncRise = msb > ((uint)_prevPhase[v] & 0x800000);

            if ((wf & Noise) != 0)
            {
                var lfsr = _noise[v];
                if ((phase & 0x100000) != (_prevPhase[v] & 0x100000))
                {
                    var feedback = ((lfsr & 0x400000) ^ ((lfsr & 0x20000) << 5)) != 0 ? 1u : 0u;
                    lfsr = ((lfsr << 1) | feedback | (test ? 1u : 0u)) & 0x7FFFFF;
                    _noise[v] = lfsr;
                }
                // Noise mixed with another waveform: cRSID simply outputs zero.
                wave = (wf & 0x70) != 0 ? 0
                    : ((lfsr & 0x100000) >> 5) | ((lfsr & 0x40000) >> 4) | ((lfsr & 0x4000) >> 1) | ((lfsr & 0x800) << 1)
                      | ((lfsr & 0x200) << 2) | ((lfsr & 0x20) << 5) | ((lfsr & 0x04) << 7) | ((lfsr & 0x01) << 8);
            }
            else if ((wf & Pulse) != 0)
            {
                var pw = (uint)((((_regs[b + 3] & 0xF) << 8) + _regs[b + 2]) << 4);
                var osc = (uint)phase >> 8;
                wave = osc >= pw || test ? 0xFFFFu : 0;
                if ((wf & 0xF0) != Pulse && wave != 0)
                {
                    if ((wf & Tri) != 0)
                    {
                        if ((wf & Saw) != 0)
                        {
                            wave = Combined(SidTables.PulseSawTriangle, osc);
                        }
                        else
                        {
                            var t = (uint)phase ^ ((wf & Ring) != 0 ? _ringMsb : 0);
                            wave = Combined(SidTables.PulseTriangle, t >> 8);
                        }
                    }
                    else if ((wf & Saw) != 0)
                    {
                        wave = Combined(SidTables.PulseSawtooth, osc);
                    }
                }
            }
            else if ((wf & Saw) != 0)
            {
                wave = (uint)phase >> 8;
                if ((wf & Tri) != 0) wave = Combined(SidTables.SawTriangle, wave);
            }
            else if ((wf & Tri) != 0)
            {
                var t = (uint)phase ^ ((wf & Ring) != 0 ? _ringMsb : 0);
                wave = (t ^ ((t & 0x800000) != 0 ? 0xFFFFFFu : 0)) >> 7;
            }

            wave &= 0xFFFF;
            // Waveform 0: the DAC keeps its last value (SounDemon-style digis rely on it).
            if ((wf & 0xF0) != 0) _prevWave[v] = wave;
            else wave = _prevWave[v];
            _prevPhase[v] = phase;
            _ringMsb = msb;

            if (_muted[v]) continue; // PatternHawk: muting
            var envelope = Model == SidModel.Mos8580 ? _envelope[v] : SidTables.ADSR_DAC_6581[_envelope[v]];
            var output = (((int)wave - 0x8000) * envelope) >> 8;
            if ((filterSwitch & (1 << v)) != 0) filterInput += output;
            else if (v != 2 || (volumeBand & 0x80) == 0) nonFiltered += output;
        }
        _lastWave3 = wave;

        // PatternHawk (adaptation 2, replacing cRSID's per-sample volume): accumulate this step for the sample being
        // built. The volume multiplies what is mixed at this moment, together with the mixer's DC offset (which is
        // what makes $D418 digis audible on a real SID), and the filter-mode bits are weighted by it (as volume
        // << 12, so OutputStage can scale the filter outputs and shift back), so 8-bit digis that switch volume and
        // filter modes many times per sample come through.
        var volume = volumeBand & 0xF;
        _filterInputSum += filterInput;
        _nonFilteredSum += (nonFiltered + _mixerDc) * volume;
        if ((volumeBand & 0x40) != 0) _highPassWeight += volume << 12;
        if ((volumeBand & 0x20) != 0) _bandPassWeight += volume << 12;
        if ((volumeBand & 0x10) != 0) _lowPassWeight += volume << 12;
        _chunks++;
    }

    /// <summary>From cRSID: HQcombinedWF (SID.c).</summary>
    private uint Combined(byte[] table, uint osc)
    {
        if (Model == SidModel.Mos6581 && !ReferenceEquals(table, SidTables.PulseTriangle)) osc &= 0x7FFF;
        return (uint)table[osc >> 4] << 8;
    }

    // ---------------- Filter and output ----------------

    /// <summary>
    /// The filter and the output. The filter itself is from cRSID (cRSID_emulateSIDoutputStage): the same 6581 cutoff
    /// bending, resonance and state-variable loop, run once per output sample.
    /// PatternHawk changes (adaptations 2 and 4 in the file header):
    /// - the cutoff table is scaled to the output rate;
    /// - the filter's three outputs are weighted by the averaged volume × mode-bit sums from <see cref="Waves"/>
    ///   instead of the mode bits and volume read once at the sample point;
    /// - cRSID's $D418 handling (an AC/DC split of the volume register: the fast part played as a fourth "digi"
    ///   voice, the slow part used as the volume) is replaced: the unfiltered voices arrive already multiplied by
    ///   the volume of each step, with the mixer's DC offset, and SidPlayer's output capacitor removes the DC.
    /// The scaling of the result (divided by 4 × 15 plus the attenuation) is cRSID's, so levels stay comparable.
    /// </summary>
    private int OutputStage(int nonFiltered, int filterInput, int highPass, int bandPass, int lowPass)
    {
        const int voicesPlusDigi = 4, volumeMax = 0xF;
        var filterSwitch = _regs[0x17];
        var cutoff = (_regs[0x16] << 3) + (_regs[0x15] & 7);
        int resonance;
        if (Model == SidModel.Mos8580)
        {
            cutoff = _cutoff[cutoff];
            resonance = _resonances[filterSwitch >> 4];
        }
        else
        {
            // 6581: the filter input bends the cutoff (its MOSFET resistors), the source of its distortion.
            cutoff += (filterInput * 105) >> 16;
            cutoff = _cutoff[Math.Clamp(cutoff, 0, 0x7FF)];
            resonance = _resonances[filterSwitch >> 4];
        }

        // From cRSID: the filter. PatternHawk: its outputs are weighted by the averaged volume × mode bits.
        long filterOutput = 0;
        var tmp = filterInput + ((_prevBandPass * resonance) >> 12) + _prevLowPass;
        filterOutput -= (long)tmp * highPass;
        tmp = _prevBandPass - ((tmp * cutoff) >> 12);
        _prevBandPass = tmp;
        filterOutput -= (long)tmp * bandPass;
        tmp = _prevLowPass + ((tmp * cutoff) >> 12);
        _prevLowPass = tmp;
        filterOutput += (long)tmp * lowPass;

        // PatternHawk: nonFiltered already carries the volume and the mixer DC (see Waves); the filter outputs carry
        // the volume weights << 12, shifted back here.
        var output = (int)(nonFiltered + (filterOutput >> 12));
        Level = output;
        if (Model == SidModel.Mos8580) output = (int)((long)output * Gain8580Numerator / Gain8580Denominator);
        return output / (voicesPlusDigi * volumeMax + Attenuation);
    }

    /// <summary>From cRSID: ADSRexponentPeriods (SID.c), built from its runs instead of listed (checked equal).</summary>
    private static byte[] BuildExponentPeriods()
    {
        var table = new byte[256];
        for (var i = 0; i < 256; i++)
            table[i] = i == 0 ? (byte)1 : i < 7 ? (byte)30 : i < 15 ? (byte)16 : i < 27 ? (byte)8 : i < 55 ? (byte)4 : i < 94 ? (byte)2 : (byte)1;
        return table;
    }
}
