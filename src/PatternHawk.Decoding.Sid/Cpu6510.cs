// Part of PatternHawk's SID player. Copyright (c) 2026 Kjell Arne Brudvik (PatternHawk), MIT licence.
// Written for PatternHawk (not taken from cRSID, whose SID chip code lives in SidChip.cs and SidTables.cs).

namespace PatternHawk.Decoding.Sid;

/// <summary>
/// The C64's bus as the CPU sees it. Every <see cref="Read"/> and <see cref="Write"/> is one clock cycle (the 6510
/// touches the bus on every cycle, dummy accesses included), so the rest of the machine is clocked from here.
/// </summary>
internal interface ICpuBus
{
    byte Read(ushort address);

    void Write(ushort address, byte value);

    /// <summary>The IRQ line as the CPU last sampled it (one cycle before the instruction's last).</summary>
    bool IrqSampled { get; }

    /// <summary>An NMI edge was seen early enough to be taken after this instruction; taking it clears it.</summary>
    bool TakeNmi();
}

/// <summary>
/// A cycle-exact NMOS 6510: documented and the stable undocumented opcodes, decimal mode as the NMOS chip does it,
/// and interrupts polled where the real one polls them. One <see cref="Step"/> runs one instruction (or interrupt).
/// </summary>
internal sealed class Cpu6510(ICpuBus bus)
{
    private const byte C = 0x01, Z = 0x02, I = 0x04, D = 0x08, B = 0x10, U = 0x20, V = 0x40, N = 0x80;

    public ushort PC;
    public byte A, X, Y, S = 0xFF;
    public byte P = U | I;

    /// <summary>A JAM opcode stopped the CPU; it only burns cycles until reset.</summary>
    public bool Jammed { get; private set; }

    /// <summary>
    /// PatternHawk: when set, JSR and JMP absolute ask it where to go, given the address of the instruction and its
    /// target. The C64 uses it to send calls into Commodore's BASIC to Microsoft's (see C64Machine.RedirectCall).
    /// </summary>
    public Func<ushort, ushort, ushort>? Redirect;

    private bool _irqDelayed; // CLI/SEI/PLP change I after the poll: the poll uses the old flag

    public void Reset(ushort pc)
    {
        PC = pc;
        A = X = Y = 0;
        S = 0xFF;
        P = U | I;
        Jammed = false;
        _irqDelayed = false;
        _branchIrq = null;
    }

    /// <summary>Runs one instruction, or enters an interrupt that was pending.</summary>
    public void Step()
    {
        if (Jammed)
        {
            bus.Read(0xFFFF);
            return;
        }
        var nmi = bus.TakeNmi();
        var iFlag = _irqDelayed ? _pollI : P & I;
        var irq = (_branchIrq ?? bus.IrqSampled) && iFlag == 0;
        _irqDelayed = false;
        _branchIrq = null;
        if (nmi || irq)
        {
            Interrupt(nmi ? (ushort)0xFFFA : (ushort)0xFFFE, brk: false);
            return;
        }
        Execute(Fetch());
    }

    private byte Fetch() => bus.Read(PC++);

    private byte Rd(int address) => bus.Read((ushort)address);

    private void Wr(int address, byte value) => bus.Write((ushort)address, value);

    private void Push(byte value)
    {
        Wr(0x100 | S, value);
        S--;
    }

    private byte Pull()
    {
        S++;
        return Rd(0x100 | S);
    }

    private void Interrupt(ushort vector, bool brk)
    {
        if (!brk)
        {
            Rd(PC); // two cycles the opcode fetch would have used
            Rd(PC);
        }
        Push((byte)(PC >> 8));
        Push((byte)PC);
        // An NMI that has arrived by now (the fourth cycle) takes over a BRK/IRQ's vector: the "hijack".
        if (vector == 0xFFFE && bus.TakeNmi()) vector = 0xFFFA;
        Push((byte)((P | U) & ~B | (brk ? B : 0)));
        P |= I;
        var lo = Rd(vector);
        PC = (ushort)(lo | Rd(vector + 1) << 8);
    }

