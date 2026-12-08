// Part of PatternHawk's SID player. Copyright (c) 2026 Kjell Arne Brudvik (PatternHawk), MIT licence.
// Written for PatternHawk (not taken from cRSID, whose SID chip code lives in SidChip.cs and SidTables.cs).

namespace PatternHawk.Decoding.Sid;

/// <summary>
/// A MOS 6526 CIA as SID music uses it: timers A and B (continuous or one-shot, B counting A's underflows), the
/// interrupt register, and the time-of-day clock. The timers follow the chip's pipeline: a timer starts counting two
/// cycles after it is started, reloads from its latch on underflow, and the interrupt line follows the flag one cycle
/// later. Ports read back what is written (no keyboard or joystick: lines float high).
/// </summary>
internal sealed class Cia6526
{
    private const int TimerA = 0x01, TimerB = 0x02, Alarm = 0x04, IrqFlag = 0x80;

    private readonly byte[] _regs = new byte[16];
    private ushort _latchA = 0xFFFF, _latchB = 0xFFFF;
    private ushort _counterA = 0xFFFF, _counterB = 0xFFFF;
    private byte _cra, _crb;
    private int _startDelayA, _startDelayB; // cycles before a started timer counts
    private bool _loadA, _loadB; // a force-load waiting for the next cycle
    private byte _icrData; // interrupt sources that fired
    private byte _icrMask;
    private int _irqDelay; // cycles until the line follows a new interrupt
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
        _latchA = _latchB = _counterA = _counterB = 0xFFFF;
        _cra = _crb = 0;
        _startDelayA = _startDelayB = 0;
        _loadA = _loadB = false;
        _icrData = _icrMask = 0;
        _irqDelay = 0;
        Interrupt = false;
        CyclesPerTodTick = ntsc ? 1022727 / 60 : 985248 / 50;
        _todDivider = 0;
        Array.Clear(_tod);
        _tod[3] = 1; // 1:00:00.0 AM after reset
        _todStopped = false;
        _todLatched = false;
    }

    /// <summary>One clock cycle.</summary>
    public void Clock()
    {
        var underflowA = false;
        if (_loadA)
        {
            _loadA = false;
            _counterA = _latchA;
        }
        else if ((_cra & 0x21) == 0x01) // started, counting clock cycles
        {
            if (_startDelayA > 0) _startDelayA--;
            else if (_counterA == 0) underflowA = true;
            else _counterA--;
        }
        if (underflowA)
        {
            _counterA = _latchA;
            if ((_cra & 0x08) != 0) _cra &= 0xFE; // one-shot: stop
            Raise(TimerA);
        }

        if (_loadB)
        {
            _loadB = false;
            _counterB = _latchB;
        }
        else if ((_crb & 0x01) != 0)
        {
            var source = (_crb >> 5) & 3;
            var tick = source switch
            {
                0 => true, // clock cycles
                2 or 3 => underflowA, // timer A underflows (CNT is high: 3 acts as 2)
                _ => false, // CNT edges: nothing drives CNT
            };
            if (source == 0 && _startDelayB > 0)
            {
                _startDelayB--;
            }
            else if (tick)
            {
                if (_counterB == 0)
                {
                    _counterB = _latchB;
                    if ((_crb & 0x08) != 0) _crb &= 0xFE;
                    Raise(TimerB);
                }
                else
                {
                    _counterB--;
                }
            }
        }

        if (_irqDelay > 0 && --_irqDelay == 0) Interrupt = true;

        if (++_todDivider >= CyclesPerTodTick)
        {
            _todDivider = 0;
            TickTimeOfDay();
        }
    }

    private void Raise(int source)
    {
        _icrData |= (byte)source;
        if ((_icrMask & source) != 0 && (_icrData & IrqFlag) == 0)
        {
            _icrData |= IrqFlag;
            _irqDelay = 1;
        }
    }

    public byte Read(int reg)
    {
        reg &= 0x0F;
        switch (reg)
        {
            case 0x00: return (byte)(_regs[0] | ~_regs[2]); // port A: inputs float high
            case 0x01: return (byte)(_regs[1] | ~_regs[3]);
            case 0x04: return (byte)_counterA;
            case 0x05: return (byte)(_counterA >> 8);
            case 0x06: return (byte)_counterB;
            case 0x07: return (byte)(_counterB >> 8);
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
                var value = _icrData;
                _icrData = 0;
                _irqDelay = 0;
                Interrupt = false;
                return value;
            }
            case 0x0E: return (byte)(_cra & 0xEF);
            case 0x0F: return (byte)(_crb & 0xEF);
            default: return _regs[reg];
        }
    }

    public void Write(int reg, byte value)
    {
        reg &= 0x0F;
        _regs[reg] = value;
        switch (reg)
        {
            case 0x04: _latchA = (ushort)(_latchA & 0xFF00 | value); break;
            case 0x05:
                _latchA = (ushort)(_latchA & 0x00FF | value << 8);
                if ((_cra & 0x01) == 0) _loadA = true; // a stopped timer loads when its high byte is written
                break;
            case 0x06: _latchB = (ushort)(_latchB & 0xFF00 | value); break;
            case 0x07:
                _latchB = (ushort)(_latchB & 0x00FF | value << 8);
                if ((_crb & 0x01) == 0) _loadB = true;
                break;
            case 0x08: WriteTod(0, (byte)(value & 0x0F)); break;
            case 0x09: WriteTod(1, (byte)(value & 0x7F)); break;
            case 0x0A: WriteTod(2, (byte)(value & 0x7F)); break;
            case 0x0B: WriteTod(3, (byte)(value & 0x9F)); break;
            case 0x0D:
                if ((value & 0x80) != 0) _icrMask |= (byte)(value & 0x1F);
                else _icrMask &= (byte)~(value & 0x1F);
                // Enabling a source that has already fired raises the interrupt now.
                if ((_icrMask & _icrData & 0x1F) != 0 && (_icrData & IrqFlag) == 0)
                {
                    _icrData |= IrqFlag;
                    _irqDelay = 1;
                }
                break;
            case 0x0E:
                if ((value & 0x01) != 0 && (_cra & 0x01) == 0) _startDelayA = 2;
                if ((value & 0x10) != 0) _loadA = true;
                _cra = (byte)(value & 0xEF);
                _todTicksPerTenth = (value & 0x80) != 0 ? 5 : 6;
                break;
            case 0x0F:
                if ((value & 0x01) != 0 && (_crb & 0x01) == 0) _startDelayB = 2;
                if ((value & 0x10) != 0) _loadB = true;
                _crb = (byte)(value & 0xEF);
                break;
        }
    }

    // ---------------- Time of day ----------------

    private int _todTicks;

    private void WriteTod(int index, byte value)
    {
        if ((_crb & 0x80) != 0)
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
