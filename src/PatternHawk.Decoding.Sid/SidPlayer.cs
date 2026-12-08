// Part of PatternHawk's SID player. Copyright (c) 2026 Kjell Arne Brudvik (PatternHawk), MIT licence.
// Written for PatternHawk (not taken from cRSID, whose SID chip code lives in SidChip.cs and SidTables.cs).

namespace PatternHawk.Decoding.Sid;

/// <summary>
/// Plays one song of a SID file on <see cref="C64Machine"/>. A PSID gets a small driver that calls init, then calls
/// play from a raster or CIA timer interrupt as the header asks; an RSID starts at init on a freshly reset machine
/// and runs itself, as on a real C64. An RSID with the BASIC flag has its BASIC program run: PatternHawk's addition,
/// since sidplayfp and other players need Commodore's BASIC ROM for that. It runs on Microsoft's 6502 BASIC 1.1,
/// started from cold as on a switched-on C64 and then told to RUN the program (see tools/msbasic). Output is stereo:
/// with several SIDs, each goes to the side the file gives it.
/// </summary>
internal sealed class SidPlayer
{
    private const float Gain = 255f * 15 / 4096 / 32768; // From cRSID (audio.c): main volume and fade scaling, to ±1.0

    private readonly SidTune _tune;
    private readonly SidChip[] _chips;
    private readonly SidChannel[] _channels;
    private readonly C64Machine _machine;
    private readonly int _sampleRate;
    private readonly double _cyclesPerSample;
    private double _cycleTarget;
    private readonly float _dcPole; // the output capacitor: a high-pass at about 16 Hz
    private float _dcInL, _dcOutL, _dcInR, _dcOutR;
    private long _startCycle;

    public SidPlayer(SidTune tune, int sampleRate)
    {
        _tune = tune;
        _sampleRate = sampleRate;
        var ntsc = tune.IsNtsc;
        var clock = ntsc ? C64Machine.NtscClock : C64Machine.PalClock;
        int[] attenuations = [0, 26, 43, 137, 200]; // From cRSID (C64.c): more SIDs, more headroom
        var attenuation = attenuations[Math.Min(tune.Chips.Count, 4)];
        _chips = tune.Chips.Select(c => new SidChip(c.Model, sampleRate, clock, attenuation)).ToArray();
        _channels = tune.Chips.Count == 1 ? [SidChannel.Both] : tune.Chips.Select(c => c.Channel).ToArray();
        _machine = new C64Machine(ntsc, tune.Chips.Select((c, i) => (c.Address, _chips[i])).ToList());
        if (tune.IsRsid && tune.NeedsBasic) _machine.InstallBasic();
        _cyclesPerSample = clock / sampleRate;
        _dcPole = (float)Math.Exp(-2 * Math.PI * 16 / sampleRate);
    }

    public int Song { get; private set; }

    public C64Machine Machine => _machine;

    public int SampleRate => _sampleRate;

    public int Voices => _chips.Length * 3;

    /// <summary>
    /// A BASIC tune is over: its program has ended (BASIC waits for a line at READY, or for INPUT, which would wait
    /// for a key for ever) and left the KERNAL's own interrupt handlers in place. Many programs install a player in the IRQ (or NMI)
    /// and then end, or even stop with an error, as some in HVSC do: on a C64 the music plays on at READY, so it does
    /// here.
    /// </summary>
    public bool ProgramEnded
    {
        get
        {
            if (!_machine.HasBasic || !_machine.BasicWantsInput) return false;
            var ram = _machine.Ram;
            return (ram[0x0314] | ram[0x0315] << 8) == 0xEA31 && (ram[0x0318] | ram[0x0319] << 8) == 0xFE47;
        }
    }

    /// <summary>Every SID is silent (see <see cref="SidChip.IsSilent"/>).</summary>
    public bool IsSilent => _chips.All(c => c.IsSilent);

    /// <summary>Time since the song started.</summary>
    public TimeSpan Elapsed => TimeSpan.FromSeconds((_machine.Cycle - _startCycle) / _machine.Clock);