    private void SetNZ(byte value) => P = (byte)(P & ~(N | Z) | (value & N) | (value == 0 ? Z : 0));

    // ---------------- Addressing: each returns the effective address after its cycles ----------------

    private int Zp() => Fetch();

    private int ZpX()
    {
        var a = Fetch();
        Rd(a);
        return (a + X) & 0xFF;
    }

    private int ZpY()
    {
        var a = Fetch();
        Rd(a);
        return (a + Y) & 0xFF;
    }

    private int Abs()
    {
        var lo = Fetch();
        return lo | Fetch() << 8;
    }

    /// <summary>abs,X / abs,Y: a read only pays the extra cycle on a page crossing; writes and RMW always do.</summary>
    private int AbsIndexed(byte index, bool alwaysExtra)
    {
        var lo = Fetch();
        var hi = Fetch();
        var sum = lo + index;
        if (sum > 0xFF || alwaysExtra) Rd(hi << 8 | (sum & 0xFF)); // read from the wrong page first
        return ((hi << 8) + sum) & 0xFFFF;
    }

    private int IndX()
    {
        int ptr = Fetch();
        Rd(ptr);
        ptr = (ptr + X) & 0xFF;
        var lo = Rd(ptr);
        return lo | Rd((ptr + 1) & 0xFF) << 8;
    }

    private int IndY(bool alwaysExtra)
    {
        var ptr = Fetch();
        var lo = Rd(ptr);
        var hi = Rd((ptr + 1) & 0xFF);
        var sum = lo + Y;
        if (sum > 0xFF || alwaysExtra) Rd(hi << 8 | (sum & 0xFF));
        return ((hi << 8) + sum) & 0xFFFF;
    }

    /// <summary>For the SHA/SHX/SHY/TAS family: the high byte of the base address (before indexing) plus one.</summary>
    private int _baseHighPlusOne;

    private int AbsIndexedForSh(byte index)
    {
        var lo = Fetch();
        var hi = Fetch();
        _baseHighPlusOne = (hi + 1) & 0xFF;
        var sum = lo + index;
        Rd(hi << 8 | (sum & 0xFF));
        return ((hi << 8) + sum) & 0xFFFF;
    }

    private int IndYForSh()
    {
        var ptr = Fetch();
        var lo = Rd(ptr);
        var hi = Rd((ptr + 1) & 0xFF);
        _baseHighPlusOne = (hi + 1) & 0xFF;
        var sum = lo + Y;
        Rd(hi << 8 | (sum & 0xFF));
        return ((hi << 8) + sum) & 0xFFFF;
    }

    /// <summary>The SH* stores: value AND (high byte + 1); on a page crossing the high byte becomes that value.</summary>
    private void StoreSh(int address, byte value)
    {
        var v = (byte)(value & _baseHighPlusOne);
        if (((address >> 8) & 0xFF) != ((_baseHighPlusOne - 1) & 0xFF)) address = (v << 8) | (address & 0xFF);
        Wr(address, v);
    }

    // ---------------- Read-modify-write: read, write back unchanged, write the result ----------------

    private enum Op : byte { Asl, Lsr, Rol, Ror, Inc, Dec }

    private byte Rmw(int address, Op op)
    {
        var value = Rd(address);
        Wr(address, value);
        var result = op switch
        {
            Op.Asl => Asl(value),
            Op.Lsr => Lsr(value),
            Op.Rol => Rol(value),
            Op.Ror => Ror(value),
            Op.Inc => Inc(value),
            _ => Dec(value),
        };
        Wr(address, result);
        return result;
    }

    // ---------------- Operations ----------------

