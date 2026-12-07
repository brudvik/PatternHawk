// Ported from HivelyTracker's hvl_replay.c (AHX and HivelyTracker module replayer).
// Copyright (c) 2006-2018, Pete Gordon. All rights reserved.
// Licensed under the BSD 3-Clause License; see THIRD-PARTY-LICENSE.txt in this project.
//
// The port keeps the C code's structure and integer semantics: fields keep their C widths
// (int8/int16/uint16/...) and every store narrows the way C does. Pointers into the waveform
// tables become (array, offset) pairs. Where the C code would read undefined memory on a broken
// file, this port reads zero (or clamps) instead of crashing.

using static PatternHawk.Decoding.Hively.HivelyTables;

namespace PatternHawk.Decoding.Hively;

internal sealed class HvlEnvelope
{
    public short AFrames, AVolume;
    public short DFrames, DVolume;
    public short SFrames;
    public short RFrames, RVolume;

    public void Clear() => AFrames = AVolume = DFrames = DVolume = SFrames = RFrames = RVolume = 0;
}

internal struct HvlPlsEntry
{
    public byte Note;
    public byte Waveform;
    public short Fixed;
    public sbyte Fx0, Fx1;
    public sbyte FxParam0, FxParam1;
}

internal sealed class HvlInstrument
{
    public string Name = "";
    public byte Volume;
    public byte WaveLength;
    public byte FilterLowerLimit;
    public byte FilterUpperLimit;
    public byte FilterSpeed;
    public byte SquareLowerLimit;
    public byte SquareUpperLimit;
    public byte SquareSpeed;
    public byte VibratoDelay;
    public byte VibratoSpeed;
    public byte VibratoDepth;
    public byte HardCutRelease;
    public byte HardCutReleaseFrames;
    public readonly HvlEnvelope Envelope = new();
    public short PlsSpeed;
    public short PlsLength;
    public HvlPlsEntry[] PlsEntries = [];
}

internal sealed class HvlPosition
{
    public readonly byte[] Track = new byte[MaxChannels];
    public readonly sbyte[] Transpose = new sbyte[MaxChannels];
}

internal struct HvlStep
{
    public byte Note;
    public byte Instrument;
    public byte Fx;
    public byte FxParam;
    public byte FxB;
    public byte FxBParam;
}

internal sealed class HvlVoice
{
    public short Track;
    public short NextTrack;
    public short Transpose;
    public short NextTranspose;
    public short OverrideTranspose;
    public int ADSRVolume;
    public readonly HvlEnvelope ADSR = new();
    public HvlInstrument? Instrument;
    public uint SamplePos;
    public uint Delta;
    public ushort InstrPeriod;
    public ushort TrackPeriod;
    public ushort VibratoPeriod;
    public ushort WaveLength;
    public short NoteMaxVolume;
    public ushort PerfSubVolume;
    public byte NewWaveform;
    public byte Waveform;
    public byte PlantPeriod;
    public byte VoiceVolume;
    public byte PlantSquare;
    public byte IgnoreSquare;
    public byte FixedNote;
    public short VolumeSlideUp;
    public short VolumeSlideDown;
    public short HardCut;
    public byte HardCutRelease;
    public short HardCutReleaseF;
    public byte PeriodSlideOn;
    public short PeriodSlideSpeed;
    public short PeriodSlidePeriod;
    public short PeriodSlideLimit;
    public short PeriodSlideWithLimit;
    public short PeriodPerfSlideSpeed;
    public short PeriodPerfSlidePeriod;
    public byte PeriodPerfSlideOn;
    public short VibratoDelay;
    public short VibratoSpeed;
    public short VibratoCurrent;
    public short VibratoDepth;
    public short SquareOn;
    public short SquareInit;
    public short SquareWait;
    public short SquareLowerLimit;
    public short SquareUpperLimit;
    public short SquarePos;
    public short SquareSign;
    public short SquareSlidingIn;
    public short SquareReverse;
    public byte FilterOn;
    public byte FilterInit;
    public short FilterWait;
    public short FilterSpeed;
    public short FilterUpperLimit;
    public short FilterLowerLimit;
    public short FilterPos;
    public short FilterSign;
    public short FilterSlidingIn;
    public short IgnoreFilter;
    public short PerfCurrent;
    public short PerfSpeed;
    public short PerfWait;
    public HvlInstrument? PerfList; // vc_PerfList points at the instrument's play list
    public sbyte[]? AudioSourceArr;
    public int AudioSourceOff;
    public byte NoteDelayOn;
    public byte NoteCutOn;
    public short NoteDelayWait;
    public short NoteCutWait;
    public short AudioPeriod;
    public short AudioVolume;
    public int WNRandom;
    public readonly sbyte[] SquareTempBuffer = new sbyte[0x80];
    public readonly sbyte[] VoiceBuffer = new sbyte[0x282 * 4];
    public byte VoiceNum;
    public byte TrackMasterVolume;
    public byte TrackOn;
    public short VoicePeriod;
    public uint Pan;
    public uint SetPan;
    public uint PanMultLeft;
    public uint PanMultRight;
    public uint RingSamplePos;
    public uint RingDelta;
    public bool RingMixSourceOn; // vc_RingMixSource != NULL (it only ever points at RingVoiceBuffer)
    public byte RingPlantPeriod;
    public short RingBasePeriod;
    public short RingAudioPeriod;
    public sbyte[]? RingAudioSourceArr;
    public int RingAudioSourceOff;
    public byte RingNewWaveform;
    public byte RingWaveform;
    public byte RingFixedPeriod;
    public readonly sbyte[] RingVoiceBuffer = new sbyte[0x282 * 4];
}

/// <summary>A loaded AHX/HVL tune plus the replayer state (struct hvl_tune and its functions).</summary>
internal sealed class HvlTune
{
    private const int TrackStride = 64;

    private static readonly byte[] Offsets = [0x00, 0x04, 0x04 + 0x08, 0x04 + 0x08 + 0x10, 0x04 + 0x08 + 0x10 + 0x20, 0x04 + 0x08 + 0x10 + 0x20 + 0x40];

    public string Name = "";
    public ushort SongNum;
    public uint Frequency;
    public double FreqF;
    public readonly sbyte[]?[] WaveformTabArr = new sbyte[]?[MaxChannels];
    public readonly int[] WaveformTabOff = new int[MaxChannels];
    public ushort Restart;
    public ushort PositionNr;
    public byte SpeedMultiplier;
    public byte TrackLength;
    public byte TrackNr;
    public byte InstrumentNr;
    public byte SubsongNr;
    public ushort PosJump;
    public uint PlayingTime;
    public short Tempo;
    public short PosNr;
    public ushort StepWaitFrames;
    public short NoteNr;
    public ushort PosJumpNote;
    public byte GetNewPosition;
    public byte PatternBreak;
    public byte SongEndReached;
    public ushort[] Subsongs = [];
    public ushort Channels;
    public HvlPosition[] Positions = [];
    // ht_Tracks[256][64], flattened; one spare track so reads one row past the end stay in range.
    public readonly HvlStep[] Tracks = new HvlStep[257 * TrackStride];
    public HvlInstrument[] Instruments = [];
    public readonly HvlVoice[] Voices = new HvlVoice[MaxChannels];
    public int DefStereo;
    public int DefPanLeft;
    public int DefPanRight;
    public int MixGain;
    public byte Version;
    public bool IsAhx;

    /// <summary>Not in the original: voices the mixer silences.</summary>
    public readonly bool[] Muted = new bool[MaxChannels];

    private HvlTune()
    {
        for (int i = 0; i < MaxChannels; i++) Voices[i] = new HvlVoice();
    }

    public ref HvlStep Step(int track, int row) => ref Tracks[Math.Clamp(track * TrackStride + row, 0, Tracks.Length - 1)];

    private HvlPosition Position(int nr) => Positions[Math.Clamp(nr, 0, Positions.Length - 1)];

    // ------------------------------------------------------------------ init

