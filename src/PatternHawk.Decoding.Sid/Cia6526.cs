// Part of PatternHawk's SID player. Copyright (c) 2026 Kjell Arne Brudvik (PatternHawk), MIT licence.
// Written for PatternHawk (not taken from cRSID, whose SID chip code lives in SidChip.cs and SidTables.cs).

namespace PatternHawk.Decoding.Sid;

/// <summary>
/// A MOS 6526 CIA (as the 8521 in later C64s) as SID music uses it: timers A and B, the interrupt control register,
/// the serial data register (which tunes use as an RTI placeholder), the time-of-day clock, and ports that read
/// back what is written (no keyboard or joystick: inputs float high).
/// <para>
/// The timers follow the chip's internal pipeline cycle by cycle, because RSID tunes depend on it: some jump into
/// the timer registers and execute the counter value as code to cancel interrupt jitter. A timer counts from the
/// third cycle after it is started; on underflow it reloads from the latch in the same cycle (so a CPU read never
/// sees 0 in continuous mode) and skips the next count, giving a period of latch + 1; a force load lands two cycles
/// after the write, a latch write to a stopped timer one cycle after. The interrupt flag and line follow in the
/// underflow cycle (the 8521's timing, sidplayfp's default); reading the ICR releases the line from the next cycle
/// and holds off a new interrupt for one cycle. Timing taken from the documented hardware behaviour (Wolfgang
/// Lorenz's CIA model and the behaviour sidplayfp implements); the code is PatternHawk's own.
/// </para>
/// </summary>
internal sealed class Cia6526
{
    private const int TimerAFlag = 0x01, TimerBFlag = 0x02, Alarm = 0x04, IrqFlag = 0x80;

    /// <summary>One 16-bit timer with the 6526's counting pipeline.</summary>
    private sealed class Timer
    {
        public ushort Latch = 0xFFFF;
        public ushort Counter = 0xFFFF;
        public byte Control; // CRA/CRB without the force-load strobe
        private bool _count2, _count3; // the pipeline: started → count2 → count3 (a count happens with count3)
        private int _loadIn; // cycles until a pending load reaches the counter (0: none)
        public bool LoadedThisCycle;

        public bool Started => (Control & 0x01) != 0;

        public void Reset()
        {
            Latch = Counter = 0xFFFF;
            Control = 0;
            _count2 = _count3 = false;
            _loadIn = 0;
            LoadedThisCycle = false;
        }

        /// <summary>One cycle. <paramref name="pulse"/>: this cycle counts (clock or cascade). Returns true on underflow.</summary>
        public bool Clock(bool pulse)
        {
            LoadedThisCycle = false;
            if (_count3) Counter--;
            var next = _count2;
            _count2 = Started && pulse;
            var underflow = false;
            if (Counter == 0 && next)
            {
                underflow = true;
                _loadIn = 1;
                if ((Control & 0x08) != 0)
                {
                    Control &= 0xFE; // one-shot: stops at the underflow
                    _count2 = false;
                }
            }
            if (_loadIn > 0 && --_loadIn == 0)
            {
                Counter = Latch;
                LoadedThisCycle = true;
                next = false; // the cycle after a load does not count
            }
            _count3 = next;
            return underflow;
        }

        /// <summary>A cascaded timer counts the pulse in the cycle after it: no start delay, no clock pipeline.</summary>
        public bool ClockCascade(bool pulse)
        {
            LoadedThisCycle = false;
            if (_count3) Counter--;
            var next = Started && pulse;
            var underflow = false;
            if (Counter == 0 && next)
            {
                underflow = true;
                _loadIn = 1;
                if ((Control & 0x08) != 0) Control &= 0xFE;
            }
            if (_loadIn > 0 && --_loadIn == 0)
            {
                Counter = Latch;
                LoadedThisCycle = true;
                next = false;
            }
            _count3 = next;
            return underflow;
        }

        public void WriteLatch(bool high, byte value)
        {
            Latch = high ? (ushort)(Latch & 0x00FF | value << 8) : (ushort)(Latch & 0xFF00 | value);
            if (LoadedThisCycle) Counter = Latch; // written while the counter loads: the new value goes straight in
            else if (high && !Started && _loadIn == 0) _loadIn = 1; // a stopped timer loads one cycle later
        }