    private void Adc(byte m)
    {
        var carry = P & C;
        if ((P & D) == 0)
        {
            var sum = A + m + carry;
            P = (byte)(P & ~(C | V) | (sum > 0xFF ? C : 0) | ((~(A ^ m) & (A ^ sum) & 0x80) != 0 ? V : 0));
            A = (byte)sum;
            SetNZ(A);
            return;
        }
        // NMOS decimal mode: Z from the binary sum, N and V from the intermediate result.
        var bin = (byte)(A + m + carry);
        var lo = (A & 0x0F) + (m & 0x0F) + carry;
        if (lo > 9) lo += 6;
        var hi = (A >> 4) + (m >> 4) + (lo > 0x0F ? 1 : 0);
        var flags = P & ~(N | V | Z | C);
        if (bin == 0) flags |= Z;
        if ((hi & 0x08) != 0) flags |= N;
        if ((~(A ^ m) & (A ^ (hi << 4)) & 0x80) != 0) flags |= V;
        if (hi > 9) hi += 6;
        if (hi > 0x0F) flags |= C;
        P = (byte)flags;
        A = (byte)((hi << 4) | (lo & 0x0F));
    }

    private void Sbc(byte m)
    {
        var borrow = (P & C) == 0 ? 1 : 0;
        var diff = A - m - borrow;
        var flags = P & ~(N | V | Z | C);
        if ((diff & 0x100) == 0) flags |= C;
        if (((A ^ m) & (A ^ diff) & 0x80) != 0) flags |= V;
        if ((byte)diff == 0) flags |= Z;
        if ((diff & 0x80) != 0) flags |= N;
        if ((P & D) != 0)
        {
            // NMOS decimal mode: flags as in binary, result corrected per nibble.
            var lo = (A & 0x0F) - (m & 0x0F) - borrow;
            var hi = (A >> 4) - (m >> 4);
            if ((lo & 0x10) != 0)
            {
                lo -= 6;
                hi--;
            }
            if ((hi & 0x10) != 0) hi -= 6;
            A = (byte)((hi << 4) | (lo & 0x0F));
        }
        else
        {
            A = (byte)diff;
        }
        P = (byte)flags;
    }

    private void Compare(byte register, byte m)
    {
        var diff = register - m;
        P = (byte)(P & ~C | (diff >= 0 ? C : 0));
        SetNZ((byte)diff);
    }

    private void Bit(byte m) => P = (byte)(P & ~(N | V | Z) | (m & (N | V)) | ((A & m) == 0 ? Z : 0));

    private byte Asl(byte v)
    {
        P = (byte)(P & ~C | (v >> 7));
        v <<= 1;
        SetNZ(v);
        return v;
    }

    private byte Lsr(byte v)
    {
        P = (byte)(P & ~C | (v & 1));
        v >>= 1;
        SetNZ(v);
        return v;
    }

    private byte Rol(byte v)
    {
        var r = (byte)(v << 1 | (P & C));
        P = (byte)(P & ~C | (v >> 7));
        SetNZ(r);
        return r;
    }

    private byte Ror(byte v)
    {
        var r = (byte)(v >> 1 | (P & C) << 7);
        P = (byte)(P & ~C | (v & 1));
        SetNZ(r);
        return r;
    }

    private byte Inc(byte v)
    {
        v++;
        SetNZ(v);
        return v;
    }

    private byte Dec(byte v)
    {
        v--;
        SetNZ(v);
        return v;
    }

    private void Branch(bool taken)
    {
        var offset = (sbyte)Fetch();
        if (!taken) return;
        // A taken branch that stays in its page polls for IRQ in its second cycle, not its last: an IRQ arriving
        // during that cycle waits for one more instruction.
        var irqAtSecondCycle = bus.IrqSampled;
        Rd(PC);
        var target = (ushort)(PC + offset);
        if ((target & 0xFF00) != (PC & 0xFF00)) Rd((PC & 0xFF00) | (target & 0xFF));
        else _branchIrq = irqAtSecondCycle;
        PC = target;
    }

    private void Implied() => Rd(PC);

    // ---------------- Decode ----------------

