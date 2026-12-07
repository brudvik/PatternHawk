using static PatternHawk.Tests.Hively.HvlModuleBuilder;

namespace PatternHawk.Tests.Hively;

/// <summary>Small generated modules that exercise most replayer features.</summary>
internal static class HivelyTestModules
{
    // Note numbers: 1 = C-1 ... 60 = B-5.
    private const int C1 = 1, C2 = 13, C3 = 25, E3 = 29, G3 = 32, C4 = 37;

    /// <summary>AHX v1, 4 channels, 4 positions, plain end of song.</summary>
    public static HvlModuleBuilder AhxFeatures()
    {
        var b = new HvlModuleBuilder(ahx: true, version: 1) { Name = "AHX feature test", TrackLength = 16 };

        b.Instruments.Add(new Instrument
        {
            Name = "Lead tri",
            WaveLength = 3,
            AFrames = 2, AVolume = 64, DFrames = 6, DVolume = 40, SFrames = 10, RFrames = 10, RVolume = 0,
            VibratoDelay = 4, VibratoSpeed = 8, VibratoDepth = 3,
            FilterLower = 10, FilterUpper = 50, FilterSpeed = 3,
            PlistSpeed = 2,
            Plist =
            {
                new PlistEntry(Waveform: 1, Fx0: 4, Param0: 0x10, Fx1: 1, Param1: 2),
                new PlistEntry(Waveform: 2, Fx0: 0, Param0: 0x18),
                new PlistEntry(Note: 3, Fx0: 2, Param0: 1),
                new PlistEntry(Fx0: 5, Param0: 1),
            },
        });
        b.Instruments.Add(new Instrument
        {
            Name = "Square",
            WaveLength = 5,
            AFrames = 1, AVolume = 64, DFrames = 1, DVolume = 50, SFrames = 20, RFrames = 4, RVolume = 0,
            SquareLower = 8, SquareUpper = 56, SquareSpeed = 2,
            HardCutRelease = true, HardCutFrames = 2,
            PlistSpeed = 1,
            Plist =
            {
                new PlistEntry(Waveform: 3, Fx0: 4, Param0: 0x00, Fx1: 3, Param1: 0x10),
            },
        });
        b.Instruments.Add(new Instrument
        {
            Name = "Noise drum",
            WaveLength = 2,
            AFrames = 1, AVolume = 64, DFrames = 4, DVolume = 20, SFrames = 2, RFrames = 6, RVolume = 0,
            PlistSpeed = 1,
            Plist =
            {
                new PlistEntry(Note: 30, Fixed: true, Waveform: 4, Fx0: 12, Param0: 0x30),
                new PlistEntry(Note: 10, Fixed: true, Waveform: 1, Fx0: 2, Param0: 0x10),
                new PlistEntry(Fx0: 12, Param0: 0x10, Fx1: 15, Param1: 3),
            },
        });
        b.Instruments.Add(new Instrument
        {
            Name = "Saw bass",
            WaveLength = 4,
            AFrames = 3, AVolume = 60, DFrames = 10, DVolume = 30, SFrames = 30, RFrames = 20, RVolume = 0,
            PlistSpeed = 3,
            Plist =
            {
                new PlistEntry(Waveform: 2, Fx0: 3, Param0: 0x10),
                new PlistEntry(Fx0: 1, Param0: 1),
            },
        });

        var drums = b.AddTrack();
        drums[0] = new Step(30, 3);
        drums[4] = new Step(30, 3);
        drums[8] = new Step(30, 3, 0xE, 0xC2);
        drums[12] = new Step(30, 3);

        var lead = b.AddTrack();
        lead[0] = new Step(C3, 1);
        lead[2] = new Step(E3, 0, 0x3, 0x08);
        lead[4] = new Step(G3, 1, 0xA, 0x02);
        lead[6] = new Step(0, 0, 0x1, 0x03);
        lead[8] = new Step(C4, 1, 0xE, 0xD2);
        lead[10] = new Step(0, 0, 0xE, 0x13);
        lead[12] = new Step(0, 0, 0xC, 0x20);
        lead[14] = new Step(E3, 0, 0x5, 0x30);

        var square = b.AddTrack();
        square[0] = new Step(C2, 2);
        square[4] = new Step(0, 0, 0x9, 0x10);
        square[8] = new Step(C2 + 2, 2);
        square[9] = new Step(C2 + 4, 2);
        square[12] = new Step(0, 0, 0xC, 0x70);
        square[15] = new Step(0, 0, 0xC, 0x90);

        var bass = b.AddTrack();
        bass[0] = new Step(C1, 4);
        bass[8] = new Step(C1 + 7, 4, 0x2, 0x01);
        bass[12] = new Step(0, 0, 0xE, 0xA4);

        var breaker = b.AddTrack();
        breaker[0] = new Step(30, 3, 0xF, 0x04);
        breaker[4] = new Step(30, 3, 0xD, 0x08);

        b.Positions.Add([(0, 0), (1, 0), (2, 0), (3, 0)]);
        b.Positions.Add([(0, 0), (1, 5), (2, -3), (3, 12)]);
        b.Positions.Add([(4, 0), (1, 0), (2, 0), (3, 0)]);
        b.Positions.Add([(0, 0), (1, 2), (2, 0), (3, 0)]);
        return b;
    }

