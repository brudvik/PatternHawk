// Part of PatternHawk's SID player. Copyright (c) 2026 Kjell Arne Brudvik (PatternHawk), MIT licence.
// Written for PatternHawk (not taken from cRSID, whose SID chip code lives in SidChip.cs and SidTables.cs).

namespace PatternHawk.Decoding.Sid;

/// <summary>
/// The VIC-II as far as music cares: the raster beam (63 cycles × 312 lines on PAL, 65 × 263 on NTSC), the raster
/// interrupt, and the bad lines that stop the CPU for 40 cycles while the screen is on. Nothing is drawn.
/// </summary>
internal sealed class VicII
{
    private readonly byte[] _regs = new byte[0x40];
    private int _cycle; // 0-based cycle in the line
    private int _line;
    private int _compareLine;
    private byte _irqFlags; // $D019 bits 0..3
    private byte _irqMask; // $D01A
    private bool _denLatched; // display enabled at line $30: bad lines happen this frame
    private bool _badLine;

    public VicII(bool ntsc)
    {
        CyclesPerLine = ntsc ? 65 : 63;
        Lines = ntsc ? 263 : 312;
        Reset();
    }

    public int CyclesPerLine { get; }

    public int Lines { get; }

    public int CyclesPerFrame => CyclesPerLine * Lines;

    /// <summary>The VIC's IRQ output.</summary>
    public bool Interrupt => (_irqFlags & _irqMask & 0x0F) != 0;

    /// <summary>The VIC holds the bus (BA low): the CPU stops at its next read.</summary>
    public bool StealsBus { get; private set; }

    public void Reset()
    {
        Array.Clear(_regs);
        _cycle = 0;
        _line = 0;
        _compareLine = 0;
        _irqFlags = 0;
        _irqMask = 0;
        _regs[0x11] = 0x1B; // screen on, 25 rows, as the KERNAL leaves it
        _denLatched = false;
        _badLine = false;
        StealsBus = false;
    }

    /// <summary>One clock cycle.</summary>
    public void Clock()
    {
        if (++_cycle >= CyclesPerLine)
        {
            _cycle = 0;
            if (++_line >= Lines) _line = 0;
            if (_line == 0x30) _denLatched = (_regs[0x11] & 0x10) != 0;
            // Line 0's compare happens one cycle later than the others.
            if (_line != 0 && _line == _compareLine) _irqFlags |= 0x01;
        }
        else if (_cycle == 1 && _line == 0 && _compareLine == 0)
        {
            _irqFlags |= 0x01;
        }

        if (_cycle == 0)
            _badLine = _denLatched && _line is >= 0x30 and <= 0xF7 && (_line & 7) == (_regs[0x11] & 7);
        // BA goes low three cycles before the 40 character fetches: cycles 12..54 of the line counted from 1 as in
        // the VIC-II documentation, 11..53 here, where 0 is the cycle the raster line changes.
        StealsBus = _badLine && _cycle is >= 11 and <= 53;
    }

    public byte Read(int reg)
    {
        reg &= 0x3F;
        return reg switch
        {
            0x11 => (byte)(_regs[0x11] & 0x7F | (_line & 0x100) >> 1),
            0x12 => (byte)_line,
            0x19 => (byte)(_irqFlags | 0x70 | (Interrupt ? 0x80 : 0)),
            0x1A => (byte)(_irqMask | 0xF0),
            0x1E or 0x1F => 0, // no sprites, so no collisions
            >= 0x2F => 0xFF,
            _ => _regs[reg],
        };
    }

    public void Write(int reg, byte value)
    {
        reg &= 0x3F;
        _regs[reg] = value;
        switch (reg)
        {
            case 0x11:
            case 0x12:
            {
                var before = _compareLine;
                _compareLine = (_regs[0x12] | (_regs[0x11] & 0x80) << 1);
                // Moving the compare line onto the current line raises the interrupt at once.
                if (_compareLine != before && _compareLine == _line) _irqFlags |= 0x01;
                if (reg == 0x11 && _line == 0x30 && (value & 0x10) != 0) _denLatched = true;
                if (_cycle < 11 || _cycle > 53)
                    _badLine = _denLatched && _line is >= 0x30 and <= 0xF7 && (_line & 7) == (_regs[0x11] & 7);
                break;
            }
            case 0x19: _irqFlags &= (byte)~(value & 0x0F); break; // writing 1s acknowledges
            case 0x1A: _irqMask = (byte)(value & 0x0F); break;
        }
    }
}