    public void SetMuted(int voice, bool muted)
    {
        if (voice >= 0 && voice < Voices) _chips[voice / 3].SetMuted(voice % 3, muted);
    }

    public float VoiceLevel(int voice) => voice >= 0 && voice < Voices ? _chips[voice / 3].VoiceLevel(voice % 3) : 0;

    /// <summary>Resets the machine and starts a song (0-based).</summary>
    public void Start(int song)
    {
        Song = song;
        _machine.Reset();
        var ram = _machine.Ram;
        if (_machine.HasBasic) ColdStartBasic(); // before loading: BASIC's start-up writes over its memory
        _tune.Program.AsSpan(0, Math.Min(_tune.Program.Length, 0x10000 - _tune.LoadAddress)).CopyTo(ram.AsSpan(_tune.LoadAddress));
        if (_machine.HasBasic) RunBasic(song);
        else if (_tune.IsRsid) StartRsid(song);
        else StartPsid(song);
        _startCycle = _machine.Cycle;
        _cycleTarget = _machine.Cycle;
    }

    /// <summary>Plays <paramref name="frames"/> stereo frames into the buffer.</summary>
    public void Render(Span<float> interleavedStereo, int frames)
    {
        for (var f = 0; f < frames; f++)
        {
            _cycleTarget += _cyclesPerSample;
            _machine.RunUntil((long)_cycleTarget);
            int left = 0, right = 0;
            for (var c = 0; c < _chips.Length; c++)
            {
                var s = _chips[c].TakeSample();
                switch (_channels[c])
                {
                    case SidChannel.Left: left += s; break;
                    case SidChannel.Right: right += s; break;
                    default:
                        left += s;
                        right += s;
                        break;
                }
            }
            // PatternHawk: the C64's audio output goes through a capacitor, a high-pass at about 16 Hz. It removes the
            // DC the SID mixes in (SidChip's MixerDc, adaptation 2 there) while keeping what changes in it, which is how
            // $D418 digis are heard. cRSID has no such stage and leaves a DC offset in its output; with it, the
            // corpus comparison found the strongest component of several tunes at 0 Hz instead of their notes.
            var l = left * Gain;
            var r = right * Gain;
            _dcOutL = l - _dcInL + _dcPole * _dcOutL;
            _dcInL = l;
            _dcOutR = r - _dcInR + _dcPole * _dcOutR;
            _dcInR = r;
            interleavedStereo[f * 2] = Math.Clamp(_dcOutL, -1f, 1f);
            interleavedStereo[f * 2 + 1] = Math.Clamp(_dcOutR, -1f, 1f);
        }
    }

    /// <summary>Runs the song on without sound until <paramref name="elapsed"/> (for seeking forward).</summary>
    public void SkipTo(TimeSpan elapsed)
    {
        var target = _startCycle + (long)(elapsed.TotalSeconds * _machine.Clock);
        // A sample's worth at a time, so the SIDs' sample sums and filters stay as when playing.
        while (_machine.Cycle < target)
        {
            _cycleTarget += _cyclesPerSample;
            _machine.RunUntil((long)_cycleTarget);
            foreach (var chip in _chips) chip.TakeSample();
        }
    }

    // ---------------- RSID ----------------

    /// <summary>
    /// RSID: init is entered as if called by JSR, with interrupts on and the KERNAL's 60 Hz timer interrupt running
    /// (<see cref="C64Machine.Reset"/>). Should it return, it returns to an idle loop (JMP *) in a page the tune does
    /// not load into (<see cref="DriverAddress"/>), where sidplayfp's driver also waits. PatternHawk used to return to
    /// the KERNAL's reset loop at $FCE2, but tunes that bank the KERNAL out and copy code under it (HVSC's Hot Rod by
    /// Jeroen Tel, Red October by King Fisher) then returned into their own code and stopped.
    /// </summary>
    private void StartRsid(int song)
    {
        var cpu = _machine.Cpu;
        var ram = _machine.Ram;
        var idle = DriverAddress();
        ram[idle] = 0x4C; // JMP idle
        ram[idle + 1] = (byte)idle;
        ram[idle + 2] = (byte)(idle >> 8);
        var returnTo = idle - 1;
        ram[0x01FF] = (byte)(returnTo >> 8);
        ram[0x01FE] = (byte)returnTo;
        cpu.S = 0xFD;
        cpu.A = (byte)song;
        cpu.P &= unchecked((byte)~0x04); // CLI
        cpu.PC = _tune.InitAddress;
    }