    /// <summary>AHX v0 (filter toggles stripped), speed multiplier 2, blank track 0, a subsong.</summary>
    public static HvlModuleBuilder AhxV0SpeedMultiplier()
    {
        var b = new HvlModuleBuilder(ahx: true, version: 0)
        {
            Name = "Old AHX",
            TrackLength = 8,
            SpeedMultiplier = 2,
            BlankTrackZero = true,
            Subsongs = { 1 },
        };
        b.Instruments.Add(new Instrument
        {
            Name = "Toggle",
            WaveLength = 1,
            FilterLower = 4, FilterUpper = 60, FilterSpeed = 1,
            PlistSpeed = 4,
            Plist =
            {
                new PlistEntry(Waveform: 2, Fx0: 4, Param0: 0xF1, Fx1: 4, Param1: 0x11),
                new PlistEntry(Waveform: 1, Fx0: 0, Param0: 0x30),
                new PlistEntry(Waveform: 3, Fx0: 3, Param0: 0x20),
            },
        });
        b.AddTrack(); // track 0 (blank, not stored)
        var t1 = b.AddTrack();
        t1[0] = new Step(C3, 1);
        t1[3] = new Step(C3 + 7, 1, 0x4, 0x60);
        t1[6] = new Step(C3 + 3, 1, 0x4, 0x18);
        var t2 = b.AddTrack();
        t2[0] = new Step(C2, 1, 0xE, 0x2F);
        t2[4] = new Step(C2 + 5, 1, 0xE, 0xB8);

        b.Positions.Add([(1, 0), (0, 0), (2, 0), (0, 0)]);
        b.Positions.Add([(2, 0), (1, -2), (0, 0), (1, 7)]);
        return b;
    }

