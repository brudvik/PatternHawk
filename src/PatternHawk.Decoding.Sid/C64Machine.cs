// Part of PatternHawk's SID player. Copyright (c) 2026 Kjell Arne Brudvik (PatternHawk), MIT licence.
// Written for PatternHawk. The idea of standing in for the Commodore ROMs with a few small routines comes from
// cRSID 1.4 by Hermit (Mihaly Horvath); the routines and the machine around them are PatternHawk's own.
// For tunes written in BASIC the BASIC ROM area holds Microsoft's 6502 BASIC 1.1 (MIT licence, Copyright (c)
// Microsoft Corporation), which PatternHawk built for this memory map: see tools/msbasic.

namespace PatternHawk.Decoding.Sid;

/// <summary>
/// A C64 for playing SID files: 64 KB RAM, the 6510's port at $00/$01 choosing what is banked in, the VIC-II, two
/// CIAs and one to four SIDs, clocked cycle by cycle from the CPU's bus accesses. There are no real ROMs (they are
/// Commodore's): the ROM areas hold a few small routines that do what SID tunes expect of the KERNAL (the IRQ and
/// NMI entry, the default handlers ending in $EA31/$EA81), and RTS everywhere else. For tunes with the BASIC flag
/// <see cref="InstallBasic"/> puts Microsoft's BASIC in, with the few KERNAL calls it makes (CHRIN, CHROUT, GETIN,
/// STOP, PLOT) answered by PatternHawk's own: no keyboard, and a small screen editor (C64Machine.Screen.cs).
/// </summary>
internal sealed partial class C64Machine : ICpuBus
{
    public const double PalClock = 985248, NtscClock = 1022727;

    private readonly byte[] _ram = new byte[0x10000];
    private readonly byte[] _rom = new byte[0x10000]; // $A000-$BFFF and $E000-$FFFF are used
    private readonly byte[] _colorRam = new byte[0x400];
    private readonly (ushort Address, SidChip Chip)[] _sids;
    private byte _portDirection = 0x2F, _portData = 0x37;
    private bool _irqLine, _irqBeforeLastCycle;
    private bool _nmiLine, _nmiEdge, _nmiTakeable;

    public C64Machine(bool ntsc, IReadOnlyList<(ushort Address, SidChip Chip)> sids)
    {
        IsNtsc = ntsc;
        Clock = ntsc ? NtscClock : PalClock;
        Vic = new VicII(ntsc);
        Cia1 = new Cia6526(ntsc);
        Cia2 = new Cia6526(ntsc);
        _sids = [.. sids];
        foreach (var (_, chip) in _sids) chip.Now = () => Cycle;
        Cpu = new Cpu6510(this);
        BuildRom();
    }

    public bool IsNtsc { get; }

    /// <summary>CPU cycles per second.</summary>
    public double Clock { get; }

    public long Cycle { get; private set; }

    public Cpu6510 Cpu { get; }

    public VicII Vic { get; }

    public Cia6526 Cia1 { get; }

    public Cia6526 Cia2 { get; }

    public byte[] Ram => _ram;

    /// <summary>Microsoft BASIC is in the ROM areas (see <see cref="InstallBasic"/>).</summary>
    public bool HasBasic { get; private set; }

    /// <summary>
    /// BASIC called CHRIN since this was last cleared: its program has ended (BASIC waits for a command at READY)
    /// or asks for INPUT.
    /// </summary>
    public bool BasicWantsInput { get; set; }

    /// <summary>
    /// What BASIC printed (up to 4 KB), for tests and diagnostics: nothing shows it, but an error message ends up
    /// here.
    /// </summary>
    public System.Text.StringBuilder BasicOutput { get; } = new();

    private const ushort ChrinVector = 0xFFCF, ChroutVector = 0xFFD2;

    private static string PetsciiText(byte c) => c switch
    {
        13 => "\n",
        >= 32 and < 96 => ((char)c).ToString(),
        >= 193 and <= 218 => ((char)(c - 128)).ToString(),
        _ => "",
    };

    /// <summary>Called on every I/O write with the address and value (for tests and tracing).</summary>
    public Action<int, byte>? IoWritten { get; set; }

    // ---------------- Bus (each access is one cycle) ----------------

