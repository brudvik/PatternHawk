using System.Text;

namespace PatternHawk.Tests.Hively;

/// <summary>Builds small AHX (THX) or HivelyTracker (HVL) module files in memory.</summary>
internal sealed class HvlModuleBuilder
{
    public sealed record Step(int Note = 0, int Instrument = 0, int Fx = 0, int FxParam = 0, int FxB = 0, int FxBParam = 0)
    {
        public bool IsEmpty => Note == 0 && Instrument == 0 && Fx == 0 && FxParam == 0 && FxB == 0 && FxBParam == 0;
    }

    public sealed record PlistEntry(int Note = 0, bool Fixed = false, int Waveform = 0, int Fx0 = 0, int Param0 = 0, int Fx1 = 0, int Param1 = 0);

    public sealed class Instrument
    {
        public string Name = "";
        public int Volume = 64;
        public int WaveLength = 3;
        public int AFrames = 1, AVolume = 64, DFrames = 1, DVolume = 64, SFrames = 1, RFrames = 1, RVolume = 64;
        public int FilterLower, FilterUpper, FilterSpeed;
        public int SquareLower, SquareUpper, SquareSpeed;
        public int VibratoDelay, VibratoSpeed, VibratoDepth;
        public bool HardCutRelease;
        public int HardCutFrames;
        public int PlistSpeed = 1;
        public List<PlistEntry> Plist = [];
    }

    public HvlModuleBuilder(bool ahx, int version = 1)
    {
        Ahx = ahx;
        Version = version;
        Channels = 4;
    }

    public bool Ahx { get; }
    public int Version { get; }
    public string Name = "Test";
    public int Channels;
    public int SpeedMultiplier = 1;
    public int TrackLength = 16;
    public int Restart { get; set; }
    public bool BlankTrackZero;
    public int MixGainPercent = 100; // HVL only
    public int DefStereo = 2;        // HVL only
    public List<(int Track, int Transpose)[]> Positions = [];
    public List<Step[]> Tracks = [];
    public List<Instrument> Instruments = [];
    public List<int> Subsongs = [];

    /// <summary>Adds an empty track and returns its index.</summary>
    public Step[] AddTrack()
    {
        var t = new Step[TrackLength];
        Array.Fill(t, new Step());
        Tracks.Add(t);
        return t;
    }

    public byte[] Build()
    {
        var o = new List<byte>();
        o.AddRange(Ahx ? "THX"u8.ToArray() : "HVL"u8.ToArray());
        o.Add((byte)Version);
        o.Add(0); o.Add(0); // name offset, patched below
        int posn = Positions.Count;
        o.Add((byte)((BlankTrackZero ? 0x80 : 0) | ((SpeedMultiplier - 1) << 5) | ((posn >> 8) & 0x0f)));
        o.Add((byte)posn);
        if (Ahx)
        {
            o.Add((byte)(Restart >> 8));
            o.Add((byte)Restart);
        }
        else
        {
            o.Add((byte)(((Channels - 4) << 2) | ((Restart >> 8) & 3)));
            o.Add((byte)Restart);
        }
        o.Add((byte)TrackLength);
        o.Add((byte)(Tracks.Count - 1));
        o.Add((byte)Instruments.Count);
        o.Add((byte)Subsongs.Count);
        if (!Ahx)
        {
            o.Add((byte)MixGainPercent);
            o.Add((byte)DefStereo);
        }

        foreach (var s in Subsongs)
        {
            o.Add((byte)(s >> 8));
            o.Add((byte)s);
        }

        int chans = Ahx ? 4 : Channels;
        foreach (var p in Positions)
        {
            for (int c = 0; c < chans; c++)
            {
                o.Add((byte)p[c].Track);
                o.Add(unchecked((byte)(sbyte)p[c].Transpose));
            }
        }

        for (int t = BlankTrackZero ? 1 : 0; t < Tracks.Count; t++)
        {
            foreach (var s in Tracks[t])
            {
                if (Ahx)
                {
                    o.Add((byte)((s.Note << 2) | ((s.Instrument >> 4) & 3)));
                    o.Add((byte)(((s.Instrument & 0xf) << 4) | (s.Fx & 0xf)));
                    o.Add((byte)s.FxParam);
                }
                else if (s.IsEmpty)
                {
                    o.Add(0x3f);
                }
                else
                {
                    o.Add((byte)s.Note);
                    o.Add((byte)s.Instrument);
                    o.Add((byte)(((s.Fx & 0xf) << 4) | (s.FxB & 0xf)));
                    o.Add((byte)s.FxParam);
                    o.Add((byte)s.FxBParam);
                }
            }
        }

        foreach (var ins in Instruments)
        {
            o.Add((byte)ins.Volume);
            o.Add((byte)(((ins.FilterSpeed & 0x1f) << 3) | (ins.WaveLength & 7)));
            o.Add((byte)ins.AFrames); o.Add((byte)ins.AVolume);
            o.Add((byte)ins.DFrames); o.Add((byte)ins.DVolume);
            o.Add((byte)ins.SFrames);
            o.Add((byte)ins.RFrames); o.Add((byte)ins.RVolume);
            o.Add(0); o.Add(0); o.Add(0);
            o.Add((byte)((ins.FilterLower & 0x7f) | ((ins.FilterSpeed & 0x20) << 2)));
            o.Add((byte)ins.VibratoDelay);
            o.Add((byte)((ins.HardCutRelease ? 0x80 : 0) | ((ins.HardCutFrames & 7) << 4) | (ins.VibratoDepth & 0xf)));
            o.Add((byte)ins.VibratoSpeed);
            o.Add((byte)ins.SquareLower);
            o.Add((byte)ins.SquareUpper);
            o.Add((byte)ins.SquareSpeed);
            o.Add((byte)(ins.FilterUpper & 0x3f));
            o.Add((byte)ins.PlistSpeed);
            o.Add((byte)ins.Plist.Count);
            foreach (var e in ins.Plist)
            {
                if (Ahx)
                {
                    o.Add((byte)((AhxFx(e.Fx1) << 5) | (AhxFx(e.Fx0) << 2) | ((e.Waveform >> 1) & 3)));
                    o.Add((byte)(((e.Waveform & 1) << 7) | (e.Fixed ? 0x40 : 0) | (e.Note & 0x3f)));
                    o.Add((byte)e.Param0);
                    o.Add((byte)e.Param1);
                }
                else
                {
                    o.Add((byte)(e.Fx0 & 0xf));
                    o.Add((byte)(((e.Fx1 & 0xf) << 3) | (e.Waveform & 7)));
                    o.Add((byte)((e.Fixed ? 0x40 : 0) | (e.Note & 0x3f)));
                    o.Add((byte)e.Param0);
                    o.Add((byte)e.Param1);
                }
            }
        }

        int nameOffset = o.Count;
        o[4] = (byte)(nameOffset >> 8);
        o[5] = (byte)nameOffset;
        o.AddRange(Encoding.Latin1.GetBytes(Name)); o.Add(0);
        foreach (var ins in Instruments)
        {
            o.AddRange(Encoding.Latin1.GetBytes(ins.Name)); o.Add(0);
        }
        return o.ToArray();
    }

    private static int AhxFx(int fx) => fx switch
    {
        >= 0 and <= 5 => fx,
        12 => 6,
        15 => 7,
        _ => throw new ArgumentOutOfRangeException(nameof(fx), "AHX play lists only have commands 0-5, C and F."),
    };
}
