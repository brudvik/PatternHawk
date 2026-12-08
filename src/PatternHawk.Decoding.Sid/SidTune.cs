// Part of PatternHawk's SID player. Copyright (c) 2026 Kjell Arne Brudvik (PatternHawk), MIT licence.
// Written for PatternHawk (not taken from cRSID, whose SID chip code lives in SidChip.cs and SidTables.cs).

using System.Text;

namespace PatternHawk.Decoding.Sid;

/// <summary>Which SID chip a tune was written for.</summary>
public enum SidModel
{
    Mos6581,
    Mos8580,
}

/// <summary>Where a SID's sound goes in stereo.</summary>
public enum SidChannel
{
    Both,
    Left,
    Right,
}

/// <summary>One SID chip a tune uses: its address, model and side.</summary>
public sealed record SidChipSetup(ushort Address, SidModel Model, SidChannel Channel);

/// <summary>
/// A PSID or RSID file (versions 1 to 4, and the 4-SID WebSID variant): the header and the C64 program it carries.
/// See HVSC's SID_file_format.txt.
/// </summary>
public sealed class SidTune
{
    private const byte WebSidVersion = 0x4E;

    /// <summary>The most SIDs a file may ask for (WebSID's own players go up to ten).</summary>
    private const int MaxChips = 10;
    private static readonly Encoding Latin1 = Encoding.Latin1;

    private SidTune()
    {
    }

    /// <summary>RSID: the tune needs a real C64 (its own interrupts) rather than the play routine called for it.</summary>
    public bool IsRsid { get; private init; }

    public int Version { get; private init; }

    public string Title { get; private init; } = "";

    public string Author { get; private init; } = "";

    public string Released { get; private init; } = "";

    public ushort LoadAddress { get; private init; }

    public ushort InitAddress { get; private init; }

    /// <summary>0: the init routine sets up its own interrupt.</summary>
    public ushort PlayAddress { get; private init; }

    /// <summary>The address after the last byte loaded (at most $10000).</summary>
    public int EndAddress => LoadAddress + Program.Length;

    public int Songs { get; private init; }

    /// <summary>The song to start with, 0-based.</summary>
    public int StartSong { get; private init; }

    /// <summary>One bit per song (up to 32): set means timed by CIA 1 timer A, clear means 50/60 Hz from the VIC.</summary>
    public uint SpeedFlags { get; private init; }

    /// <summary>NTSC rather than PAL timing.</summary>
    public bool IsNtsc { get; private init; }

    /// <summary>RSID with the BASIC flag: needs the C64 BASIC ROM, which PatternHawk does not have.</summary>
    public bool NeedsBasic { get; private init; }

    /// <summary>PSID with PlaySID's sample extension ($D41D digis).</summary>
    public bool UsesPlaySidSamples { get; private init; }

    /// <summary>A page range the tune leaves free for a player driver (0: none given).</summary>
    public byte RelocStartPage { get; private init; }

    public byte RelocPages { get; private init; }

    public IReadOnlyList<SidChipSetup> Chips { get; private init; } = [];

    /// <summary>The C64 program, without its load address.</summary>
    public byte[] Program { get; private init; } = [];

    /// <summary>Whether the song (0-based) is timed by the CIA rather than the VIC.</summary>
    public bool IsCiaTimed(int song) => (SpeedFlags & (1u << Math.Min(song, 31))) != 0;

    public static bool HasMagic(ReadOnlySpan<byte> data) =>
        data.Length >= 4 && (data[0] == 'P' || data[0] == 'R') && data[1] == 'S' && data[2] == 'I' && data[3] == 'D';

