// Part of PatternHawk's SID player. Copyright (c) 2026 Kjell Arne Brudvik (PatternHawk), MIT licence.
// Written for PatternHawk: no Commodore code. It does what the C64's screen editor is documented to do, as far as
// BASIC tunes need it.

namespace PatternHawk.Decoding.Sid;

/// <summary>
/// A small screen editor behind CHROUT ($FFD2) and PLOT ($FFF0), for tunes written in BASIC. Some of them PRINT to
/// the screen and PEEK the characters back as notes, or move the screen to $D400 (POKE 648,212) so that PRINT writes
/// straight into the SID. So characters go where the C64's editor puts them: PETSCII turned into screen codes,
/// reverse, colours into colour RAM, cursor keys, HOME and CLR, quote and insert mode, scrolling at the bottom.
/// The cursor lives where the KERNAL keeps it (row $D6, column $D3, reverse $C7, quote $D4, inserts $D8, colour
/// $0286, screen page $0288), so programs that POKE or PEEK those work. Simplified: lines are 40 columns, without
/// the C64's linking of two screen lines into one 80-column line.
/// </summary>
internal sealed partial class C64Machine
{
    private const int ScreenLine = 0xD1, Column = 0xD3, QuoteMode = 0xD4, InsertCount = 0xD8, Row = 0xD6,
        Reverse = 0xC7, ColourPointer = 0xF3, CurrentColour = 0x0286, ScreenPage = 0x0288;
    private const ushort PlotVector = 0xFFF0, ScreenBusyFlag = 0xF0FF;
    private const int BusyLoopCycles = 7; // BIT abs, BMI taken
    private int _screenBusy; // cycles of editor work still to wait for

    // Machine time the C64's editor takes, estimated from the work its routines do (PRINT's speed sets the tempo
    // of the tunes that print their music): a character, a control code, a new line, clearing and scrolling.
    private const int CharacterCycles = 200, ControlCycles = 100, NewLineCycles = 250, ClearCycles = 15000,
        ScrollCycles = 20000;

    /// <summary>The screen after the KERNAL's start-up: cleared, at $0400, light blue text, cursor home.</summary>
    private void ResetScreen()
    {
        _ram[ScreenPage] = 0x04;
        _ram[CurrentColour] = 14;
        _ram[Reverse] = _ram[QuoteMode] = _ram[InsertCount] = 0;
        _screenBusy = 0;
        ClearScreen();
    }

    /// <summary>CHROUT: prints the character in A at the cursor.</summary>
    private void ScreenOutput(byte c)
    {
        int row = Math.Min((int)_ram[Row], 24), column = _ram[Column] % 40;
        var cycles = ControlCycles;
        var literal = _ram[QuoteMode] != 0 || _ram[InsertCount] != 0;
        if (c is 0x0D or 0x8D)
        {
            row++;
            column = 0;
            _ram[Reverse] = _ram[QuoteMode] = _ram[InsertCount] = 0;
            cycles = NewLineCycles;
        }
        else if (c == 0x0A)
        {
            // Microsoft's BASIC sends a line feed after each carriage return; the C64's editor ignores it.
        }
        else if (IsControl(c) && !(literal && c != 0x14 && c != 0x94))
        {
            switch (c)
            {
                case 0x13: row = column = 0; break; // HOME
                case 0x93: ClearScreen(); row = column = 0; cycles = ClearCycles; break; // CLR
                case 0x11: row++; break; // cursor down
                case 0x91: if (row > 0) row--; break; // cursor up
                case 0x1D: if (++column == 40) { column = 0; row++; } break; // cursor right
                case 0x9D: if (column > 0) column--; else if (row > 0) { column = 39; row--; } break; // cursor left
                case 0x12: _ram[Reverse] = 0x12; break; // reverse on
                case 0x92: _ram[Reverse] = 0; break; // reverse off
                case 0x14: // DEL: the rest of the line moves left over the character before the cursor
                    if (column > 0)
                    {
                        column--;
                        for (var x = column; x < 39; x++) PutCell(row, x, ScreenAt(row, x + 1));
                        PutCell(row, 39, 0x20);
                    }
                    break;
                case 0x94: // INST: the rest of the line moves right, a space opens at the cursor
                    if (ScreenAt(row, 39) != 0x20) break;
                    for (var x = 39; x > column; x--) PutCell(row, x, ScreenAt(row, x - 1));
                    PutCell(row, column, 0x20);
                    _ram[InsertCount]++;
                    break;
                case 0x0E: Poke(0xD018, (byte)(Peek(0xD018) | 0x02)); break; // lower case
                case 0x8E: Poke(0xD018, (byte)(Peek(0xD018) & ~0x02)); break; // upper case
                default:
                    if (ColourOf(c) is { } colour) _ram[CurrentColour] = colour;
                    break;
            }
        }
        else
        {
            // A character, or in quote or insert mode a control code shown as its reverse character.
            var code = IsControl(c) ? (byte)((c < 0x80 ? c : c - 0x40) | 0x80) : ScreenCode(c);
            if (_ram[Reverse] != 0) code |= 0x80;
            PutCell(row, column, code);
            if (c == 0x22) _ram[QuoteMode] ^= 1;
            if (literal && _ram[InsertCount] > 0) _ram[InsertCount]--;
            if (++column == 40)
            {
                column = 0;
                row++;
            }
            cycles = CharacterCycles;
        }
        if (row > 24)
        {
            Scroll();
            row = 24;
            cycles += ScrollCycles;
        }
        SetCursor(row, column);
        _screenBusy = cycles;
    }