    private void Execute(byte op)
    {
        switch (op)
        {
            // Loads and stores
            case 0xA9: A = Fetch(); SetNZ(A); break;
            case 0xA5: A = Rd(Zp()); SetNZ(A); break;
            case 0xB5: A = Rd(ZpX()); SetNZ(A); break;
            case 0xAD: A = Rd(Abs()); SetNZ(A); break;
            case 0xBD: A = Rd(AbsIndexed(X, false)); SetNZ(A); break;
            case 0xB9: A = Rd(AbsIndexed(Y, false)); SetNZ(A); break;
            case 0xA1: A = Rd(IndX()); SetNZ(A); break;
            case 0xB1: A = Rd(IndY(false)); SetNZ(A); break;
            case 0xA2: X = Fetch(); SetNZ(X); break;
            case 0xA6: X = Rd(Zp()); SetNZ(X); break;
            case 0xB6: X = Rd(ZpY()); SetNZ(X); break;
            case 0xAE: X = Rd(Abs()); SetNZ(X); break;
            case 0xBE: X = Rd(AbsIndexed(Y, false)); SetNZ(X); break;
            case 0xA0: Y = Fetch(); SetNZ(Y); break;
            case 0xA4: Y = Rd(Zp()); SetNZ(Y); break;
            case 0xB4: Y = Rd(ZpX()); SetNZ(Y); break;
            case 0xAC: Y = Rd(Abs()); SetNZ(Y); break;
            case 0xBC: Y = Rd(AbsIndexed(X, false)); SetNZ(Y); break;
            case 0x85: Wr(Zp(), A); break;
            case 0x95: Wr(ZpX(), A); break;
            case 0x8D: Wr(Abs(), A); break;
            case 0x9D: Wr(AbsIndexed(X, true), A); break;
            case 0x99: Wr(AbsIndexed(Y, true), A); break;
            case 0x81: Wr(IndX(), A); break;
            case 0x91: Wr(IndY(true), A); break;
            case 0x86: Wr(Zp(), X); break;
            case 0x96: Wr(ZpY(), X); break;
            case 0x8E: Wr(Abs(), X); break;
            case 0x84: Wr(Zp(), Y); break;
            case 0x94: Wr(ZpX(), Y); break;
            case 0x8C: Wr(Abs(), Y); break;

            // Transfers
            case 0xAA: Implied(); X = A; SetNZ(X); break;
            case 0xA8: Implied(); Y = A; SetNZ(Y); break;
            case 0x8A: Implied(); A = X; SetNZ(A); break;
            case 0x98: Implied(); A = Y; SetNZ(A); break;
            case 0xBA: Implied(); X = S; SetNZ(X); break;
            case 0x9A: Implied(); S = X; break;

            // Stack
            case 0x48: Implied(); Push(A); break;
            case 0x08: Implied(); Push((byte)(P | B | U)); break;
            case 0x68: Implied(); Rd(0x100 | S); A = Pull(); SetNZ(A); break;
            case 0x28:
                Implied();
                Rd(0x100 | S);
                _irqDelayed = true;
                _pollI = P & I;
                P = (byte)(Pull() & ~B | U);
                break;

            // Arithmetic and logic
            case 0x69: Adc(Fetch()); break;
            case 0x65: Adc(Rd(Zp())); break;
            case 0x75: Adc(Rd(ZpX())); break;
            case 0x6D: Adc(Rd(Abs())); break;
            case 0x7D: Adc(Rd(AbsIndexed(X, false))); break;
            case 0x79: Adc(Rd(AbsIndexed(Y, false))); break;
            case 0x61: Adc(Rd(IndX())); break;
            case 0x71: Adc(Rd(IndY(false))); break;
            case 0xE9: case 0xEB: Sbc(Fetch()); break;
            case 0xE5: Sbc(Rd(Zp())); break;
            case 0xF5: Sbc(Rd(ZpX())); break;
            case 0xED: Sbc(Rd(Abs())); break;
            case 0xFD: Sbc(Rd(AbsIndexed(X, false))); break;
            case 0xF9: Sbc(Rd(AbsIndexed(Y, false))); break;
            case 0xE1: Sbc(Rd(IndX())); break;
            case 0xF1: Sbc(Rd(IndY(false))); break;
            case 0x29: A &= Fetch(); SetNZ(A); break;
            case 0x25: A &= Rd(Zp()); SetNZ(A); break;
            case 0x35: A &= Rd(ZpX()); SetNZ(A); break;
            case 0x2D: A &= Rd(Abs()); SetNZ(A); break;
            case 0x3D: A &= Rd(AbsIndexed(X, false)); SetNZ(A); break;
            case 0x39: A &= Rd(AbsIndexed(Y, false)); SetNZ(A); break;
            case 0x21: A &= Rd(IndX()); SetNZ(A); break;
            case 0x31: A &= Rd(IndY(false)); SetNZ(A); break;
            case 0x09: A |= Fetch(); SetNZ(A); break;
            case 0x05: A |= Rd(Zp()); SetNZ(A); break;
            case 0x15: A |= Rd(ZpX()); SetNZ(A); break;
            case 0x0D: A |= Rd(Abs()); SetNZ(A); break;
            case 0x1D: A |= Rd(AbsIndexed(X, false)); SetNZ(A); break;
            case 0x19: A |= Rd(AbsIndexed(Y, false)); SetNZ(A); break;
            case 0x01: A |= Rd(IndX()); SetNZ(A); break;
            case 0x11: A |= Rd(IndY(false)); SetNZ(A); break;
            case 0x49: A ^= Fetch(); SetNZ(A); break;
            case 0x45: A ^= Rd(Zp()); SetNZ(A); break;
            case 0x55: A ^= Rd(ZpX()); SetNZ(A); break;
            case 0x4D: A ^= Rd(Abs()); SetNZ(A); break;
            case 0x5D: A ^= Rd(AbsIndexed(X, false)); SetNZ(A); break;
            case 0x59: A ^= Rd(AbsIndexed(Y, false)); SetNZ(A); break;
            case 0x41: A ^= Rd(IndX()); SetNZ(A); break;
            case 0x51: A ^= Rd(IndY(false)); SetNZ(A); break;
            case 0xC9: Compare(A, Fetch()); break;
            case 0xC5: Compare(A, Rd(Zp())); break;
            case 0xD5: Compare(A, Rd(ZpX())); break;
            case 0xCD: Compare(A, Rd(Abs())); break;
            case 0xDD: Compare(A, Rd(AbsIndexed(X, false))); break;
            case 0xD9: Compare(A, Rd(AbsIndexed(Y, false))); break;
            case 0xC1: Compare(A, Rd(IndX())); break;
            case 0xD1: Compare(A, Rd(IndY(false))); break;
            case 0xE0: Compare(X, Fetch()); break;
            case 0xE4: Compare(X, Rd(Zp())); break;
            case 0xEC: Compare(X, Rd(Abs())); break;
            case 0xC0: Compare(Y, Fetch()); break;
            case 0xC4: Compare(Y, Rd(Zp())); break;
            case 0xCC: Compare(Y, Rd(Abs())); break;
            case 0x24: Bit(Rd(Zp())); break;
            case 0x2C: Bit(Rd(Abs())); break;

            // Increments and decrements
            case 0xE6: Rmw(Zp(), Op.Inc); break;
            case 0xF6: Rmw(ZpX(), Op.Inc); break;
            case 0xEE: Rmw(Abs(), Op.Inc); break;
            case 0xFE: Rmw(AbsIndexed(X, true), Op.Inc); break;
            case 0xC6: Rmw(Zp(), Op.Dec); break;
            case 0xD6: Rmw(ZpX(), Op.Dec); break;
            case 0xCE: Rmw(Abs(), Op.Dec); break;
            case 0xDE: Rmw(AbsIndexed(X, true), Op.Dec); break;
            case 0xE8: Implied(); X++; SetNZ(X); break;
            case 0xCA: Implied(); X--; SetNZ(X); break;
            case 0xC8: Implied(); Y++; SetNZ(Y); break;
            case 0x88: Implied(); Y--; SetNZ(Y); break;

            // Shifts
            case 0x0A: Implied(); A = Asl(A); break;
            case 0x06: Rmw(Zp(), Op.Asl); break;
            case 0x16: Rmw(ZpX(), Op.Asl); break;
            case 0x0E: Rmw(Abs(), Op.Asl); break;
            case 0x1E: Rmw(AbsIndexed(X, true), Op.Asl); break;
            case 0x4A: Implied(); A = Lsr(A); break;
            case 0x46: Rmw(Zp(), Op.Lsr); break;
            case 0x56: Rmw(ZpX(), Op.Lsr); break;
            case 0x4E: Rmw(Abs(), Op.Lsr); break;
            case 0x5E: Rmw(AbsIndexed(X, true), Op.Lsr); break;
            case 0x2A: Implied(); A = Rol(A); break;
            case 0x26: Rmw(Zp(), Op.Rol); break;
            case 0x36: Rmw(ZpX(), Op.Rol); break;
            case 0x2E: Rmw(Abs(), Op.Rol); break;
            case 0x3E: Rmw(AbsIndexed(X, true), Op.Rol); break;
            case 0x6A: Implied(); A = Ror(A); break;
            case 0x66: Rmw(Zp(), Op.Ror); break;
            case 0x76: Rmw(ZpX(), Op.Ror); break;
            case 0x6E: Rmw(Abs(), Op.Ror); break;
            case 0x7E: Rmw(AbsIndexed(X, true), Op.Ror); break;

            // Jumps and calls
            case 0x4C:
            {
                var at = (ushort)(PC - 1);
                PC = (ushort)Abs();
                if (Redirect is { } redirect) PC = redirect(at, PC);
                break;
            }
            case 0x6C:
            {
                var ptr = Abs();
                var lo = Rd(ptr);
                PC = (ushort)(lo | Rd((ptr & 0xFF00) | ((ptr + 1) & 0xFF)) << 8); // the page-wrap bug
                break;
            }
            case 0x20:
            {
                var at = (ushort)(PC - 1);
                var lo = Fetch();
                Rd(0x100 | S);
                Push((byte)(PC >> 8));
                Push((byte)PC);
                PC = (ushort)(lo | Fetch() << 8);
                if (Redirect is { } redirect) PC = redirect(at, PC);
                break;
            }
            case 0x60:
            {
                Implied();
                Rd(0x100 | S);
                var lo = Pull();
                PC = (ushort)(lo | Pull() << 8);
                Rd(PC++);
                break;
            }
            case 0x40:
            {
                Implied();
                Rd(0x100 | S);
                P = (byte)(Pull() & ~B | U);
                var lo = Pull();
                PC = (ushort)(lo | Pull() << 8);
                break;
            }
            case 0x00:
                Fetch(); // the padding byte
                Interrupt(0xFFFE, brk: true);
                break;

            // Branches
            case 0x10: Branch((P & N) == 0); break;
            case 0x30: Branch((P & N) != 0); break;
            case 0x50: Branch((P & V) == 0); break;
            case 0x70: Branch((P & V) != 0); break;
            case 0x90: Branch((P & C) == 0); break;
            case 0xB0: Branch((P & C) != 0); break;
            case 0xD0: Branch((P & Z) == 0); break;
            case 0xF0: Branch((P & Z) != 0); break;

            // Flags
            case 0x18: Implied(); P &= unchecked((byte)~C); break;
            case 0x38: Implied(); P |= C; break;
            case 0x58: Implied(); _irqDelayed = true; _pollI = P & I; P &= unchecked((byte)~I); break;
            case 0x78: Implied(); _irqDelayed = true; _pollI = P & I; P |= I; break;
            case 0xB8: Implied(); P &= unchecked((byte)~V); break;
            case 0xD8: Implied(); P &= unchecked((byte)~D); break;
            case 0xF8: Implied(); P |= D; break;

            // NOPs, documented and not
            case 0xEA: case 0x1A: case 0x3A: case 0x5A: case 0x7A: case 0xDA: case 0xFA: Implied(); break;
            case 0x80: case 0x82: case 0x89: case 0xC2: case 0xE2: Fetch(); break;
            case 0x04: case 0x44: case 0x64: Rd(Zp()); break;
            case 0x14: case 0x34: case 0x54: case 0x74: case 0xD4: case 0xF4: Rd(ZpX()); break;
            case 0x0C: Rd(Abs()); break;
            case 0x1C: case 0x3C: case 0x5C: case 0x7C: case 0xDC: case 0xFC: Rd(AbsIndexed(X, false)); break;

            // Undocumented: combined read-modify-write and ALU
            case 0x07: Slo(Zp()); break;
            case 0x17: Slo(ZpX()); break;
            case 0x0F: Slo(Abs()); break;
            case 0x1F: Slo(AbsIndexed(X, true)); break;
            case 0x1B: Slo(AbsIndexed(Y, true)); break;
            case 0x03: Slo(IndX()); break;
            case 0x13: Slo(IndY(true)); break;
            case 0x27: Rla(Zp()); break;
            case 0x37: Rla(ZpX()); break;
            case 0x2F: Rla(Abs()); break;
            case 0x3F: Rla(AbsIndexed(X, true)); break;
            case 0x3B: Rla(AbsIndexed(Y, true)); break;
            case 0x23: Rla(IndX()); break;
            case 0x33: Rla(IndY(true)); break;
            case 0x47: Sre(Zp()); break;
            case 0x57: Sre(ZpX()); break;
            case 0x4F: Sre(Abs()); break;
            case 0x5F: Sre(AbsIndexed(X, true)); break;
            case 0x5B: Sre(AbsIndexed(Y, true)); break;
            case 0x43: Sre(IndX()); break;
            case 0x53: Sre(IndY(true)); break;
            case 0x67: Rra(Zp()); break;
            case 0x77: Rra(ZpX()); break;
            case 0x6F: Rra(Abs()); break;
            case 0x7F: Rra(AbsIndexed(X, true)); break;
            case 0x7B: Rra(AbsIndexed(Y, true)); break;
            case 0x63: Rra(IndX()); break;
            case 0x73: Rra(IndY(true)); break;
            case 0xC7: Dcp(Zp()); break;
            case 0xD7: Dcp(ZpX()); break;
            case 0xCF: Dcp(Abs()); break;
            case 0xDF: Dcp(AbsIndexed(X, true)); break;
            case 0xDB: Dcp(AbsIndexed(Y, true)); break;
            case 0xC3: Dcp(IndX()); break;
            case 0xD3: Dcp(IndY(true)); break;
            case 0xE7: Isc(Zp()); break;
            case 0xF7: Isc(ZpX()); break;
            case 0xEF: Isc(Abs()); break;
            case 0xFF: Isc(AbsIndexed(X, true)); break;
            case 0xFB: Isc(AbsIndexed(Y, true)); break;
            case 0xE3: Isc(IndX()); break;
            case 0xF3: Isc(IndY(true)); break;

            // Undocumented loads and stores
            case 0xA7: A = X = Rd(Zp()); SetNZ(A); break;
            case 0xB7: A = X = Rd(ZpY()); SetNZ(A); break;
            case 0xAF: A = X = Rd(Abs()); SetNZ(A); break;
            case 0xBF: A = X = Rd(AbsIndexed(Y, false)); SetNZ(A); break;
            case 0xA3: A = X = Rd(IndX()); SetNZ(A); break;
            case 0xB3: A = X = Rd(IndY(false)); SetNZ(A); break;
            case 0xAB: A = X = (byte)((A | 0xEE) & Fetch()); SetNZ(A); break; // LAX #imm (unstable; the usual magic)
            case 0x87: Wr(Zp(), (byte)(A & X)); break;
            case 0x97: Wr(ZpY(), (byte)(A & X)); break;
            case 0x8F: Wr(Abs(), (byte)(A & X)); break;
            case 0x83: Wr(IndX(), (byte)(A & X)); break;
            case 0x9F: { var a = AbsIndexedForSh(Y); StoreSh(a, (byte)(A & X)); break; } // SHA abs,Y
            case 0x93: { var a = IndYForSh(); StoreSh(a, (byte)(A & X)); break; } // SHA (zp),Y
            case 0x9E: { var a = AbsIndexedForSh(Y); StoreSh(a, X); break; } // SHX
            case 0x9C: { var a = AbsIndexedForSh(X); StoreSh(a, Y); break; } // SHY
            case 0x9B: { var a = AbsIndexedForSh(Y); S = (byte)(A & X); StoreSh(a, S); break; } // TAS
            case 0xBB: { var v = (byte)(Rd(AbsIndexed(Y, false)) & S); A = X = S = v; SetNZ(v); break; } // LAS

            // Undocumented immediates
            case 0x0B: case 0x2B: A &= Fetch(); SetNZ(A); P = (byte)(P & ~C | (A >> 7)); break; // ANC
            case 0x4B: A &= Fetch(); A = Lsr(A); break; // ALR
            case 0x6B: Arr(Fetch()); break;
            case 0xCB: // SBX: X = (A & X) - imm, flags like CMP
            {
                var m = Fetch();
                var diff = (A & X) - m;
                P = (byte)(P & ~C | (diff >= 0 ? C : 0));
                X = (byte)diff;
                SetNZ(X);
                break;
            }
            case 0x8B: A = (byte)((A | 0xEE) & X & Fetch()); SetNZ(A); break; // XAA (unstable; the usual magic)

            // JAM: the CPU stops
            case 0x02: case 0x12: case 0x22: case 0x32: case 0x42: case 0x52:
            case 0x62: case 0x72: case 0x92: case 0xB2: case 0xD2: case 0xF2:
                Jammed = true;
                Rd(PC);
                break;
        }
    }