    private void ResetSomeStuff()
    {
        for (int i = 0; i < MaxChannels; i++)
        {
            var v = Voices[i];
            v.Delta = 1;
            v.OverrideTranspose = 1000;
            v.SamplePos = 0; v.Track = v.Transpose = v.NextTrack = v.NextTranspose = 0;
            v.ADSRVolume = 0; v.InstrPeriod = v.TrackPeriod = v.VibratoPeriod = 0; v.NoteMaxVolume = 0; v.PerfSubVolume = 0; v.TrackMasterVolume = 0;
            v.NewWaveform = v.Waveform = v.PlantSquare = v.PlantPeriod = v.IgnoreSquare = 0;
            v.TrackOn = v.FixedNote = 0; v.VolumeSlideUp = v.VolumeSlideDown = v.HardCut = 0; v.HardCutRelease = 0; v.HardCutReleaseF = 0;
            v.PeriodSlideSpeed = v.PeriodSlidePeriod = v.PeriodSlideLimit = 0; v.PeriodSlideOn = 0; v.PeriodSlideWithLimit = 0;
            v.PeriodPerfSlideSpeed = v.PeriodPerfSlidePeriod = 0; v.PeriodPerfSlideOn = 0; v.VibratoDelay = v.VibratoCurrent = v.VibratoDepth = v.VibratoSpeed = 0;
            v.SquareOn = v.SquareInit = v.SquareLowerLimit = v.SquareUpperLimit = v.SquarePos = v.SquareSign = v.SquareSlidingIn = v.SquareReverse = 0;
            v.FilterOn = v.FilterInit = 0; v.FilterLowerLimit = v.FilterUpperLimit = v.FilterPos = v.FilterSign = v.FilterSpeed = v.FilterSlidingIn = v.IgnoreFilter = 0;
            v.PerfCurrent = v.PerfSpeed = 0; v.WaveLength = 0; v.NoteDelayOn = v.NoteCutOn = 0;
            v.AudioPeriod = v.AudioVolume = 0; v.VoiceVolume = 0; v.VoicePeriod = 0; v.VoiceNum = 0; v.WNRandom = 0;
            v.SquareWait = v.FilterWait = v.PerfWait = v.NoteDelayWait = v.NoteCutWait = 0;
            v.PerfList = null;
            v.RingSamplePos = v.RingDelta = 0; v.RingPlantPeriod = 0; v.RingAudioPeriod = 0; v.RingNewWaveform = v.RingWaveform = v.RingFixedPeriod = 0; v.RingBasePeriod = 0;

            v.RingMixSourceOn = false;
            v.RingAudioSourceArr = null;

            Array.Clear(v.SquareTempBuffer, 0, 0x80);
            v.ADSR.Clear();
            Array.Clear(v.VoiceBuffer, 0, 0x281);
            Array.Clear(v.RingVoiceBuffer, 0, 0x281);
        }

        for (int i = 0; i < MaxChannels; i++)
        {
            var v = Voices[i];
            v.WNRandom = 0x280;
            v.VoiceNum = (byte)i;
            v.TrackMasterVolume = 0x40;
            v.TrackOn = 1;
        }
    }

    public bool InitSubsong(uint nr)
    {
        if (nr > SubsongNr)
            return false;

        SongNum = (ushort)nr;

        uint posNr = 0;
        if (nr != 0) posNr = Subsongs[nr - 1];

        PosNr = unchecked((short)posNr);
        PosJump = 0;
        PatternBreak = 0;
        NoteNr = 0;
        PosJumpNote = 0;
        Tempo = 6;
        StepWaitFrames = 0;
        GetNewPosition = 1;
        SongEndReached = 0;
        PlayingTime = 0;

        ApplyDefaultPanning();
        ResetSomeStuff();
        return true;
    }

    /// <summary>The panning part of hvl_InitSubsong.</summary>
    public void ApplyDefaultPanning()
    {
        for (int i = 0; i < MaxChannels; i += 4)
        {
            SetVoicePan(Voices[i + 0], DefPanLeft);
            SetVoicePan(Voices[i + 1], DefPanRight);
            SetVoicePan(Voices[i + 2], DefPanRight);
            SetVoicePan(Voices[i + 3], DefPanLeft);
        }
    }

    private static void SetVoicePan(HvlVoice v, int pan)
    {
        v.Pan = (uint)pan;
        v.SetPan = (uint)pan;
        v.PanMultLeft = PanningLeft[pan];
        v.PanMultRight = PanningRight[pan];
    }

    /// <summary>Sets ht_defstereo and what derives from it (for AHX also the mix gain).</summary>
    public void SetDefStereo(int defStereo)
    {
        DefStereo = Math.Clamp(defStereo, 0, 4);
        DefPanLeft = StereoPanLeft[DefStereo];
        DefPanRight = StereoPanRight[DefStereo];
        if (IsAhx)
        {
            ReadOnlySpan<int> defgain = [71, 72, 76, 85, 100];
            MixGain = (defgain[DefStereo] * 256) / 100;
        }
    }

    // ------------------------------------------------------------------ loading

    public static bool IsSupported(ReadOnlySpan<byte> buf) =>
        buf.Length >= 4 &&
        ((buf[0] == 'T' && buf[1] == 'H' && buf[2] == 'X' && buf[3] < 3) ||
         (buf[0] == 'H' && buf[1] == 'V' && buf[2] == 'L' && buf[3] < 2));

    /// <summary>hvl_ParseTune. Throws <see cref="FormatException"/> on invalid data.</summary>
    public static HvlTune Parse(ReadOnlySpan<byte> data, uint freq, int defStereo)
    {
        if (!IsSupported(data) || data.Length < 16)
            throw new FormatException("Not an AHX or HivelyTracker module.");

        // Pad so that reads a little past the end (as the C code does on short files) see zeros.
        var buf = new byte[data.Length + 1024];
        data.CopyTo(buf);
        try
        {
            return buf[0] == 'T'
                ? LoadAhx(buf, (uint)data.Length, defStereo, freq)
                : LoadHvl(buf, (uint)data.Length, freq);
        }
        catch (IndexOutOfRangeException e)
        {
            throw new FormatException("The module is truncated.", e);
        }
    }

    private static string ReadString(byte[] buf, int offset, int buflen, out int next)
    {
        if (offset >= buflen)
        {
            next = offset + 1;
            return "";
        }
        int end = offset;
        while (end < buflen && buf[end] != 0) end++;
        next = end + 1;
        int len = Math.Min(end - offset, 127);
        var chars = new char[len];
        for (int i = 0; i < len; i++) chars[i] = (char)buf[offset + i]; // Latin-1
        // C: nptr += strlen(full name)+1 even though the copy is cut at 127 chars.
        return new string(chars);
    }

    private void InitCommon(byte[] buf)
    {
        WaveformTabArr[0] = Waves; WaveformTabOff[0] = WoTriangle04;
        WaveformTabArr[1] = Waves; WaveformTabOff[1] = WoSawtooth04;
        WaveformTabArr[3] = Waves; WaveformTabOff[3] = WoWhiteNoise;
    }

    private static void Validate(HvlTune ht)
    {
        if (ht.PositionNr == 0 || ht.PositionNr > 1000 || ht.TrackLength > 64 || ht.TrackLength == 0 || ht.InstrumentNr > 64 || ht.Channels > MaxChannels)
            throw new FormatException("Invalid file.");
        if (ht.Restart >= ht.PositionNr)
            ht.Restart = (ushort)(ht.PositionNr - 1);
    }