        public void WriteControl(byte value)
        {
            if ((value & 0x10) != 0) _loadIn = 2; // force load: two cycles later
            Control = (byte)(value & 0xEF);
        }
    }

    private readonly byte[] _regs = new byte[16];
    private readonly Timer _a = new(), _b = new();
    private bool _underflowAPrevious; // timer A's underflow last cycle: timer B's cascade pulse
    private byte _icrData; // interrupt sources that fired, bit 7 when the line is asserted
    private byte _icrMask;
    private int _irqDelay; // cycles until the line goes low
    private bool _readHoldoff; // the cycle after an ICR read asserts nothing
    private int _todDivider;
    private int _todTicksPerTenth = 5;
    private readonly byte[] _tod = new byte[4]; // tenths, seconds, minutes, hours (BCD, bit 7 of hours: PM)
    private readonly byte[] _todLatch = new byte[4];
    private readonly byte[] _alarm = new byte[4];
    private bool _todLatched;
    private bool _todStopped;

    public Cia6526(bool ntsc) => Reset(ntsc);

    /// <summary>The CIA's interrupt output (IRQ for CIA 1, NMI for CIA 2).</summary>
    public bool Interrupt { get; private set; }

    /// <summary>The 50/60 Hz mains rate the time-of-day clock is driven by, as cycles per tick.</summary>
    public int CyclesPerTodTick { get; private set; }

    public void Reset(bool ntsc)
    {
        Array.Clear(_regs);
        _a.Reset();
        _b.Reset();
        _underflowAPrevious = false;
        _icrData = _icrMask = 0;
        _irqDelay = 0;
        _readHoldoff = false;
        Interrupt = false;
        CyclesPerTodTick = ntsc ? 1022727 / 60 : 985248 / 50;
        _todDivider = 0;
        Array.Clear(_tod);
        _tod[3] = 1; // 1:00:00.0 AM after reset
        _todStopped = false;
        _todLatched = false;
        Array.Clear(_todLatch);
        Array.Clear(_alarm);
        _todTicks = 0;
        _todTicksPerTenth = 5;
    }

    /// <summary>One clock cycle (the first half of the cycle: the CPU's access in it sees the result).</summary>
    public void Clock()
    {
        var holdoff = _readHoldoff;
        _readHoldoff = false;

        var underflowA = _a.Clock(pulse: (_a.Control & 0x20) == 0); // CNT counting: nothing drives CNT
        var bMode = (_b.Control >> 5) & 3;
        var underflowB = bMode switch
        {
            0 => _b.Clock(pulse: true),
            2 or 3 => _b.ClockCascade(_underflowAPrevious), // timer A's underflows (CNT is high, so 3 acts as 2)
            _ => _b.Clock(pulse: false), // CNT edges: nothing drives CNT
        };
        _underflowAPrevious = underflowA;
        if (underflowA) Raise(TimerAFlag, holdoff);
        if (underflowB) Raise(TimerBFlag, holdoff);

        if (_irqDelay > 0 && --_irqDelay == 0)
        {
            _icrData |= IrqFlag;
            Interrupt = true;
        }

        if (++_todDivider >= CyclesPerTodTick)
        {
            _todDivider = 0;
            TickTimeOfDay();
        }
    }

    private void Raise(int source, bool holdoff = false)
    {
        _icrData |= (byte)source;
        if ((_icrMask & source) != 0 && (_icrData & IrqFlag) == 0 && _irqDelay == 0)
            _irqDelay = holdoff ? 2 : 1; // 1: this very cycle (Clock counts it down at once)
    }