    public byte Read(ushort address)
    {
        Tick();
        while (Vic.StealsBus) Tick(); // a bad line: the CPU waits at its read
        // The KERNAL calls are taken when the CPU fetches the instruction there from the ROM (the fetch has just moved
        // PC past it), not when a program reads those bytes as data, say while copying the top of memory with the
        // ROM switched off.
        if (HasBasic && address >= 0xF000 && (Banks & 2) != 0 && (address == ScreenBusyFlag || Cpu.PC == (ushort)(address + 1)))
        {
            if (address == ChrinVector) BasicWantsInput = true;
            else if (address == ChroutVector)
            {
                if (BasicOutput.Length < 4096) BasicOutput.Append(PetsciiText(Cpu.A));
                ScreenOutput(Cpu.A);
            }
            else if (address == PlotVector) ScreenPlot();
            else if (address == ScreenBusyFlag) return ScreenBusy();
        }
        return Peek(address);
    }

    public void Write(ushort address, byte value)
    {
        Tick();
        Poke(address, value);
    }

    public bool IrqSampled => _irqBeforeLastCycle;

    public bool TakeNmi()
    {
        if (!_nmiTakeable) return false;
        _nmiTakeable = _nmiEdge = false;
        return true;
    }

    private void Tick()
    {
        Cycle++;
        _irqBeforeLastCycle = _irqLine;
        _nmiTakeable = _nmiEdge;
        Vic.Clock();
        Cia1.Clock();
        Cia2.Clock();
        _irqLine = Vic.Interrupt || Cia1.Interrupt;
        var nmi = Cia2.Interrupt;
        if (nmi && !_nmiLine) _nmiEdge = true; // NMI reacts to the falling edge only
        _nmiLine = nmi;
    }

    /// <summary>Runs the CPU until the cycle counter reaches <paramref name="cycle"/>.</summary>
    public void RunUntil(long cycle)
    {
        while (Cycle < cycle) Cpu.Step();
    }

    // ---------------- Memory map ----------------

    private int Banks => (_portData | ~_portDirection) & 7; // input lines are pulled up

    public byte Peek(int address)
    {
        address &= 0xFFFF;
        if (address == 0) return _portDirection;
        if (address == 1) return (byte)((_portData & _portDirection) | (~_portDirection & 0x17));
        var banks = Banks;
        switch (address >> 12)
        {
            case 0xA:
            case 0xB:
                return (banks & 3) == 3 ? _rom[address] : _ram[address];
            case 0xD:
                if ((banks & 3) == 0) return _ram[address];
                return (banks & 4) != 0 ? ReadIo(address) : (byte)0; // no character ROM: reads as 0
            case 0xE:
            case 0xF:
                return (banks & 2) != 0 ? _rom[address] : _ram[address];
            default:
                return _ram[address];
        }
    }

    public void Poke(int address, byte value)
    {
        address &= 0xFFFF;
        if (address == 0)
        {
            _portDirection = value;
            return;
        }
        if (address == 1)
        {
            _portData = value;
            return;
        }
        if (address >> 12 == 0xD && (Banks & 3) != 0 && (Banks & 4) != 0)
        {
            WriteIo(address, value);
            return;
        }
        _ram[address] = value; // writes to ROM areas land in the RAM below
    }

    private byte ReadIo(int address)
    {
        if (address < 0xD400) return Vic.Read(address);
        if (address < 0xD800 || address >= 0xDE00)
        {
            if (FindSid(address) is { } sid) return sid.Read(address);
            return address >= 0xDE00 ? (byte)0xFF : (byte)0; // open I/O area
        }
        if (address < 0xDC00) return (byte)(_colorRam[address & 0x3FF] | 0xF0);
        if (address < 0xDD00) return Cia1.Read(address);
        return Cia2.Read(address);
    }

    private void WriteIo(int address, byte value)
    {
        IoWritten?.Invoke(address, value);
        if (address < 0xD400) Vic.Write(address, value);
        else if (address < 0xD800 || address >= 0xDE00) FindSid(address)?.Write(address, value);
        else if (address < 0xDC00) _colorRam[address & 0x3FF] = (byte)(value & 0x0F);
        else if (address < 0xDD00) Cia1.Write(address, value);
        else Cia2.Write(address, value);
    }

    /// <summary>The SID at an address: an extra SID's own 32 bytes, else the first SID through its mirrors.</summary>
    private SidChip? FindSid(int address)
    {
        for (var i = 1; i < _sids.Length; i++)
            if (address >= _sids[i].Address && address < _sids[i].Address + 0x20) return _sids[i].Chip;
        return address < 0xD800 ? _sids[0].Chip : null;
    }

    // ---------------- Reset and ROM ----------------