    private static void ReadInstrumentHeader(HvlInstrument ins, byte[] buf, int b)
    {
        ins.Volume = buf[b + 0];
        ins.FilterSpeed = (byte)(((buf[b + 1] >> 3) & 0x1f) | ((buf[b + 12] >> 2) & 0x20));
        ins.WaveLength = (byte)(buf[b + 1] & 0x07);

        ins.Envelope.AFrames = buf[b + 2];
        ins.Envelope.AVolume = buf[b + 3];
        ins.Envelope.DFrames = buf[b + 4];
        ins.Envelope.DVolume = buf[b + 5];
        ins.Envelope.SFrames = buf[b + 6];
        ins.Envelope.RFrames = buf[b + 7];
        ins.Envelope.RVolume = buf[b + 8];

        ins.FilterLowerLimit = (byte)(buf[b + 12] & 0x7f);
        ins.VibratoDelay = buf[b + 13];
        ins.HardCutReleaseFrames = (byte)((buf[b + 14] >> 4) & 0x07);
        ins.HardCutRelease = (byte)((buf[b + 14] & 0x80) != 0 ? 1 : 0);
        ins.VibratoDepth = (byte)(buf[b + 14] & 0x0f);
        ins.VibratoSpeed = buf[b + 15];
        ins.SquareLowerLimit = buf[b + 16];
        ins.SquareUpperLimit = buf[b + 17];
        ins.SquareSpeed = buf[b + 18];
        ins.FilterUpperLimit = (byte)(buf[b + 19] & 0x3f);
        ins.PlsSpeed = buf[b + 20];
        ins.PlsLength = buf[b + 21];
        ins.PlsEntries = new HvlPlsEntry[ins.PlsLength];
    }

    private static HvlTune LoadAhx(byte[] buf, uint buflen, int defstereo, uint freq)
    {
        int posn = ((buf[6] & 0x0f) << 8) | buf[7];
        int insn = buf[12];
        int ssn = buf[13];
        int trkl = buf[10];
        int trkn = buf[11];

        var ht = new HvlTune { IsAhx = true };
        ht.Frequency = freq;
        ht.FreqF = freq;
        ht.InitCommon(buf);

        ht.Channels = 4;
        ht.PositionNr = (ushort)posn;
        ht.Restart = (ushort)((buf[8] << 8) | buf[9]);
        ht.SpeedMultiplier = (byte)(((buf[6] >> 5) & 3) + 1);
        ht.TrackLength = (byte)trkl;
        ht.TrackNr = (byte)trkn;
        ht.InstrumentNr = (byte)insn;
        ht.SubsongNr = (byte)ssn;
        ht.SetDefStereo(defstereo);
        // ht_Version is never set by hvl_load_ahx (uninitialised memory in C); AHX has no EF1 command, so 0.
        ht.Version = 0;

        Validate(ht);

        int nameOff = (buf[4] << 8) | buf[5];
        ht.Name = ReadString(buf, nameOff, (int)buflen, out int nptr);

        int bptr = 14;

        ht.Subsongs = new ushort[ssn];
        for (int i = 0; i < ssn; i++)
        {
            ht.Subsongs[i] = (ushort)((buf[bptr] << 8) | buf[bptr + 1]);
            if (ht.Subsongs[i] >= ht.PositionNr)
                ht.Subsongs[i] = 0;
            bptr += 2;
        }

        ht.Positions = new HvlPosition[posn];
        for (int i = 0; i < posn; i++)
        {
            var p = ht.Positions[i] = new HvlPosition();
            for (int j = 0; j < 4; j++)
            {
                p.Track[j] = buf[bptr++];
                p.Transpose[j] = unchecked((sbyte)buf[bptr++]);
            }
        }

        for (int i = 0; i <= trkn; i++)
        {
            if ((buf[6] & 0x80) == 0x80 && i == 0)
                continue; // blank track 0 (already zero)

            for (int j = 0; j < trkl; j++)
            {
                ref var s = ref ht.Tracks[i * TrackStride + j];
                s.Note = (byte)((buf[bptr] >> 2) & 0x3f);
                s.Instrument = (byte)(((buf[bptr] & 0x3) << 4) | (buf[bptr + 1] >> 4));
                s.Fx = (byte)(buf[bptr + 1] & 0xf);
                s.FxParam = buf[bptr + 2];
                s.FxB = 0;
                s.FxBParam = 0;
                bptr += 3;
            }
        }

        ht.Instruments = new HvlInstrument[insn + 1];
        ht.Instruments[0] = new HvlInstrument();
        for (int i = 1; i <= insn; i++)
        {
            var ins = ht.Instruments[i] = new HvlInstrument();
            if (nptr < buflen)
                ins.Name = ReadString(buf, nptr, (int)buflen, out nptr);

            ReadInstrumentHeader(ins, buf, bptr);
            bptr += 22;
            for (int j = 0; j < ins.PlsLength; j++)
            {
                int k = (buf[bptr] >> 5) & 7;
                if (k == 6) k = 12;
                if (k == 7) k = 15;
                int l = (buf[bptr] >> 2) & 7;
                if (l == 6) l = 12;
                if (l == 7) l = 15;
                ref var e = ref ins.PlsEntries[j];
                e.Fx1 = (sbyte)k;
                e.Fx0 = (sbyte)l;
                e.Waveform = (byte)(((buf[bptr] << 1) & 6) | (buf[bptr + 1] >> 7));
                e.Fixed = (short)((buf[bptr + 1] >> 6) & 1);
                e.Note = (byte)(buf[bptr + 1] & 0x3f);
                e.FxParam0 = unchecked((sbyte)buf[bptr + 2]);
                e.FxParam1 = unchecked((sbyte)buf[bptr + 3]);

                // 1.6: Strip "toggle filter" commands if the module is version 0 (pre-filters).
                if (buf[3] == 0 && l == 4 && (buf[bptr + 2] & 0xf0) != 0)
                    e.FxParam0 &= 0x0f;
                if (buf[3] == 0 && k == 4 && (buf[bptr + 3] & 0xf0) != 0)
                    e.FxParam1 &= 0x0f; // 1.8

                bptr += 4;
            }
        }

        ht.InitSubsong(0);
        return ht;
    }

    private static HvlTune LoadHvl(byte[] buf, uint buflen, uint freq)
    {
        int posn = ((buf[6] & 0x0f) << 8) | buf[7];
        int insn = buf[12];
        int ssn = buf[13];
        int chnn = (buf[8] >> 2) + 4;
        int trkl = buf[10];
        int trkn = buf[11];

        var ht = new HvlTune();
        ht.Version = buf[3];
        ht.Frequency = freq;
        ht.FreqF = freq;
        ht.InitCommon(buf);

        ht.PositionNr = (ushort)posn;
        ht.Channels = (ushort)chnn;
        ht.Restart = (ushort)(((buf[8] & 3) << 8) | buf[9]);
        ht.SpeedMultiplier = (byte)(((buf[6] >> 5) & 3) + 1);
        ht.TrackLength = buf[10];
        ht.TrackNr = buf[11];
        ht.InstrumentNr = (byte)insn;
        ht.SubsongNr = (byte)ssn;
        ht.MixGain = (buf[14] << 8) / 100;
        ht.SetDefStereo(buf[15]);

        Validate(ht);

        int nameOff = (buf[4] << 8) | buf[5];
        ht.Name = ReadString(buf, nameOff, (int)buflen, out int nptr);

        int bptr = 16;

        ht.Subsongs = new ushort[ssn];
        for (int i = 0; i < ssn; i++)
        {
            ht.Subsongs[i] = (ushort)((buf[bptr] << 8) | buf[bptr + 1]);
            bptr += 2;
        }

        ht.Positions = new HvlPosition[posn];
        for (int i = 0; i < posn; i++)
        {
            var p = ht.Positions[i] = new HvlPosition();
            for (int j = 0; j < chnn; j++)
            {
                p.Track[j] = buf[bptr++];
                p.Transpose[j] = unchecked((sbyte)buf[bptr++]);
            }
        }

        for (int i = 0; i <= trkn; i++)
        {
            if ((buf[6] & 0x80) == 0x80 && i == 0)
                continue;

            for (int j = 0; j < trkl; j++)
            {
                ref var s = ref ht.Tracks[i * TrackStride + j];
                if (buf[bptr] == 0x3f)
                {
                    s = default;
                    bptr++;
                    continue;
                }

                s.Note = buf[bptr];
                s.Instrument = buf[bptr + 1];
                s.Fx = (byte)(buf[bptr + 2] >> 4);
                s.FxParam = buf[bptr + 3];
                s.FxB = (byte)(buf[bptr + 2] & 0xf);
                s.FxBParam = buf[bptr + 4];
                bptr += 5;
            }
        }

        ht.Instruments = new HvlInstrument[insn + 1];
        ht.Instruments[0] = new HvlInstrument();
        for (int i = 1; i <= insn; i++)
        {
            var ins = ht.Instruments[i] = new HvlInstrument();
            if (nptr < buflen)
                ins.Name = ReadString(buf, nptr, (int)buflen, out nptr);

            ReadInstrumentHeader(ins, buf, bptr);
            bptr += 22;
            for (int j = 0; j < ins.PlsLength; j++)
            {
                ref var e = ref ins.PlsEntries[j];
                e.Fx0 = (sbyte)(buf[bptr] & 0xf);
                e.Fx1 = (sbyte)((buf[bptr + 1] >> 3) & 0xf);
                e.Waveform = (byte)(buf[bptr + 1] & 7);
                e.Fixed = (short)((buf[bptr + 2] >> 6) & 1);
                e.Note = (byte)(buf[bptr + 2] & 0x3f);
                e.FxParam0 = unchecked((sbyte)buf[bptr + 3]);
                e.FxParam1 = unchecked((sbyte)buf[bptr + 4]);
                bptr += 5;
            }
        }

        ht.InitSubsong(0);
        return ht;
    }