    private int _pollI;
    private bool? _branchIrq; // the IRQ poll of a taken branch within its page (see Branch)

    private void Slo(int a) { var r = Rmw(a, Op.Asl); A |= r; SetNZ(A); }

    private void Rla(int a) { var r = Rmw(a, Op.Rol); A &= r; SetNZ(A); }

    private void Sre(int a) { var r = Rmw(a, Op.Lsr); A ^= r; SetNZ(A); }

    private void Rra(int a) { var r = Rmw(a, Op.Ror); Adc(r); }

    private void Dcp(int a)
    {
        var value = Rd(a);
        Wr(a, value);
        value--;
        Wr(a, value);
        Compare(A, value);
    }

    private void Isc(int a)
    {
        var value = Rd(a);
        Wr(a, value);
        value++;
        Wr(a, value);
        Sbc(value);
    }

    private void Arr(byte m)
    {
        var t = (byte)(A & m);
        if ((P & D) == 0)
        {
            A = (byte)(t >> 1 | (P & C) << 7);
            SetNZ(A);
            P = (byte)(P & ~(C | V) | ((A & 0x40) != 0 ? C : 0) | (((A >> 6) ^ (A >> 5)) & 1) * V);
            return;
        }
        // Decimal ARR (NMOS)
        var r = (byte)(t >> 1 | (P & C) << 7);
        var flags = P & ~(N | V | Z | C);
        if ((P & C) != 0) flags |= N;
        if (r == 0) flags |= Z;
        if (((r ^ t) & 0x40) != 0) flags |= V;
        if ((t & 0x0F) + (t & 0x01) > 5) r = (byte)((r & 0xF0) | ((r + 6) & 0x0F));
        if ((t & 0xF0) + (t & 0x10) > 0x50)
        {
            r = (byte)(r + 0x60);
            flags |= C;
        }
        A = r;
        P = (byte)flags;
    }
}