    /// <summary>HVL v1, 6 channels, two effect columns, ring modulation, panning, B-jump end.</summary>
    public static HvlModuleBuilder HvlFeatures()
    {
        var b = new HvlModuleBuilder(ahx: false, version: 1)
        {
            Name = "HVL feature test",
            Channels = 6,
            TrackLength = 16,
            MixGainPercent = 120,
            DefStereo = 3,
        };

        b.Instruments.Add(new Instrument
        {
            Name = "Ring lead",
            WaveLength = 4,
            AFrames = 2, AVolume = 64, DFrames = 8, DVolume = 48, SFrames = 16, RFrames = 8, RVolume = 0,
            PlistSpeed = 3,
            Plist =
            {
                new PlistEntry(Waveform: 1, Fx0: 7, Param0: 0x85, Fx1: 9, Param1: 0x40),
                new PlistEntry(Fx0: 8, Param0: 0x20, Fx1: 12, Param1: 0x60),
                new PlistEntry(Fx0: 7, Param0: 0x00, Fx1: 9, Param1: 0xC0),
                new PlistEntry(Fx0: 12, Param0: 0xB0, Fx1: 5, Param1: 0),
            },
        });
        b.Instruments.Add(new Instrument
        {
            Name = "Filter pad",
            WaveLength = 5,
            AFrames = 10, AVolume = 64, DFrames = 20, DVolume = 40, SFrames = 40, RFrames = 30, RVolume = 0,
            FilterLower = 5, FilterUpper = 40, FilterSpeed = 2,
            VibratoDelay = 10, VibratoSpeed = 3, VibratoDepth = 5,
            PlistSpeed = 2,
            Plist =
            {
                new PlistEntry(Waveform: 1, Fx0: 4, Param0: 0xF0),
                new PlistEntry(Waveform: 2, Fx1: 1, Param1: 1),
                new PlistEntry(Fx0: 15, Param0: 6),
            },
        });
        b.Instruments.Add(new Instrument
        {
            Name = "PWM",
            WaveLength = 3,
            SquareLower = 0x10, SquareUpper = 0x70, SquareSpeed = 1,
            HardCutRelease = true, HardCutFrames = 1, RFrames = 3, RVolume = 0,
            PlistSpeed = 1,
            Plist =
            {
                new PlistEntry(Waveform: 3, Fx0: 4, Param0: 0x0F, Fx1: 3, Param1: 0x08),
                new PlistEntry(Note: 1, Fx0: 2, Param0: 3),
            },
        });
        b.Instruments.Add(new Instrument
        {
            Name = "Hat",
            WaveLength = 0,
            AFrames = 1, AVolume = 50, DFrames = 2, DVolume = 10, SFrames = 1, RFrames = 2, RVolume = 0,
            PlistSpeed = 1,
            Plist =
            {
                new PlistEntry(Note: 50, Fixed: true, Waveform: 4),
                new PlistEntry(Note: 44, Fixed: true, Fx0: 12, Param0: 0x20),
            },
        });

        var lead = b.AddTrack();
        lead[0] = new Step(C3, 1, 0x7, 0x40, 0xE, 0xF1);
        lead[4] = new Step(E3, 1, 0xA, 0x01, 0xE, 0xD1);
        lead[8] = new Step(G3, 0, 0x3, 0x10, 0xC, 0x30);
        lead[12] = new Step(0, 0, 0x7, 0xC0, 0x4, 0x20);

        var pad = b.AddTrack();
        pad[0] = new Step(C2, 2);
        pad[6] = new Step(0, 0, 0x4, 0x50, 0xE, 0x24);
        pad[8] = new Step(C2 + 3, 2, 0xE, 0xB4, 0xE, 0x41);
        pad[14] = new Step(0, 0, 0xE, 0xC3);

        var pwm = b.AddTrack();
        for (int r = 0; r < 16; r += 2)
            pwm[r] = new Step(C2 + r, 3, r == 4 ? 0x9 : 0, r == 4 ? 0x20 : 0);

        var hats = b.AddTrack();
        for (int r = 0; r < 16; r += 2)
            hats[r] = new Step(C1 + 40, 4, r == 6 ? 0x7 : 0, r == 6 ? 0x80 : 0);

        var end = b.AddTrack();
        end[0] = new Step(C3, 1, 0xF, 0x05);
        end[7] = new Step(0, 0, 0, 0, 0xB, 0x00);

        b.Positions.Add([(0, 0), (1, 0), (2, 0), (3, 0), (0, 12), (2, -12)]);
        b.Positions.Add([(0, 3), (1, 5), (2, 0), (3, 0), (0, 0), (1, -12)]);
        b.Positions.Add([(4, 0), (1, 0), (2, 2), (3, 0), (0, 7), (0, 0)]);
        return b;
    }