    // ------------------------------------------------------------------ step processing

    private void ProcessStepFx1(HvlVoice voice, int fx, int fxParam)
    {
        switch (fx)
        {
            case 0x0: // Position Jump HI
                if ((fxParam & 0x0f) > 0 && (fxParam & 0x0f) <= 9)
                    PosJump = (ushort)(fxParam & 0xf);
                break;

            case 0x5: // Volume Slide + Tone Portamento
            case 0xa: // Volume Slide
                voice.VolumeSlideDown = (short)(fxParam & 0x0f);
                voice.VolumeSlideUp = (short)(fxParam >> 4);
                break;

            case 0x7: // Panning
                if (fxParam > 127)
                    fxParam -= 256;
                voice.Pan = (uint)(fxParam + 128);
                voice.SetPan = (uint)(fxParam + 128); // 1.4
                voice.PanMultLeft = PanningLeft[voice.Pan];
                voice.PanMultRight = PanningRight[voice.Pan];
                break;

            case 0xb: // Position jump
                PosJump = unchecked((ushort)(PosJump * 100 + (fxParam & 0x0f) + (fxParam >> 4) * 10));
                PatternBreak = 1;
                if (PosJump <= PosNr)
                    SongEndReached = 1;
                break;

            case 0xd: // Pattern break
                PosJump = unchecked((ushort)(PosNr + 1));
                PosJumpNote = (ushort)((fxParam & 0x0f) + (fxParam >> 4) * 10);
                PatternBreak = 1;
                if (PosJumpNote > TrackLength)
                    PosJumpNote = 0;
                break;

            case 0xe: // Extended commands
                switch (fxParam >> 4)
                {
                    case 0xc: // Note cut
                        if ((fxParam & 0x0f) < Tempo)
                        {
                            voice.NoteCutWait = (short)(fxParam & 0x0f);
                            if (voice.NoteCutWait != 0)
                            {
                                voice.NoteCutOn = 1;
                                voice.HardCutRelease = 0;
                            }
                        }
                        break;
                    // 1.6: 0xd case removed
                }
                break;

            case 0xf: // Speed
                Tempo = (short)fxParam;
                if (fxParam == 0)
                    SongEndReached = 1;
                break;
        }
    }

    private static void ProcessStepFx2(HvlVoice voice, int fx, int fxParam, ref int note)
    {
        switch (fx)
        {
            case 0x9: // Set squarewave offset
                voice.SquarePos = unchecked((short)(fxParam >> (5 - voice.WaveLength)));
                voice.IgnoreSquare = 1;
                break;

            case 0x3: // Tone portamento
            case 0x5: // Tone portamento + volume slide
                if (fx == 0x3 && fxParam != 0) voice.PeriodSlideSpeed = (short)fxParam;
                if (note != 0)
                {
                    int nw = Period(note);
                    int diff = Period(voice.TrackPeriod);
                    diff -= nw;
                    nw = diff + voice.PeriodSlidePeriod;

                    if (nw != 0)
                        voice.PeriodSlideLimit = unchecked((short)-diff);
                }
                voice.PeriodSlideOn = 1;
                voice.PeriodSlideWithLimit = 1;
                note = 0;
                break;
        }
    }

    private void ProcessStepFx3(HvlVoice voice, int fx, int fxParam)
    {
        switch (fx)
        {
            case 0x01: // Portamento up (period slide down)
                voice.PeriodSlideSpeed = (short)-fxParam;
                voice.PeriodSlideOn = 1;
                voice.PeriodSlideWithLimit = 0;
                break;
            case 0x02: // Portamento down
                voice.PeriodSlideSpeed = (short)fxParam;
                voice.PeriodSlideOn = 1;
                voice.PeriodSlideWithLimit = 0;
                break;
            case 0x04: // Filter override
                if (fxParam == 0 || fxParam == 0x40) break;
                if (fxParam < 0x40)
                {
                    voice.IgnoreFilter = (short)fxParam;
                    break;
                }
                if (fxParam > 0x7f) break;
                voice.FilterPos = (short)(fxParam - 0x40);
                break;
            case 0x0c: // Volume
                fxParam &= 0xff;
                if (fxParam <= 0x40)
                {
                    voice.NoteMaxVolume = (short)fxParam;
                    break;
                }

                if ((fxParam -= 0x50) < 0) break; // 1.6

                if (fxParam <= 0x40)
                {
                    for (int i = 0; i < Channels; i++)
                        Voices[i].TrackMasterVolume = (byte)fxParam;
                    break;
                }

                if ((fxParam -= 0xa0 - 0x50) < 0) break; // 1.6

                if (fxParam <= 0x40)
                    voice.TrackMasterVolume = (byte)fxParam;
                break;

            case 0xe: // Extended commands
                switch (fxParam >> 4)
                {
                    case 0x1: // Fineslide up
                        voice.PeriodSlidePeriod = unchecked((short)(voice.PeriodSlidePeriod - (fxParam & 0x0f))); // 1.8
                        voice.PlantPeriod = 1;
                        break;

                    case 0x2: // Fineslide down
                        voice.PeriodSlidePeriod = unchecked((short)(voice.PeriodSlidePeriod + (fxParam & 0x0f))); // 1.8
                        voice.PlantPeriod = 1;
                        break;

                    case 0x4: // Vibrato control
                        voice.VibratoDepth = (short)(fxParam & 0x0f);
                        break;

                    case 0x0a: // Fine volume up
                        voice.NoteMaxVolume = unchecked((short)(voice.NoteMaxVolume + (fxParam & 0x0f)));
                        if (voice.NoteMaxVolume > 0x40)
                            voice.NoteMaxVolume = 0x40;
                        break;

                    case 0x0b: // Fine volume down
                        voice.NoteMaxVolume = unchecked((short)(voice.NoteMaxVolume - (fxParam & 0x0f)));
                        if (voice.NoteMaxVolume < 0)
                            voice.NoteMaxVolume = 0;
                        break;

                    case 0x0f: // Misc flags (1.5)
                        if (Version < 1) break;
                        switch (fxParam & 0xf)
                        {
                            case 1:
                                voice.OverrideTranspose = voice.Transpose;
                                break;
                        }
                        break;
                }
                break;
        }
    }