    /// <summary>The state the KERNAL leaves after a reset, as far as SID tunes depend on it.</summary>
    public void Reset()
    {
        BasicWantsInput = false; // a song started again after BASIC reached READY sets BASIC up from cold
        Array.Clear(_ram);
        Array.Clear(_colorRam);
        Cycle = 0;
        Vic.Reset();
        Cia1.Reset(IsNtsc);
        Cia2.Reset(IsNtsc);
        foreach (var (_, chip) in _sids) chip.Reset();
        _portDirection = 0x2F;
        _portData = 0x37;
        _ram[0] = 0x2F;
        _ram[1] = 0x37;
        _irqLine = _irqBeforeLastCycle = _nmiLine = _nmiEdge = _nmiTakeable = false;

        _ram[0x02A6] = (byte)(IsNtsc ? 0 : 1); // PAL/NTSC flag
        _ram[0x00CB] = 0x40; // no key pressed
        SetVector(0x0314, 0xEA31); // IRQ
        SetVector(0x0316, 0xFE66); // BRK
        SetVector(0x0318, 0xFE47); // NMI
        if (HasBasic) ResetScreen(); // BASIC tunes may print, and read the screen back

        // CIA 1 timer A at 60 Hz with its interrupt on, as after a reset; CIA 2 ports select VIC bank 0.
        var latch = IsNtsc ? 0x4295 : 0x4025;
        Cia1.Write(0x04, (byte)latch);
        Cia1.Write(0x05, (byte)(latch >> 8));
        Cia1.Write(0x0D, 0x81);
        Cia1.Write(0x0E, 0x11);
        Cia2.Write(0x02, 0x3F);
        Cia2.Write(0x00, 0x17);
        Vic.Write(0x11, 0x1B);
        // ROM contents also in the RAM below, for tunes that bank the ROMs out but still use their vectors.
        Array.Copy(_rom, 0xA000, _ram, 0xA000, 0x2000);
        Array.Copy(_rom, 0xE000, _ram, 0xE000, 0x2000);
        Cpu.Reset(0xFCE2);
    }

    /// <summary>
    /// Puts Microsoft's 6502 BASIC 1.1 (MIT licence; built for this memory map by tools/msbasic) into the BASIC ROM
    /// area and its remainder at $E000, as the C64's own BASIC is split. Only for tunes with the BASIC flag: other
    /// tunes keep RTS there, since Microsoft's routines are not at the addresses of Commodore's.
    /// </summary>
    public void InstallBasic()
    {
        Resource("basic-c64.bin").CopyTo(_rom, 0xA000);
        Resource("basic-c64-e000.bin").CopyTo(_rom, 0xE000);
        var calls = Resource("basic-c64-calls.bin");
        _commodoreCalls = new ushort[0x2000];
        for (var i = 0; i + 3 < calls.Length; i += 4)
            _commodoreCalls[(calls[i] | calls[i + 1] << 8) - 0xA000] = (ushort)(calls[i + 2] | calls[i + 3] << 8);
        Cpu.Redirect = RedirectCall;
        HasBasic = true;
    }

    // Commodore's address of a BASIC routine ($A000-$BFFF) -> Microsoft's in this ROM, or 0 (tools/msbasic/build.py).
    private ushort[]? _commodoreCalls;

    /// <summary>
    /// Machine code in BASIC tunes calls routines of Commodore's BASIC by their address (JSR $AEFD to check for a
    /// comma after SYS, JSR $B7F7 for an address). Commodore's BASIC grew out of Microsoft's, so the same routines
    /// are in Microsoft's, elsewhere: a JSR or JMP from outside BASIC to such an address goes to Microsoft's
    /// routine. Calls from BASIC itself are its own and go where they say.
    /// </summary>
    private ushort RedirectCall(ushort at, ushort target)
    {
        if (target is < 0xA000 or >= 0xC000 || at is >= 0xA000 and < 0xC000 or >= 0xE000 and < 0xE800 || (Banks & 3) != 3)
            return target;
        var routine = _commodoreCalls![target - 0xA000];
        return routine != 0 ? routine : target;
    }

    private static byte[] Resource(string name)
    {
        using var stream = typeof(C64Machine).Assembly.GetManifestResourceStream(name)
            ?? throw new InvalidOperationException($"The embedded {name} is missing.");
        var data = new byte[stream.Length];
        stream.ReadExactly(data);
        return data;
    }

    private void SetVector(int at, int target)
    {
        _ram[at] = (byte)target;
        _ram[at + 1] = (byte)(target >> 8);
    }