    /// <summary>
    /// A deterministic pseudo-random module that throws many effect and play-list commands at the
    /// replayer. Values stay inside what the C replayer handles without undefined behaviour
    /// (existing tracks/instruments only, jumps inside the position list, no EFx in AHX).
    /// </summary>
    public static HvlModuleBuilder Random(int seed, bool ahx)
    {
        var rng = new Random(seed);
        var b = new HvlModuleBuilder(ahx, version: ahx ? 1 : 1)
        {
            Name = $"Random {seed}",
            Channels = ahx ? 4 : 4 + rng.Next(0, 4) * 2,
            TrackLength = 64,
            SpeedMultiplier = 1 + rng.Next(0, 3),
            MixGainPercent = 60 + rng.Next(0, 80),
            DefStereo = rng.Next(0, 5),
        };

        int insCount = 2 + rng.Next(0, 6);
        int[] ahxFx = [0, 1, 2, 3, 4, 5, 12, 15];
        int[] hvlFx = [0, 1, 2, 3, 4, 5, 7, 8, 9, 12, 15];
        for (int i = 0; i < insCount; i++)
        {
            var ins = new Instrument
            {
                Name = $"Ins {i + 1}",
                Volume = rng.Next(20, 65),
                WaveLength = rng.Next(0, 6),
                AFrames = rng.Next(0, 8), AVolume = rng.Next(0, 65),
                DFrames = rng.Next(0, 12), DVolume = rng.Next(0, 65),
                SFrames = rng.Next(0, 30),
                RFrames = rng.Next(0, 20), RVolume = rng.Next(0, 30),
                FilterLower = rng.Next(1, 64), FilterUpper = rng.Next(1, 64), FilterSpeed = rng.Next(0, 64),
                SquareLower = rng.Next(0, 256), SquareUpper = rng.Next(0, 256), SquareSpeed = rng.Next(0, 8),
                VibratoDelay = rng.Next(0, 20), VibratoSpeed = rng.Next(0, 64), VibratoDepth = rng.Next(0, 16),
                HardCutRelease = rng.Next(2) == 0, HardCutFrames = rng.Next(0, 8),
                PlistSpeed = rng.Next(1, 6),
            };
            int len = rng.Next(1, 12);
            var fxSet = ahx ? ahxFx : hvlFx;
            for (int j = 0; j < len; j++)
            {
                int fx0 = fxSet[rng.Next(fxSet.Length)];
                int fx1 = fxSet[rng.Next(fxSet.Length)];
                ins.Plist.Add(new PlistEntry(
                    Note: rng.Next(3) == 0 ? rng.Next(1, 61) : 0,
                    Fixed: rng.Next(4) == 0,
                    Waveform: rng.Next(0, 5),
                    Fx0: fx0, Param0: PlistParam(rng, fx0, len),
                    Fx1: fx1, Param1: PlistParam(rng, fx1, len)));
            }
            b.Instruments.Add(ins);
        }

        int positions = 3 + rng.Next(0, 4);
        int tracks = 3 + rng.Next(0, 5);
        int[] stepFx = ahx ? [0, 1, 2, 3, 4, 5, 9, 0xA, 0xC, 0xD, 0xE, 0xF] : [0, 1, 2, 3, 4, 5, 7, 9, 0xA, 0xC, 0xD, 0xE, 0xF];
        for (int t = 0; t < tracks; t++)
        {
            var track = b.AddTrack();
            for (int r = 0; r < 64; r++)
            {
                if (rng.Next(3) != 0) continue;
                int note = rng.Next(4) == 0 ? 0 : rng.Next(1, 61);
                int instr = rng.Next(3) == 0 ? 0 : rng.Next(1, insCount + 1);
                var (fx, p) = StepFx(rng, stepFx, ahx, positions);
                var (fxb, pb) = ahx ? (0, 0) : StepFx(rng, stepFx, ahx, positions);
                if (r == 63)
                {
                    // Keep row 63 free of pattern breaks: a Dxx and a Bxx on the same row make the C
                    // replayer jump past the position list (undefined behaviour).
                    if (fx == 0xD) fx = p = 0;
                    if (fxb == 0xD) fxb = pb = 0;
                }
                track[r] = new Step(note, instr, fx, p, fxb, pb);
            }
        }

        // B00 at the end of track 0 ends the song when it is reached (B00 * 100 + 0 stays 0 when
        // several channels play it at once).
        if (seed % 2 == 0)
            b.Tracks[0][63] = b.Tracks[0][63] with { Fx = 0xB, FxParam = 0 };

        for (int p = 0; p < positions; p++)
        {
            var row = new (int, int)[b.Channels];
            for (int c = 0; c < row.Length; c++)
                row[c] = (rng.Next(tracks), rng.Next(4) == 0 ? rng.Next(-12, 13) : 0);
            b.Positions.Add(row);
        }
        return b;
    }

    private static int PlistParam(Random rng, int fx, int len) => fx switch
    {
        0 => rng.Next(0, 0x40),
        5 => rng.Next(0, len),
        7 or 8 => rng.Next(3) switch { 0 => rng.Next(1, 0x3d), 1 => rng.Next(0x81, 0xbd), _ => 0 },
        15 => rng.Next(0, 8),
        _ => rng.Next(0, 256),
    };

    private static (int Fx, int Param) StepFx(Random rng, int[] set, bool ahx, int positions)
    {
        if (rng.Next(2) == 0) return (0, 0);
        int fx = set[rng.Next(set.Length)];
        int p = fx switch
        {
            0 => 0, // position jump hi: keep jumps inside the song
            0xD => rng.Next(0, 4) * 16 + rng.Next(0, 10),
            0xE => (ahx ? new[] { 1, 2, 4, 0xA, 0xB, 0xC, 0xD } : [1, 2, 4, 0xA, 0xB, 0xC, 0xD, 0xF])[rng.Next(ahx ? 7 : 8)] * 16 + rng.Next(0, 16),
            0xF => rng.Next(1, 10),
            _ => rng.Next(0, 256),
        };
        return (fx, p);
    }

    public static IEnumerable<(string Name, byte[] Data, int DefStereo)> GoldenSet()
    {
        yield return ("ahx_features", AhxFeatures().Build(), 2);
        yield return ("ahx_features_s4", AhxFeatures().Build(), 4);
        yield return ("ahx_v0_sm2", AhxV0SpeedMultiplier().Build(), 0);
        yield return ("hvl_features", HvlFeatures().Build(), 0);
        for (int seed = 1; seed <= 16; seed++)
        {
            yield return ($"ahx_random{seed}", Random(seed, ahx: true).Build(), seed % 5);
            yield return ($"hvl_random{seed}", Random(1000 + seed, ahx: false).Build(), 0);
        }
    }
}