    private void ProcessStep(HvlVoice voice)
    {
        if (voice.TrackOn == 0)
            return;

        voice.VolumeSlideUp = voice.VolumeSlideDown = 0;

        var step = Step(Position(PosNr).Track[voice.VoiceNum], NoteNr);

        int note = step.Note;
        int instr = step.Instrument;

        // --------- 1.6: from here --------------
        int donenotedel = 0;

        if ((step.Fx & 0xf) == 0xe && (step.FxParam & 0xf0) == 0xd0)
        {
            if (voice.NoteDelayOn != 0)
            {
                voice.NoteDelayOn = 0;
                donenotedel = 1;
            }
            else
            {
                if ((step.FxParam & 0x0f) < Tempo)
                {
                    voice.NoteDelayWait = (short)(step.FxParam & 0x0f);
                    if (voice.NoteDelayWait != 0)
                    {
                        voice.NoteDelayOn = 1;
                        return;
                    }
                }
            }
        }

        if (donenotedel == 0 && (step.FxB & 0xf) == 0xe && (step.FxBParam & 0xf0) == 0xd0)
        {
            if (voice.NoteDelayOn != 0)
            {
                voice.NoteDelayOn = 0;
            }
            else
            {
                if ((step.FxBParam & 0x0f) < Tempo)
                {
                    voice.NoteDelayWait = (short)(step.FxBParam & 0x0f);
                    if (voice.NoteDelayWait != 0)
                    {
                        voice.NoteDelayOn = 1;
                        return;
                    }
                }
            }
        }
        // --------- 1.6: to here --------------

        if (note != 0) voice.OverrideTranspose = 1000; // 1.5

        ProcessStepFx1(voice, step.Fx & 0xf, step.FxParam);
        ProcessStepFx1(voice, step.FxB & 0xf, step.FxBParam);

        if (instr != 0 && instr <= InstrumentNr)
        {
            // 1.4: Reset panning to last set position
            voice.Pan = voice.SetPan;
            voice.PanMultLeft = PanningLeft[voice.Pan & 0xff];
            voice.PanMultRight = PanningRight[voice.Pan & 0xff];

            voice.PeriodSlideSpeed = voice.PeriodSlidePeriod = voice.PeriodSlideLimit = 0;

            voice.PerfSubVolume = 0x40;
            voice.ADSRVolume = 0;
            var ins = voice.Instrument = Instruments[instr];
            voice.SamplePos = 0;

            var env = ins.Envelope;
            voice.ADSR.AFrames = env.AFrames;
            voice.ADSR.AVolume = unchecked((short)(voice.ADSR.AFrames != 0 ? env.AVolume * 256 / voice.ADSR.AFrames : env.AVolume * 256));
            voice.ADSR.DFrames = env.DFrames;
            voice.ADSR.DVolume = unchecked((short)(voice.ADSR.DFrames != 0 ? (env.DVolume - env.AVolume) * 256 / voice.ADSR.DFrames : env.DVolume * 256));
            voice.ADSR.SFrames = env.SFrames;
            voice.ADSR.RFrames = env.RFrames;
            voice.ADSR.RVolume = unchecked((short)(voice.ADSR.RFrames != 0 ? (env.RVolume - env.DVolume) * 256 / voice.ADSR.RFrames : env.RVolume * 256));

            voice.WaveLength = ins.WaveLength;
            voice.NoteMaxVolume = ins.Volume;

            voice.VibratoCurrent = 0;
            voice.VibratoDelay = ins.VibratoDelay;
            voice.VibratoDepth = ins.VibratoDepth;
            voice.VibratoSpeed = ins.VibratoSpeed;
            voice.VibratoPeriod = 0;

            voice.HardCutRelease = ins.HardCutRelease;
            voice.HardCut = ins.HardCutReleaseFrames;

            voice.IgnoreSquare = 0; voice.SquareSlidingIn = 0;
            voice.SquareWait = voice.SquareOn = 0;

            short squareLower = unchecked((short)(ins.SquareLowerLimit >> (5 - voice.WaveLength)));
            short squareUpper = unchecked((short)(ins.SquareUpperLimit >> (5 - voice.WaveLength)));

            if (squareUpper < squareLower)
                (squareLower, squareUpper) = (squareUpper, squareLower);

            voice.SquareUpperLimit = squareUpper;
            voice.SquareLowerLimit = squareLower;

            voice.IgnoreFilter = voice.FilterWait = 0; voice.FilterOn = 0;
            voice.FilterSlidingIn = 0;

            short d6 = ins.FilterSpeed;
            short d3 = ins.FilterLowerLimit;
            short d4 = ins.FilterUpperLimit;

            if ((d3 & 0x80) != 0) d6 |= 0x20;
            if ((d4 & 0x80) != 0) d6 |= 0x40;

            voice.FilterSpeed = d6;
            d3 &= ~0x80;
            d4 &= ~0x80;

            if (d3 > d4)
                (d3, d4) = (d4, d3);

            voice.FilterUpperLimit = d4;
            voice.FilterLowerLimit = d3;
            voice.FilterPos = 32;

            voice.PerfWait = voice.PerfCurrent = 0;
            voice.PerfSpeed = ins.PlsSpeed;
            voice.PerfList = ins;

            voice.RingMixSourceOn = false; // No ring modulation
            voice.RingSamplePos = 0;
            voice.RingPlantPeriod = 0;
            voice.RingNewWaveform = 0;
        }

        voice.PeriodSlideOn = 0;

        ProcessStepFx2(voice, step.Fx & 0xf, step.FxParam, ref note);
        ProcessStepFx2(voice, step.FxB & 0xf, step.FxBParam, ref note);

        if (note != 0)
        {
            voice.TrackPeriod = (ushort)note;
            voice.PlantPeriod = 1;
        }

        ProcessStepFx3(voice, step.Fx & 0xf, step.FxParam);
        ProcessStepFx3(voice, step.FxB & 0xf, step.FxBParam);
    }

    private static void PListCommandParse(HvlVoice voice, int fx, int fxParam)
    {
        switch (fx)
        {
            case 0:
                if (fxParam > 0 && fxParam < 0x40)
                {
                    if (voice.IgnoreFilter != 0)
                    {
                        voice.FilterPos = voice.IgnoreFilter;
                        voice.IgnoreFilter = 0;
                    }
                    else
                    {
                        voice.FilterPos = (short)fxParam;
                    }
                    voice.NewWaveform = 1;
                }
                break;

            case 1:
                voice.PeriodPerfSlideSpeed = (short)fxParam;
                voice.PeriodPerfSlideOn = 1;
                break;

            case 2:
                voice.PeriodPerfSlideSpeed = (short)-fxParam;
                voice.PeriodPerfSlideOn = 1;
                break;

            case 3:
                if (voice.IgnoreSquare == 0)
                    voice.SquarePos = unchecked((short)(fxParam >> (5 - voice.WaveLength)));
                else
                    voice.IgnoreSquare = 0;
                break;

            case 4:
                if (fxParam == 0)
                {
                    voice.SquareInit = voice.SquareOn = (short)(voice.SquareOn ^ 1);
                    voice.SquareSign = 1;
                }
                else
                {
                    if ((fxParam & 0x0f) != 0)
                    {
                        voice.SquareInit = voice.SquareOn = (short)(voice.SquareOn ^ 1);
                        voice.SquareSign = 1;
                        if ((fxParam & 0x0f) == 0x0f)
                            voice.SquareSign = -1;
                    }

                    if ((fxParam & 0xf0) != 0)
                    {
                        voice.FilterInit = voice.FilterOn = (byte)(voice.FilterOn ^ 1);
                        voice.FilterSign = 1;
                        if ((fxParam & 0xf0) == 0xf0)
                            voice.FilterSign = -1;
                    }
                }
                break;

            case 5:
                voice.PerfCurrent = (short)fxParam;
                break;

            case 7: // Ring modulate with triangle
            case 8: // Ring modulate with sawtooth
                if (fxParam >= 1 && fxParam <= 0x3C)
                {
                    voice.RingBasePeriod = (short)fxParam;
                    voice.RingFixedPeriod = 1;
                }
                else if (fxParam >= 0x81 && fxParam <= 0xBC)
                {
                    voice.RingBasePeriod = (short)(fxParam - 0x80);
                    voice.RingFixedPeriod = 0;
                }
                else
                {
                    voice.RingBasePeriod = 0;
                    voice.RingFixedPeriod = 0;
                    voice.RingNewWaveform = 0;
                    voice.RingAudioSourceArr = null; // turn it off
                    voice.RingMixSourceOn = false;
                    break;
                }
                voice.RingWaveform = (byte)(fx == 7 ? 0 : 1);
                voice.RingNewWaveform = 1;
                voice.RingPlantPeriod = 1;
                break;

            case 9: // New in HivelyTracker 1.4
                if (fxParam > 127)
                    fxParam -= 256;
                voice.Pan = (uint)(fxParam + 128);
                voice.PanMultLeft = PanningLeft[voice.Pan];
                voice.PanMultRight = PanningRight[voice.Pan];
                break;

            case 12:
                if (fxParam <= 0x40)
                {
                    voice.NoteMaxVolume = (short)fxParam;
                    break;
                }

                if ((fxParam -= 0x50) < 0) break;

                if (fxParam <= 0x40)
                {
                    voice.PerfSubVolume = (ushort)fxParam;
                    break;
                }

                if ((fxParam -= 0xa0 - 0x50) < 0) break;

                if (fxParam <= 0x40)
                    voice.TrackMasterVolume = (byte)fxParam;
                break;

            case 15:
                voice.PerfSpeed = voice.PerfWait = (short)fxParam;
                break;
        }
    }