    private void BuildRom()
    {
        Array.Fill(_rom, (byte)0x60, 0xA000, 0x6000); // RTS: an unsupported ROM call at least returns
        void Put(int at, params byte[] code) => code.CopyTo(_rom, at);

        // IRQ/BRK entry: save the registers, then through ($0316) for BRK or ($0314) for IRQ.
        Put(0xFF48, 0x48, 0x8A, 0x48, 0x98, 0x48, 0xBA, 0xBD, 0x04, 0x01, 0x29, 0x10, 0xF0, 0x03, 0x6C, 0x16, 0x03, 0x6C, 0x14, 0x03);
        // Default IRQ handler: count the jiffy clock at $A0-$A2 (high to low, as the KERNAL's UDTIM; TI in BASIC
        // and some tunes read it), acknowledge CIA 1, restore the registers, return.
        Put(0xEA31, 0xE6, 0xA2, 0xD0, 0x06, 0xE6, 0xA1, 0xD0, 0x02, 0xE6, 0xA0, 0x4C, 0x7E, 0xEA); // INC $A2/$A1/$A0, JMP $EA7E
        // $EA7B is where the KERNAL's handler scans the keyboard (JSR $EA87) before acknowledging CIA 1; tunes end
        // their own handlers there (JMP $EA7B). There is no keyboard: it goes straight on.
        Put(0xEA7B, 0xEA, 0xEA, 0xEA); // NOP NOP NOP
        Put(0xEA7E, 0xAD, 0x0D, 0xDC); // LDA $DC0D
        Put(0xEA81, 0x68, 0xA8, 0x68, 0xAA, 0x68, 0x40); // PLA TAY PLA TAX PLA RTI
        Put(0xFE66, 0x4C, 0x81, 0xEA); // BRK: just return
        // NMI entry: through ($0318); the default handler saves, acknowledges CIA 2 and returns.
        Put(0xFE43, 0x78, 0x6C, 0x18, 0x03); // SEI, JMP ($0318)
        Put(0xFE47, 0x48, 0x8A, 0x48, 0x98, 0x48, 0xAD, 0x0D, 0xDD, 0x4C, 0xBC, 0xFE); // PHA TXA PHA TYA PHA, LDA $DD0D, JMP $FEBC
        Put(0xFEBC, 0x68, 0xA8, 0x68, 0xAA, 0x68, 0x40);
        Put(0xFCE2, 0x4C, 0xE2, 0xFC); // reset: idle

        // The KERNAL calls BASIC uses that must return something (the rest of the jump table is RTS): CHRIN gives an
        // GETIN no key, STOP "not pressed" (Z=0). CHRIN waits, as a C64 waits for the keyboard (at READY, or at
        // INPUT), with interrupts on: a player installed in the IRQ plays on. CHROUT and PLOT are done by the screen
        // editor (C64Machine.Screen.cs) when the CPU reaches $FFD2 or $FFF0; CHROUT's code then loops for as long as
        // the editor's work takes on a C64, reading the editor's busy flag at $F0FF.
        Put(0xF000, 0x58, 0x4C, 0x01, 0xF0); // CHRIN: CLI, JMP *
        Put(0xF004, 0xA9, 0x00, 0x18, 0x60); // GETIN: LDA #0, CLC, RTS
        Put(0xF008, 0xA9, 0xFF, 0x60); // STOP: LDA #$FF (Z=0), RTS
        Put(0xF00C, 0x2C, 0xFF, 0xF0, 0x30, 0xFB, 0x18, 0x60); // CHROUT: BIT $F0FF, BMI back, CLC, RTS
        Put(0xFFF0, 0x18, 0x60); // PLOT: CLC, RTS
        // RESTOR: the KERNAL's default IRQ, BRK and NMI vectors again (BASIC tunes call it to stop their player).
        Put(0xFD15, 0xA9, 0x31, 0x8D, 0x14, 0x03, 0xA9, 0xEA, 0x8D, 0x15, 0x03, 0xA9, 0x66, 0x8D, 0x16, 0x03,
            0xA9, 0xFE, 0x8D, 0x17, 0x03, 0x8D, 0x19, 0x03, 0xA9, 0x47, 0x8D, 0x18, 0x03, 0x60);
        Put(0xFFCF, 0x4C, 0x00, 0xF0);
        Put(0xFFD2, 0x4C, 0x0C, 0xF0);
        Put(0xFFE1, 0x4C, 0x08, 0xF0);
        Put(0xFFE4, 0x4C, 0x04, 0xF0);
        Put(0xFFFA, 0x43, 0xFE, 0xE2, 0xFC, 0x48, 0xFF); // NMI, reset and IRQ vectors
    }
}