    /// <summary>
    /// Read by CHROUT's wait loop: bit 7 set while the editor's work would still be going on. The loop runs on the
    /// CPU, so interrupts come in during a long scroll as they do on a C64.
    /// </summary>
    private byte ScreenBusy()
    {
        _screenBusy -= BusyLoopCycles;
        return _screenBusy > 0 ? (byte)0x80 : (byte)0;
    }

    /// <summary>PLOT: with carry set, reads the cursor into X (row) and Y (column); with carry clear, sets it.</summary>
    private void ScreenPlot()
    {
        if ((Cpu.P & 1) != 0)
        {
            Cpu.X = _ram[Row];
            Cpu.Y = _ram[Column];
        }
        else SetCursor(Math.Min((int)Cpu.X, 24), Cpu.Y % 40);
    }

    private void SetCursor(int row, int column)
    {
        _ram[Row] = (byte)row;
        _ram[Column] = (byte)column;
        var line = _ram[ScreenPage] << 8 | row * 40;
        _ram[ScreenLine] = (byte)line;
        _ram[ScreenLine + 1] = (byte)(line >> 8);
        _ram[ColourPointer] = (byte)line;
        _ram[ColourPointer + 1] = (byte)(line >> 8 & 0x03 | 0xD8);
    }

    private int CellAddress(int row, int column) => (_ram[ScreenPage] << 8) + row * 40 + column & 0xFFFF;

    private byte ScreenAt(int row, int column) => Peek(CellAddress(row, column));

    /// <summary>Writes a screen code and the current colour, through the bus: the screen may be in I/O space.</summary>
    private void PutCell(int row, int column, byte code)
    {
        var address = CellAddress(row, column);
        Poke(address, code);
        Poke(0xD800 | address & 0x3FF, _ram[CurrentColour]);
    }

    private void ClearScreen()
    {
        for (var row = 0; row < 25; row++)
            for (var column = 0; column < 40; column++) PutCell(row, column, 0x20);
    }

    private void Scroll()
    {
        for (var row = 0; row < 24; row++)
            for (var column = 0; column < 40; column++)
            {
                var from = CellAddress(row + 1, column);
                Poke(CellAddress(row, column), Peek(from));
                Poke(0xD800 | CellAddress(row, column) & 0x3FF, Peek(0xD800 | from & 0x3FF));
            }
        for (var column = 0; column < 40; column++) PutCell(24, column, 0x20);
    }

    private static bool IsControl(byte c) => c < 0x20 || c is >= 0x80 and < 0xA0;

    /// <summary>PETSCII to screen code, as the C64's editor converts it.</summary>
    private static byte ScreenCode(byte c) => c switch
    {
        < 0x40 => c,
        < 0x60 => (byte)(c - 0x40),
        < 0x80 => (byte)(c - 0x20),
        < 0xC0 => (byte)(c - 0x40),
        0xFF => 0x5E,
        _ => (byte)(c - 0x80),
    };

    private static byte? ColourOf(byte c) => c switch
    {
        0x90 => 0, 0x05 => 1, 0x1C => 2, 0x9F => 3, 0x9C => 4, 0x1E => 5, 0x1F => 6, 0x9E => 7,
        0x81 => 8, 0x95 => 9, 0x96 => 10, 0x97 => 11, 0x98 => 12, 0x99 => 13, 0x9A => 14, 0x9B => 15,
        _ => null,
    };
}