    /// <summary>Reads a SID file. Throws <see cref="FormatException"/> when it is not one.</summary>
    public static SidTune Parse(ReadOnlySpan<byte> data)
    {
        if (!HasMagic(data) || data.Length < 0x76) throw new FormatException("Not a PSID or RSID file.");
        var rsid = data[0] == 'R';
        int version = Word(data, 0x04);
        int headerSize = Word(data, 0x06);
        if (version is < 1 or > 4 && version != WebSidVersion) throw new FormatException($"Unknown SID file version {version}.");
        if (headerSize < 0x76 || headerSize > data.Length) throw new FormatException("The SID header is damaged.");

        var load = Word(data, 0x08);
        var program = data[headerSize..];
        if (load == 0)
        {
            if (program.Length < 2) throw new FormatException("The SID file has no program.");
            load = (ushort)(program[0] | program[1] << 8);
            program = program[2..];
        }
        if (program.Length == 0) throw new FormatException("The SID file has no program.");
        if (load + program.Length > 0x10000) program = program[..(0x10000 - load)];

        var init = Word(data, 0x0A);
        if (init == 0) init = load;
        var songs = Math.Clamp((int)Word(data, 0x0E), 1, 256);
        var start = Math.Clamp(Word(data, 0x10), 1, songs) - 1;
        var speed = (uint)(data[0x12] << 24 | data[0x13] << 16 | data[0x14] << 8 | data[0x15]);

        // The flags and relocation bytes exist from version 2; in a version 1 header the same bytes are padding.
        var v2 = version >= 2 && headerSize >= 0x7C;
        ushort flags = v2 ? Word(data, 0x76) : (ushort)0;
        var clock = (flags >> 2) & 3; // 1: PAL, 2: NTSC, 3: either
        var model1 = ModelOf((flags >> 4) & 3, SidModel.Mos6581);

        var chips = new List<SidChipSetup>();
        if (version == WebSidVersion && headerSize >= 0x7E)
        {
            var channel1 = (flags & 0x8000) != 0 ? SidChannel.Both : (flags & 0x4000) != 0 ? SidChannel.Right : SidChannel.Left;
            chips.Add(new SidChipSetup(0xD400, model1, channel1));
            // Each further SID: an address byte and a flags byte, until $00 $00 or the header ends. PatternHawk: at most
            // MaxChips in all and each address once (a damaged header could otherwise ask for thousands of chips).
            for (var at = 0x7A; at + 1 < headerSize && data[at] != 0 && chips.Count < MaxChips; at += 2)
            {
                var f = data[at + 1];
                var channel = (f & 0x80) != 0 ? SidChannel.Both : (f & 0x40) != 0 ? SidChannel.Right : SidChannel.Left;
                if (ChipAddress(data[at]) is { } address && chips.All(c => c.Address != address))
                    chips.Add(new SidChipSetup(address, ModelOf((f >> 4) & 3, model1), channel));
            }
        }
        else
        {
            chips.Add(new SidChipSetup(0xD400, model1, SidChannel.Both));
            if (version >= 3 && headerSize >= 0x7C && ChipAddress(data[0x7A]) is { } second)
                chips.Add(new SidChipSetup(second, ModelOf((flags >> 6) & 3, model1), SidChannel.Right));
            if (version >= 4 && headerSize >= 0x7C && ChipAddress(data[0x7B]) is { } third && chips.All(c => c.Address != third))
                chips.Add(new SidChipSetup(third, ModelOf((flags >> 8) & 3, model1), SidChannel.Both));
            if (chips.Count > 1) chips[0] = chips[0] with { Channel = SidChannel.Left };
        }

        return new SidTune
        {
            IsRsid = rsid,
            Version = version,
            Title = Text(data.Slice(0x16, 32)),
            Author = Text(data.Slice(0x36, 32)),
            Released = Text(data.Slice(0x56, 32)),
            LoadAddress = load,
            InitAddress = init,
            PlayAddress = Word(data, 0x0C),
            Songs = songs,
            StartSong = start,
            SpeedFlags = rsid ? 0 : speed,
            IsNtsc = clock == 2,
            NeedsBasic = rsid && (flags & 2) != 0,
            UsesPlaySidSamples = !rsid && (flags & 2) != 0,
            RelocStartPage = v2 ? data[0x78] : (byte)0,
            RelocPages = v2 ? data[0x79] : (byte)0,
            Chips = chips,
            Program = program.ToArray(),
        };
    }

    private static ushort Word(ReadOnlySpan<byte> data, int at) => (ushort)(data[at] << 8 | data[at + 1]);

    private static SidModel ModelOf(int bits, SidModel unknown) => bits switch
    {
        1 => SidModel.Mos6581,
        2 => SidModel.Mos8580,
        3 => SidModel.Mos8580, // either: the newer one
        _ => unknown,
    };

    /// <summary>$42..$FE (the middle nibble even) mean $D420..$DFE0; anything else is no SID.</summary>
    private static ushort? ChipAddress(byte b) =>
        b is >= 0x42 and <= 0xFE && (b < 0x80 || b >= 0xE0) && (b & 1) == 0 ? (ushort)(0xD000 + b * 16) : null;

    private static string Text(ReadOnlySpan<byte> field)
    {
        var end = field.IndexOf((byte)0);
        return Latin1.GetString(end < 0 ? field : field[..end]).Trim();
    }
}