    // ---------------- BASIC tunes ----------------

    // Addresses in the BASIC build (tools/msbasic/entry.json; a test checks them); zero page from $14 up is as in
    // C64 BASIC V2.
    internal const ushort BasicInit = 0xE13E, BasicRun = 0xE251;
    private const int VarTab = 0x2D, FreTop = 0x33, MemSiz = 0x37, SongNumber = 0x030C;

    /// <summary>
    /// Starts BASIC from cold, as when a C64 is switched on, and runs it until it waits for its first command at
    /// READY (a second or so of machine time, not counted as song time).
    /// </summary>
    private void ColdStartBasic()
    {
        var cpu = _machine.Cpu;
        cpu.PC = BasicInit;
        for (var i = 0; i < 5_000_000 && !_machine.BasicWantsInput; i++) cpu.Step();
        if (!_machine.BasicWantsInput) throw new InvalidOperationException("BASIC did not start.");
        // Microsoft's start-up tests memory by writing to it and leaves a pattern behind; Commodore's restores what
        // was there. Clear BASIC's memory, as after power-on: some files in HVSC lack the two zero bytes that end a
        // program, and relinking it then runs on through the pattern.
        Array.Clear(_machine.Ram, 0x0800, 0xA000 - 0x0800);
        // The SID chips queued that second of silence while catching up; the song starts after it.
        foreach (var chip in _chips) chip.Reset();
    }

    /// <summary>
    /// Runs the BASIC program as the SID file format asks for tunes with the BASIC flag: the song number (0 for the
    /// first) in $030C, then RUN. Memory ends at $A000 as on a C64; the program's end is where the file's data ends.
    /// </summary>
    private void RunBasic(int song)
    {
        var ram = _machine.Ram;
        void Word(int at, int value)
        {
            ram[at] = (byte)value;
            ram[at + 1] = (byte)(value >> 8);
        }
        Word(MemSiz, 0xA000);
        Word(FreTop, 0xA000);
        Word(VarTab, Math.Min(_tune.EndAddress, 0x9FFF));
        ram[SongNumber] = (byte)song;
        _machine.BasicWantsInput = false;
        _machine.BasicOutput.Clear();
        var cpu = _machine.Cpu;
        cpu.P &= unchecked((byte)~0x0C); // interrupts on (the KERNAL's 60 Hz interrupt runs under BASIC), decimal off
        cpu.PC = BasicRun;
    }

    // ---------------- PSID ----------------

    /// <summary>The $01 value a routine needs: the ROMs it would hide banked out, I/O kept when possible.</summary>
    private static byte BankFor(int address) => address switch
    {
        < 0xA000 => 0x37,
        < 0xD000 => 0x36,
        < 0xE000 => 0x34,
        _ => 0x35,
    };

    private void StartPsid(int song)
    {
        var driver = DriverAddress();
        var code = BuildPsidDriver(driver, song);
        if (code.Length > 0xC0) throw new InvalidOperationException("The PSID driver grew past its space.");
        code.CopyTo(_machine.Ram, driver);
        var cpu = _machine.Cpu;
        cpu.S = 0xFF;
        cpu.P |= 0x04;
        cpu.PC = (ushort)driver;
    }