    public byte Read(int reg)
    {
        reg &= 0x0F;
        switch (reg)
        {
            case 0x00: return (byte)(_regs[0] | ~_regs[2]); // port A: inputs float high
            case 0x01: return (byte)(_regs[1] | ~_regs[3]);
            case 0x04: return (byte)_a.Counter;
            case 0x05: return (byte)(_a.Counter >> 8);
            case 0x06: return (byte)_b.Counter;
            case 0x07: return (byte)(_b.Counter >> 8);
            case 0x08:
            {
                var value = _todLatched ? _todLatch[0] : _tod[0];
                _todLatched = false; // reading tenths releases the latch
                return value;
            }
            case 0x09: return _todLatched ? _todLatch[1] : _tod[1];
            case 0x0A: return _todLatched ? _todLatch[2] : _tod[2];
            case 0x0B:
                // Reading hours freezes the readout until tenths are read.
                Array.Copy(_tod, _todLatch, 4);
                _todLatched = true;
                return _todLatch[3];
            case 0x0D:
            {
                // An interrupt due this cycle is already in the flags (8521); the read clears them, releases the
                // line from the next cycle on, and nothing is asserted in that next cycle.
                if (_irqDelay == 1)
                {
                    _icrData |= IrqFlag;
                    _irqDelay = 0;
                }
                var value = _icrData;
                _icrData = 0;
                _irqDelay = 0;
                Interrupt = false;
                _readHoldoff = true;
                return value;
            }
            case 0x0E: return _a.Control;
            case 0x0F: return _b.Control;
            default: return _regs[reg]; // includes the serial data register, which reads back what was written
        }
    }

    public void Write(int reg, byte value)
    {
        reg &= 0x0F;
        _regs[reg] = value;
        switch (reg)
        {
            case 0x04: _a.WriteLatch(false, value); break;
            case 0x05: _a.WriteLatch(true, value); break;
            case 0x06: _b.WriteLatch(false, value); break;
            case 0x07: _b.WriteLatch(true, value); break;
            case 0x08: WriteTod(0, (byte)(value & 0x0F)); break;
            case 0x09: WriteTod(1, (byte)(value & 0x7F)); break;
            case 0x0A: WriteTod(2, (byte)(value & 0x7F)); break;
            case 0x0B: WriteTod(3, (byte)(value & 0x9F)); break;
            case 0x0D:
                if ((value & 0x80) != 0) _icrMask |= (byte)(value & 0x1F);
                else _icrMask &= (byte)~(value & 0x1F);
                // Enabling a source that has already fired asserts the line in the next cycle (8521).
                if ((_icrMask & _icrData & 0x1F) != 0 && (_icrData & IrqFlag) == 0 && _irqDelay == 0 && !_readHoldoff)
                    _irqDelay = 1; // counted down in the next cycle's Clock
                break;
            case 0x0E:
                _a.WriteControl(value);
                _todTicksPerTenth = (value & 0x80) != 0 ? 5 : 6;
                break;
            case 0x0F: _b.WriteControl(value); break;
        }
    }

    // ---------------- Time of day ----------------

    private int _todTicks;

    private void WriteTod(int index, byte value)
    {
        if ((_b.Control & 0x80) != 0)
        {
            _alarm[index] = value; // CRB bit 7: writes set the alarm
            return;
        }
        _tod[index] = value;
        if (index == 3) _todStopped = true; // writing hours stops the clock until tenths are written
        else if (index == 0) _todStopped = false;
    }

    private void TickTimeOfDay()
    {
        if (_todStopped) return;
        if (++_todTicks < _todTicksPerTenth) return;
        _todTicks = 0;
        if (BcdIncrement(ref _tod[0], 0x09))
            if (BcdIncrement(ref _tod[1], 0x59))
                if (BcdIncrement(ref _tod[2], 0x59))
                {
                    var pm = _tod[3] & 0x80;
                    var hour = _tod[3] & 0x1F;
                    hour = hour == 0x12 ? 0x01 : hour == 0x09 ? 0x10 : hour + 1;
                    if (hour == 0x12) pm ^= 0x80;
                    _tod[3] = (byte)(pm | hour);
                }
        if (_tod.AsSpan().SequenceEqual(_alarm)) Raise(Alarm);
    }

    /// <summary>Adds one to a BCD value; past <paramref name="max"/> it wraps to 0 and returns true (carry).</summary>
    private static bool BcdIncrement(ref byte value, byte max)
    {
        if (value >= max)
        {
            value = 0;
            return true;
        }
        value = (byte)((value & 0x0F) == 9 ? (value & 0xF0) + 0x10 : value + 1);
        return false;
    }
}