    private static sbyte WaveAt(sbyte[] arr, int index) => (uint)index < (uint)arr.Length ? arr[index] : (sbyte)0;

    private void ProcessFrame(HvlVoice voice)
    {
        if (voice.TrackOn == 0)
            return;

        if (voice.NoteDelayOn != 0)
        {
            if (voice.NoteDelayWait <= 0)
                ProcessStep(voice);
            else
                voice.NoteDelayWait--;
        }

        if (voice.HardCut != 0)
        {
            int nextinst;

            if (NoteNr + 1 < TrackLength)
                nextinst = Step(voice.Track, NoteNr + 1).Instrument;
            else
                nextinst = Step(voice.NextTrack, 0).Instrument;

            if (nextinst != 0)
            {
                int d1 = Tempo - voice.HardCut;

                if (d1 < 0) d1 = 0;

                if (voice.NoteCutOn == 0)
                {
                    voice.NoteCutOn = 1;
                    voice.NoteCutWait = unchecked((short)d1);
                    voice.HardCutReleaseF = unchecked((short)-(d1 - Tempo));
                }
                else
                {
                    voice.HardCut = 0;
                }
            }
        }

        if (voice.NoteCutOn != 0)
        {
            if (voice.NoteCutWait <= 0)
            {
                voice.NoteCutOn = 0;

                if (voice.HardCutRelease != 0)
                {
                    voice.ADSR.RFrames = voice.HardCutReleaseF;
                    voice.ADSR.RVolume = 0;
                    if (voice.ADSR.RFrames > 0)
                        voice.ADSR.RVolume = unchecked((short)(-(voice.ADSRVolume - (voice.Instrument!.Envelope.RVolume << 8)) / voice.ADSR.RFrames));
                    voice.ADSR.AFrames = voice.ADSR.DFrames = voice.ADSR.SFrames = 0;
                }
                else
                {
                    voice.NoteMaxVolume = 0;
                }
            }
            else
            {
                voice.NoteCutWait--;
            }
        }

        // ADSR envelope
        if (voice.ADSR.AFrames != 0)
        {
            voice.ADSRVolume += voice.ADSR.AVolume;

            if (--voice.ADSR.AFrames <= 0)
                voice.ADSRVolume = voice.Instrument!.Envelope.AVolume << 8;
        }
        else if (voice.ADSR.DFrames != 0)
        {
            voice.ADSRVolume += voice.ADSR.DVolume;

            if (--voice.ADSR.DFrames <= 0)
                voice.ADSRVolume = voice.Instrument!.Envelope.DVolume << 8;
        }
        else if (voice.ADSR.SFrames != 0)
        {
            voice.ADSR.SFrames--;
        }
        else if (voice.ADSR.RFrames != 0)
        {
            voice.ADSRVolume += voice.ADSR.RVolume;

            if (--voice.ADSR.RFrames <= 0)
                voice.ADSRVolume = voice.Instrument!.Envelope.RVolume << 8;
        }

        // VolumeSlide
        voice.NoteMaxVolume = unchecked((short)(voice.NoteMaxVolume + voice.VolumeSlideUp - voice.VolumeSlideDown));

        if (voice.NoteMaxVolume < 0)
            voice.NoteMaxVolume = 0;
        else if (voice.NoteMaxVolume > 0x40)
            voice.NoteMaxVolume = 0x40;

        // Portamento
        if (voice.PeriodSlideOn != 0)
        {
            if (voice.PeriodSlideWithLimit != 0)
            {
                int d0 = voice.PeriodSlidePeriod - voice.PeriodSlideLimit;
                int d2 = voice.PeriodSlideSpeed;

                if (d0 > 0)
                    d2 = -d2;

                if (d0 != 0)
                {
                    int d3 = (d0 + d2) ^ d0;

                    if (d3 >= 0)
                        d0 = voice.PeriodSlidePeriod + d2;
                    else
                        d0 = voice.PeriodSlideLimit;

                    voice.PeriodSlidePeriod = unchecked((short)d0);
                    voice.PlantPeriod = 1;
                }
            }
            else
            {
                voice.PeriodSlidePeriod = unchecked((short)(voice.PeriodSlidePeriod + voice.PeriodSlideSpeed));
                voice.PlantPeriod = 1;
            }
        }

        // Vibrato
        if (voice.VibratoDepth != 0)
        {
            if (voice.VibratoDelay <= 0)
            {
                voice.VibratoPeriod = unchecked((ushort)((VibTab[voice.VibratoCurrent & 0x3f] * voice.VibratoDepth) >> 7));
                voice.PlantPeriod = 1;
                voice.VibratoCurrent = (short)((voice.VibratoCurrent + voice.VibratoSpeed) & 0x3f);
            }
            else
            {
                voice.VibratoDelay--;
            }
        }

        // PList
        if (voice.PerfList != null)
        {
            if (voice.Instrument != null && voice.PerfCurrent < voice.Instrument.PlsLength)
            {
                bool signedOverflow = voice.PerfWait == 128;

                voice.PerfWait--;
                if (signedOverflow || unchecked((sbyte)voice.PerfWait) <= 0)
                {
                    int cur = voice.PerfCurrent++;
                    voice.PerfWait = voice.PerfSpeed;

                    var entries = voice.PerfList.PlsEntries;
                    // C reads past the list on a stale PerfList; treat that as an empty entry.
                    var entry = (uint)cur < (uint)entries.Length ? entries[cur] : default;

                    if (entry.Waveform != 0)
                    {
                        voice.Waveform = (byte)(entry.Waveform - 1);
                        voice.NewWaveform = 1;
                        voice.PeriodPerfSlideSpeed = voice.PeriodPerfSlidePeriod = 0;
                    }

                    // Holdwave
                    voice.PeriodPerfSlideOn = 0;

                    PListCommandParse(voice, entry.Fx0 & 0xff, entry.FxParam0 & 0xff);
                    PListCommandParse(voice, entry.Fx1 & 0xff, entry.FxParam1 & 0xff);

                    // GetNote
                    if (entry.Note != 0)
                    {
                        voice.InstrPeriod = entry.Note;
                        voice.PlantPeriod = 1;
                        voice.FixedNote = (byte)entry.Fixed;
                    }
                }
            }
            else
            {
                if (voice.PerfWait != 0)
                    voice.PerfWait--;
                else
                    voice.PeriodPerfSlideSpeed = 0;
            }
        }

        // PerfPortamento
        if (voice.PeriodPerfSlideOn != 0)
        {
            voice.PeriodPerfSlidePeriod = unchecked((short)(voice.PeriodPerfSlidePeriod - voice.PeriodPerfSlideSpeed));

            if (voice.PeriodPerfSlidePeriod != 0)
                voice.PlantPeriod = 1;
        }

        if (voice.Waveform == 3 - 1 && voice.SquareOn != 0)
        {
            if (--voice.SquareWait <= 0)
            {
                int d1 = voice.SquareLowerLimit;
                int d2 = voice.SquareUpperLimit;
                int d3 = voice.SquarePos;

                if (voice.SquareInit != 0)
                {
                    voice.SquareInit = 0;

                    if (d3 <= d1)
                    {
                        voice.SquareSlidingIn = 1;
                        voice.SquareSign = 1;
                    }
                    else if (d3 >= d2)
                    {
                        voice.SquareSlidingIn = 1;
                        voice.SquareSign = -1;
                    }
                }

                // NoSquareInit
                if (d1 == d3 || d2 == d3)
                {
                    if (voice.SquareSlidingIn != 0)
                        voice.SquareSlidingIn = 0;
                    else
                        voice.SquareSign = (short)-voice.SquareSign;
                }

                d3 += voice.SquareSign;
                voice.SquarePos = unchecked((short)d3);
                voice.PlantSquare = 1;
                voice.SquareWait = (short)(voice.Instrument?.SquareSpeed ?? 0);
            }
        }

        if (voice.FilterOn != 0 && --voice.FilterWait <= 0)
        {
            int d1 = voice.FilterLowerLimit;
            int d2 = voice.FilterUpperLimit;
            int d3 = voice.FilterPos;

            if (voice.FilterInit != 0)
            {
                voice.FilterInit = 0;
                if (d3 <= d1)
                {
                    voice.FilterSlidingIn = 1;
                    voice.FilterSign = 1;
                }
                else if (d3 >= d2)
                {
                    voice.FilterSlidingIn = 1;
                    voice.FilterSign = -1;
                }
            }

            // NoFilterInit
            uint fmax = voice.FilterSpeed < 4 ? unchecked((uint)(5 - voice.FilterSpeed)) : 1;

            for (uint i = 0; i < fmax; i++)
            {
                if (d1 == d3 || d2 == d3)
                {
                    if (voice.FilterSlidingIn != 0)
                        voice.FilterSlidingIn = 0;
                    else
                        voice.FilterSign = (short)-voice.FilterSign;
                }
                d3 += voice.FilterSign;
            }

            if (d3 < 1) d3 = 1;
            if (d3 > 63) d3 = 63;
            voice.FilterPos = (short)d3;
            voice.NewWaveform = 1;
            voice.FilterWait = (short)(voice.FilterSpeed - 3);

            if (voice.FilterWait < 1)
                voice.FilterWait = 1;
        }

        if (voice.Waveform == 3 - 1 || voice.PlantSquare != 0)
        {
            // CalcSquare
            int squarePtr = WoSquares + (voice.FilterPos - 0x20) * FilterSetLen;
            int x = voice.SquarePos << (5 - voice.WaveLength);

            if (x > 0x20)
            {
                x = 0x40 - x;
                voice.SquareReverse = 1;
            }

            // OkDownSquare
            if (x > 0)
                squarePtr += (x - 1) << 7;

            int delta = 32 >> voice.WaveLength;
            WaveformTabArr[2] = voice.SquareTempBuffer;
            WaveformTabOff[2] = 0;

            int n = (1 << voice.WaveLength) * 4;
            for (int i = 0; i < n && i < 0x80; i++)
            {
                voice.SquareTempBuffer[i] = WaveAt(Waves, squarePtr);
                squarePtr += delta;
            }

            voice.NewWaveform = 1;
            voice.Waveform = 3 - 1;
            voice.PlantSquare = 0;
        }

        if (voice.Waveform == 4 - 1)
            voice.NewWaveform = 1;

        if (voice.RingNewWaveform != 0)
        {
            if (voice.RingWaveform > 1) voice.RingWaveform = 1;

            voice.RingAudioSourceArr = WaveformTabArr[voice.RingWaveform];
            voice.RingAudioSourceOff = WaveformTabOff[voice.RingWaveform] + Offsets[Math.Min((int)voice.WaveLength, 5)];
        }

        if (voice.NewWaveform != 0)
        {
            int wf = voice.Waveform;
            if (wf < MaxChannels && WaveformTabArr[wf] != null)
            {
                var arr = WaveformTabArr[wf];
                int off = WaveformTabOff[wf];

                if (wf != 3 - 1)
                    off += (voice.FilterPos - 0x20) * FilterSetLen;

                if (wf < 3 - 1)
                {
                    // GetWLWaveformlor2
                    off += Offsets[Math.Min((int)voice.WaveLength, 5)];
                }

                if (wf == 4 - 1)
                {
                    // AddRandomMoving
                    off += (voice.WNRandom & (2 * 0x280 - 1)) & ~1;
                    // GoOnRandom
                    unchecked
                    {
                        voice.WNRandom += 2239384;
                        voice.WNRandom = ((((voice.WNRandom >> 8) | (voice.WNRandom << 24)) + 782323) ^ 75) - 6735;
                    }
                }

                voice.AudioSourceArr = arr;
                voice.AudioSourceOff = off;
            }
            // else: the C code would dereference a NULL waveform table entry; keep the previous source.
        }

        // Ring modulation period calculation
        if (voice.RingAudioSourceArr != null)
        {
            int rp = voice.RingBasePeriod;

            if (voice.RingFixedPeriod == 0)
            {
                if (voice.OverrideTranspose != 1000) // 1.5
                    rp = unchecked((short)(rp + voice.OverrideTranspose + voice.TrackPeriod - 1));
                else
                    rp = unchecked((short)(rp + voice.Transpose + voice.TrackPeriod - 1));
            }

            if (rp > 5 * 12) rp = 5 * 12;
            if (rp < 0) rp = 0;

            rp = Period(rp);

            if (voice.RingFixedPeriod == 0)
                rp = unchecked((short)(rp + voice.PeriodSlidePeriod));

            rp = unchecked((short)(rp + voice.PeriodPerfSlidePeriod + voice.VibratoPeriod));

            if (rp > 0x0d60) rp = 0x0d60;
            if (rp < 0x0071) rp = 0x0071;
            voice.RingAudioPeriod = (short)rp;
        }

        // Normal period calculation
        int ap = voice.InstrPeriod;
        ap = unchecked((short)ap);

        if (voice.FixedNote == 0)
        {
            if (voice.OverrideTranspose != 1000) // 1.5
                ap = unchecked((short)(ap + voice.OverrideTranspose + voice.TrackPeriod - 1));
            else
                ap = unchecked((short)(ap + voice.Transpose + voice.TrackPeriod - 1));
        }

        if (ap > 5 * 12) ap = 5 * 12;
        if (ap < 0) ap = 0;

        ap = Period(ap);

        if (voice.FixedNote == 0)
            ap = unchecked((short)(ap + voice.PeriodSlidePeriod));

        ap = unchecked((short)(ap + voice.PeriodPerfSlidePeriod + voice.VibratoPeriod));

        if (ap > 0x0d60) ap = 0x0d60;
        if (ap < 0x0071) ap = 0x0071;
        voice.AudioPeriod = (short)ap;

        voice.AudioVolume = unchecked((short)((((((((voice.ADSRVolume >> 8) * voice.NoteMaxVolume) >> 6) * voice.PerfSubVolume) >> 6) * voice.TrackMasterVolume) >> 6)));
    }