    /// <summary>
    /// Where the driver goes, as the PSID format describes it: the pages the file names as free, when they are free
    /// RAM; else the start of the largest run of pages the tune does not load into, among $04-$9F and $C0-$CF (page
    /// zero to $03FF is the tune's to use: many clear the cassette buffer at $0334, and $A000-$BFFF and $D000-$FFFF
    /// are the ROMs and I/O). Only when there is no such page (or the file says there is none, $FF) does it go into
    /// the cassette buffer or a smaller gap; a tune that leaves no room at all cannot be played (as on sidplayfp).
    /// </summary>
    private int DriverAddress()
    {
        const int size = 0xC0; // the driver is about 130 bytes
        bool Free(int at) => at + size <= _tune.LoadAddress || at >= _tune.EndAddress;
        // RAM the CPU sees with the bank the driver runs in: not page zero to $03FF (the tune's and the KERNAL's),
        // not BASIC, I/O or the KERNAL, where the ROM is read instead.
        static bool InRam(int page) => page is >= 0x04 and < 0xA0 or >= 0xC0 and < 0xD0;
        bool PageOutsideTune(int page) => (page + 1) << 8 <= _tune.LoadAddress || page << 8 >= _tune.EndAddress;
        if (_tune.RelocStartPage is not (0 or 0xFF) && _tune.RelocPages > 0)
        {
            // The file's free pages, when they are such pages: a damaged header is not trusted with the tune's code.
            var first = _tune.RelocStartPage;
            var last = first + _tune.RelocPages - 1;
            if (last <= 0xFF && Enumerable.Range(first, last - first + 1).All(p => InRam(p) && PageOutsideTune(p)))
                return first << 8;
        }
        if (_tune.RelocStartPage != 0xFF)
        {
            int bestStart = 0, bestLength = 0, start = -1;
            for (var page = 0x04; page <= 0xD0; page++)
            {
                var usable = InRam(page) && PageOutsideTune(page);
                if (usable && start < 0) start = page;
                if (!usable && start >= 0)
                {
                    if (page - start > bestLength) (bestStart, bestLength) = (start, page - start);
                    start = -1;
                }
            }
            if (bestLength > 0) return bestStart << 8;
        }
        if (Free(0x0334)) return 0x0334;
        // No free page: the driver fits in a smaller gap next to the tune, if there is one in RAM the CPU can run.
        foreach (var at in new[] { _tune.EndAddress, _tune.LoadAddress - size, 0x0200, 0xC000 })
            if (at >= 0x0200 && Free(at) && (at + size <= 0xA000 || at >= 0xC000 && at + size <= 0xD000))
                return at;
        throw new FormatException("The tune leaves no memory free for the player.");
    }