    private static uint PeriodToDelta(short period, double freqf)
    {
        // Period2Freq: ((AMIGA_PAULA_PAL_CLK * 65536.f) / (period)), evaluated in float.
        float f = (3546895 * 65536.0f) / period;
        double freq2 = f;
        uint delta = (uint)(freq2 / freqf);

        if (delta > (0x280 << 16)) delta -= (0x280 << 16);
        if (delta == 0) delta = 1;
        return delta;
    }

    private static void CopyWave(sbyte[] dst, int dstOff, sbyte[] src, int srcOff, int count)
    {
        if (srcOff >= 0 && srcOff + count <= src.Length)
        {
            Array.Copy(src, srcOff, dst, dstOff, count);
            return;
        }
        for (int i = 0; i < count; i++) dst[dstOff + i] = WaveAt(src, srcOff + i);
    }

    private void SetAudio(HvlVoice voice, double freqf)
    {
        if (voice.TrackOn == 0)
        {
            voice.VoiceVolume = 0;
            return;
        }

        voice.VoiceVolume = unchecked((byte)voice.AudioVolume);

        if (voice.PlantPeriod != 0)
        {
            voice.PlantPeriod = 0;
            voice.VoicePeriod = voice.AudioPeriod;
            voice.Delta = PeriodToDelta(voice.AudioPeriod, freqf);
        }

        if (voice.NewWaveform != 0 && voice.AudioSourceArr != null)
        {
            var src = voice.AudioSourceArr;
            int srcOff = voice.AudioSourceOff;

            if (voice.Waveform == 4 - 1)
            {
                CopyWave(voice.VoiceBuffer, 0, src, srcOff, 0x280);
            }
            else
            {
                int wl = Math.Min((int)voice.WaveLength, 5);
                int waveLoops = (1 << (5 - wl)) * 5;
                int len = 4 * (1 << wl);
                for (int i = 0; i < waveLoops; i++)
                    CopyWave(voice.VoiceBuffer, i * len, src, srcOff, len);
            }

            voice.VoiceBuffer[0x280] = voice.VoiceBuffer[0];
        }

        // Ring Modulation
        if (voice.RingPlantPeriod != 0)
        {
            voice.RingPlantPeriod = 0;
            voice.RingDelta = PeriodToDelta(voice.RingAudioPeriod, freqf);
        }

        if (voice.RingNewWaveform != 0 && voice.RingAudioSourceArr != null)
        {
            int wl = Math.Min((int)voice.WaveLength, 5);
            int waveLoops = (1 << (5 - wl)) * 5;
            int len = 4 * (1 << wl);
            for (int i = 0; i < waveLoops; i++)
                CopyWave(voice.RingVoiceBuffer, i * len, voice.RingAudioSourceArr, voice.RingAudioSourceOff, len);

            voice.RingVoiceBuffer[0x280] = voice.RingVoiceBuffer[0];
            voice.RingMixSourceOn = true;
        }
    }

    /// <summary>hvl_play_irq: one replayer tick.</summary>
    public void PlayIrq()
    {
        if (StepWaitFrames == 0)
        {
            if (GetNewPosition != 0)
            {
                int nextpos = PosNr + 1 == PositionNr ? 0 : PosNr + 1;
                var cur = Position(PosNr);
                var next = Position(nextpos);

                for (int i = 0; i < Channels; i++)
                {
                    Voices[i].Track = cur.Track[i];
                    Voices[i].Transpose = cur.Transpose[i];
                    Voices[i].NextTrack = next.Track[i];
                    Voices[i].NextTranspose = next.Transpose[i];
                }
                GetNewPosition = 0;
            }

            for (int i = 0; i < Channels; i++)
                ProcessStep(Voices[i]);

            StepWaitFrames = unchecked((ushort)Tempo);
        }

        for (int i = 0; i < Channels; i++)
            ProcessFrame(Voices[i]);

        PlayingTime++;
        if (--StepWaitFrames == 0)
        {
            if (PatternBreak == 0)
            {
                NoteNr++;
                if (NoteNr >= TrackLength)
                {
                    PosJump = unchecked((ushort)(PosNr + 1));
                    PosJumpNote = 0;
                    PatternBreak = 1;
                }
            }

            if (PatternBreak != 0)
            {
                PatternBreak = 0;
                PosNr = unchecked((short)PosJump);
                NoteNr = unchecked((short)PosJumpNote);
                // The C code only checks for ==; a jump further out would read past the position list.
                if (PosNr == PositionNr || PosNr < 0 || PosNr > PositionNr)
                {
                    SongEndReached = 1;
                    PosNr = (short)Restart;
                }
                PosJumpNote = 0;
                PosJump = 0;

                GetNewPosition = 1;
            }
        }

        for (int i = 0; i < Channels; i++)
            SetAudio(Voices[i], Frequency);
    }

    /// <summary>Samples per replayer tick (one hvl_mixchunk).</summary>
    public int SamplesPerTick => (int)(Frequency / 50 / SpeedMultiplier);

    private readonly sbyte[][] _mixSrc = new sbyte[MaxChannels][];
    private readonly sbyte[]?[] _mixRingSrc = new sbyte[]?[MaxChannels];

    /// <summary>hvl_mixchunk, writing interleaved stereo int16 into <paramref name="buf"/>.</summary>
    public void MixChunk(int samples, short[] buf, int offset)
    {
        Span<uint> delta = stackalloc uint[MaxChannels];
        Span<uint> rdelta = stackalloc uint[MaxChannels];
        Span<int> vol = stackalloc int[MaxChannels];
        Span<uint> pos = stackalloc uint[MaxChannels];
        Span<uint> rpos = stackalloc uint[MaxChannels];
        Span<int> panl = stackalloc int[MaxChannels];
        Span<int> panr = stackalloc int[MaxChannels];
        var src = _mixSrc;
        var rsrc = _mixRingSrc;

        int chans = Channels;
        for (int i = 0; i < chans; i++)
        {
            var v = Voices[i];
            delta[i] = v.Delta;
            vol[i] = Muted[i] ? 0 : v.VoiceVolume;
            pos[i] = v.SamplePos;
            src[i] = v.VoiceBuffer;
            panl[i] = unchecked((int)v.PanMultLeft);
            panr[i] = unchecked((int)v.PanMultRight);

            rdelta[i] = v.RingDelta == 0 ? 1 : v.RingDelta; // C would divide by zero
            rpos[i] = v.RingSamplePos;
            rsrc[i] = v.RingMixSourceOn ? v.RingVoiceBuffer : null;
        }

        int mixgain = MixGain;
        const uint wrap = 0x280u << 16;
        uint remaining = (uint)samples;
        int o = offset;

        do
        {
            uint loops = remaining;
            for (int i = 0; i < chans; i++)
            {
                if (pos[i] >= wrap) pos[i] -= wrap;
                uint cnt = (wrap - pos[i] - 1) / delta[i] + 1;
                if (cnt < loops) loops = cnt;

                if (rsrc[i] != null)
                {
                    if (rpos[i] >= wrap) rpos[i] -= wrap;
                    cnt = (wrap - rpos[i] - 1) / rdelta[i] + 1;
                    if (cnt < loops) loops = cnt;
                }
            }

            remaining -= loops;

            do
            {
                int a = 0, b = 0;
                for (int i = 0; i < chans; i++)
                {
                    int j;
                    var r = rsrc[i];
                    if (r != null)
                    {
                        // Ring Modulation
                        j = ((src[i][pos[i] >> 16] * r[rpos[i] >> 16]) >> 7) * vol[i];
                        rpos[i] += rdelta[i];
                    }
                    else
                    {
                        j = src[i][pos[i] >> 16] * vol[i];
                    }

                    a += (j * panl[i]) >> 7;
                    b += (j * panr[i]) >> 7;
                    pos[i] += delta[i];
                }

                a = (a * mixgain) >> 8;
                b = (b * mixgain) >> 8;

                if (a < -0x8000) a = -0x8000;
                if (a > 0x7fff) a = 0x7fff;
                if (b < -0x8000) b = -0x8000;
                if (b > 0x7fff) b = 0x7fff;

                buf[o++] = (short)a;
                buf[o++] = (short)b;

                loops--;
            } while (loops > 0);
        } while (remaining > 0);

        for (int i = 0; i < chans; i++)
        {
            Voices[i].SamplePos = pos[i];
            Voices[i].RingSamplePos = rpos[i];
        }
    }
}