    /// <summary>
    /// The PSID driver: set the bank, LDA song, JSR init; then, when there is a play routine, an interrupt (VIC raster
    /// once a frame, or CIA 1 timer A at the rate init set, PAL/NTSC 60 Hz by default) whose handler acknowledges it
    /// and calls play with play's bank. The handler is reached both through the KERNAL ($0314) and directly ($FFFE),
    /// whichever the bank at that moment uses. Then CLI and wait.
    /// </summary>
    private byte[] BuildPsidDriver(int at, int song)
    {
        var a = new Asm(at);
        a.Op(0x78); // SEI
        a.Op(0xA9, BankFor(_tune.InitAddress)); a.Op(0x85, 0x01); // LDA #bank; STA $01
        a.Op(0xA9, (byte)song); // LDA #song
        a.Op(0xA2, 0x00); a.Op(0xA0, 0x00); // LDX #0; LDY #0
        a.Abs(0x20, _tune.InitAddress); // JSR init
        a.Op(0x78); // SEI (init may have left interrupts on)
        int handlerPatchKernal = 0, handlerPatchHw = 0, loopAt;
        if (_tune.PlayAddress != 0)
        {
            a.Op(0xA9, 0x35); a.Op(0x85, 0x01); // I/O in for the set-up
            if (_tune.IsCiaTimed(song))
            {
                a.Op(0xA9, 0x00); a.Abs(0x8D, 0xD01A); // VIC interrupts off
                a.Op(0xA9, 0x81); a.Abs(0x8D, 0xDC0D); // CIA 1 timer A interrupt on
                a.Abs(0xAD, 0xDC0E); a.Op(0x29, 0x80); a.Op(0x09, 0x11); a.Abs(0x8D, 0xDC0E); // start, load latch
            }
            else
            {
                a.Op(0xA9, 0x7F); a.Abs(0x8D, 0xDC0D); a.Abs(0xAD, 0xDC0D); // CIA 1 interrupts off, flags cleared
                a.Abs(0xAD, 0xD011); a.Op(0x29, 0x7F); a.Abs(0x8D, 0xD011); // raster line high bit 0
                a.Op(0xA9, 0x00); a.Abs(0x8D, 0xD012); // raster interrupt on line 0
                a.Op(0xA9, 0x0F); a.Abs(0x8D, 0xD019); // clear pending
                a.Op(0xA9, 0x01); a.Abs(0x8D, 0xD01A); // raster interrupt on
            }
            a.Op(0xA9, 0x00); handlerPatchKernal = a.Here - 1; a.Abs(0x8D, 0x0314);
            a.Op(0xA9, 0x00); a.Abs(0x8D, 0x0315);
            a.Op(0xA9, 0x00); handlerPatchHw = a.Here - 1; a.Abs(0x8D, 0xFFFE); // RAM under the KERNAL
            a.Op(0xA9, 0x00); a.Abs(0x8D, 0xFFFF);
            a.Op(0xA9, BankFor(_tune.PlayAddress)); a.Op(0x85, 0x01);
        }
        a.Op(0x58); // CLI
        loopAt = a.Here;
        a.Abs(0x4C, loopAt); // JMP *

        if (_tune.PlayAddress != 0)
        {
            var kernalEntry = a.Here; // the KERNAL has pushed A, X, Y
            var common = kernalEntry + 3 + 5;
            a.Abs(0x4C, common);
            var hwEntry = a.Here;
            a.Op(0x48); a.Op(0x8A); a.Op(0x48); a.Op(0x98); a.Op(0x48); // PHA TXA PHA TYA PHA
            a.Op(0xA5, 0x01); a.Op(0x48); // save the bank
            a.Op(0xA9, 0x35); a.Op(0x85, 0x01);
            a.Op(0xA9, 0x0F); a.Abs(0x8D, 0xD019); // acknowledge VIC
            a.Abs(0xAD, 0xDC0D); // acknowledge CIA 1
            a.Op(0xA9, BankFor(_tune.PlayAddress)); a.Op(0x85, 0x01);
            a.Abs(0x20, _tune.PlayAddress); // JSR play
            a.Op(0x68); a.Op(0x85, 0x01); // restore the bank
            a.Op(0x68); a.Op(0xA8); a.Op(0x68); a.Op(0xAA); a.Op(0x68); a.Op(0x40); // PLA TAY PLA TAX PLA RTI

            // Fill in the vectors: KERNAL entry, and the hardware entry that saves the registers itself.
            a.Patch(handlerPatchKernal, (byte)kernalEntry);
            a.Patch(handlerPatchKernal + 5, (byte)(kernalEntry >> 8));
            a.Patch(handlerPatchHw, (byte)hwEntry);
            a.Patch(handlerPatchHw + 5, (byte)(hwEntry >> 8));
            if (common != hwEntry + 5) throw new InvalidOperationException("PSID driver layout changed.");
        }
        return a.Bytes;
    }

    /// <summary>A tiny 6502 code builder.</summary>
    private sealed class Asm(int origin)
    {
        private readonly List<byte> _bytes = [];

        public int Here => origin + _bytes.Count;

        public byte[] Bytes => [.. _bytes];

        public void Op(byte opcode, params byte[] operand)
        {
            _bytes.Add(opcode);
            _bytes.AddRange(operand);
        }

        public void Abs(byte opcode, int address) => Op(opcode, (byte)address, (byte)(address >> 8));

        public void Patch(int address, byte value) => _bytes[address - origin] = value;
    }
}
