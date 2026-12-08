#!/usr/bin/env python3
"""Run PatternHawk's build of Microsoft 6502 BASIC on a tiny 6502 emulator
(flat 64 KB RAM, not cycle-exact) with stub KERNAL routines, and check that
it cold-starts and runs tokenised programs. Standard library only.

    python test_basic.py        run all tests (exit code 1 on failure)
    python test_basic.py -v     also print the BASIC output
"""

import os
import re
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
VERBOSE = '-v' in sys.argv

# --------------------------------------------------------------------- 6502

C, Z, I, D, B, U, V, N = 1, 2, 4, 8, 16, 32, 64, 128


class Cpu:
    def __init__(self, mem):
        self.m = mem
        self.a = self.x = self.y = 0
        self.s = 0xFF
        self.p = U | I
        self.pc = 0
        self.traps = {}
        self.count = 0

    # memory
    def rd(self, a):
        return self.m[a & 0xFFFF]

    def wr(self, a, v):
        self.m[a & 0xFFFF] = v & 0xFF

    def rd16(self, a):
        return self.rd(a) | (self.rd(a + 1) << 8)

    def push(self, v):
        self.wr(0x100 | self.s, v)
        self.s = (self.s - 1) & 0xFF

    def pull(self):
        self.s = (self.s + 1) & 0xFF
        return self.rd(0x100 | self.s)

    def nz(self, v):
        self.p = (self.p & ~(N | Z)) | (v & N) | (0 if v else Z)
        return v

    def flag(self, f, on):
        self.p = (self.p | f) if on else (self.p & ~f)

    def fetch(self):
        v = self.rd(self.pc)
        self.pc = (self.pc + 1) & 0xFFFF
        return v

    def fetch16(self):
        lo = self.fetch()
        return lo | (self.fetch() << 8)

    # addressing modes -> effective address
    def ea(self, mode):
        if mode == 'imm':
            a = self.pc
            self.pc = (self.pc + 1) & 0xFFFF
            return a
        if mode == 'zp':
            return self.fetch()
        if mode == 'zpx':
            return (self.fetch() + self.x) & 0xFF
        if mode == 'zpy':
            return (self.fetch() + self.y) & 0xFF
        if mode == 'abs':
            return self.fetch16()
        if mode == 'absx':
            return (self.fetch16() + self.x) & 0xFFFF
        if mode == 'absy':
            return (self.fetch16() + self.y) & 0xFFFF
        if mode == 'indx':
            z = (self.fetch() + self.x) & 0xFF
            return self.rd(z) | (self.rd((z + 1) & 0xFF) << 8)
        if mode == 'indy':
            z = self.fetch()
            return ((self.rd(z) | (self.rd((z + 1) & 0xFF) << 8)) + self.y) & 0xFFFF
        raise ValueError(mode)

    def adc(self, v):
        c = self.p & C
        if self.p & D:
            lo = (self.a & 15) + (v & 15) + c
            hi = (self.a >> 4) + (v >> 4)
            if lo > 9:
                lo += 6
                hi += 1
            self.flag(Z, ((self.a + v + c) & 0xFF) == 0)
            self.flag(N, hi & 8)
            self.flag(V, (~(self.a ^ v) & (self.a ^ (hi << 4)) & 0x80))
            if hi > 9:
                hi += 6
            self.flag(C, hi > 15)
            self.a = ((hi << 4) | (lo & 15)) & 0xFF
            return
        r = self.a + v + c
        self.flag(C, r > 0xFF)
        self.flag(V, (~(self.a ^ v) & (self.a ^ r) & 0x80))
        self.a = self.nz(r & 0xFF)

    def sbc(self, v):
        if self.p & D:
            c = 1 - (self.p & C)
            r = self.a - v - c
            lo = (self.a & 15) - (v & 15) - c
            hi = (self.a >> 4) - (v >> 4)
            if lo < 0:
                lo -= 6
                hi -= 1
            if hi < 0:
                hi -= 6
            self.flag(C, r >= 0)
            self.flag(V, ((self.a ^ v) & (self.a ^ r) & 0x80))
            self.nz(r & 0xFF)
            self.a = ((hi << 4) | (lo & 15)) & 0xFF
            return
        self.adc(v ^ 0xFF)

    def cmp(self, reg, v):
        r = reg - v
        self.flag(C, r >= 0)
        self.nz(r & 0xFF)

    def branch(self, cond):
        off = self.fetch()
        if cond:
            self.pc = (self.pc + off - (256 if off & 0x80 else 0)) & 0xFFFF

    def step(self):
        trap = self.traps.get(self.pc)
        if trap:
            trap(self)
            lo = self.pull()
            self.pc = ((lo | (self.pull() << 8)) + 1) & 0xFFFF
            return
        self.count += 1
        op = self.fetch()
        e = OPS.get(op)
        if e is None:
            raise RuntimeError("illegal opcode %02X at %04X" % (op, (self.pc - 1) & 0xFFFF))
        e[0](self, e[1])


def _ld(reg):
    def f(c, mode):
        setattr(c, reg, c.nz(c.rd(c.ea(mode))))
    return f


def _st(reg):
    def f(c, mode):
        c.wr(c.ea(mode), getattr(c, reg))
    return f


def _rmw(fn):
    def f(c, mode):
        if mode == 'acc':
            c.a = fn(c, c.a)
        else:
            a = c.ea(mode)
            c.wr(a, fn(c, c.rd(a)))
    return f


def _asl(c, v):
    c.flag(C, v & 0x80)
    return c.nz((v << 1) & 0xFF)


def _lsr(c, v):
    c.flag(C, v & 1)
    return c.nz(v >> 1)


def _rol(c, v):
    r = ((v << 1) | (c.p & C)) & 0xFF
    c.flag(C, v & 0x80)
    return c.nz(r)


def _ror(c, v):
    r = (v >> 1) | ((c.p & C) << 7)
    c.flag(C, v & 1)
    return c.nz(r)


def _bit(c, mode):
    v = c.rd(c.ea(mode))
    c.p = (c.p & ~(N | V | Z)) | (v & (N | V)) | (0 if v & c.a else Z)


def _jsr(c, mode):
    t = c.fetch16()
    r = (c.pc - 1) & 0xFFFF
    c.push(r >> 8)
    c.push(r & 0xFF)
    c.pc = t


def _jmp(c, mode):
    t = c.fetch16()
    if mode == 'ind':
        t = c.rd(t) | (c.rd((t & 0xFF00) | ((t + 1) & 0xFF)) << 8)
    c.pc = t


def _rts(c, mode):
    lo = c.pull()
    c.pc = ((lo | (c.pull() << 8)) + 1) & 0xFFFF


def _rti(c, mode):
    c.p = (c.pull() | U) & ~B
    lo = c.pull()
    c.pc = lo | (c.pull() << 8)


def _brk(c, mode):
    r = (c.pc + 1) & 0xFFFF
    c.push(r >> 8)
    c.push(r & 0xFF)
    c.push(c.p | B | U)
    c.p |= I
    c.pc = c.rd16(0xFFFE)


def _imp(fn):
    def f(c, mode):
        fn(c)
    return f


def _xfer(src, dst, flags=True):
    def f(c):
        v = getattr(c, src)
        setattr(c, dst, c.nz(v) if flags else v)
    return f


OPS = {}


def _reg(table, fn):
    for op, mode in table.items():
        OPS[op] = (fn, mode)


_MODES8 = ['indx', 'zp', 'imm', 'abs', 'indy', 'zpx', 'absy', 'absx']
for base, name in [(0x01, 'ORA'), (0x21, 'AND'), (0x41, 'EOR'), (0x61, 'ADC'),
                   (0x81, 'STA'), (0xA1, 'LDA'), (0xC1, 'CMP'), (0xE1, 'SBC')]:
    for k, mode in enumerate(_MODES8):
        op = (base & 0xE0) | (k << 2) | 1
        if name == 'STA' and mode == 'imm':
            continue
        fn = {
            'ORA': lambda c, m: setattr(c, 'a', c.nz(c.a | c.rd(c.ea(m)))),
            'AND': lambda c, m: setattr(c, 'a', c.nz(c.a & c.rd(c.ea(m)))),
            'EOR': lambda c, m: setattr(c, 'a', c.nz(c.a ^ c.rd(c.ea(m)))),
            'ADC': lambda c, m: c.adc(c.rd(c.ea(m))),
            'STA': _st('a'),
            'LDA': _ld('a'),
            'CMP': lambda c, m: c.cmp(c.a, c.rd(c.ea(m))),
            'SBC': lambda c, m: c.sbc(c.rd(c.ea(m))),
        }[name]
        OPS[op] = (fn, mode)

for base, fn in [(0x00, _asl), (0x20, _rol), (0x40, _lsr), (0x60, _ror)]:
    _reg({base | 0x06: 'zp', base | 0x0A: 'acc', base | 0x0E: 'abs',
          base | 0x16: 'zpx', base | 0x1E: 'absx'}, _rmw(fn))
_reg({0xC6: 'zp', 0xCE: 'abs', 0xD6: 'zpx', 0xDE: 'absx'}, _rmw(lambda c, v: c.nz((v - 1) & 0xFF)))
_reg({0xE6: 'zp', 0xEE: 'abs', 0xF6: 'zpx', 0xFE: 'absx'}, _rmw(lambda c, v: c.nz((v + 1) & 0xFF)))
_reg({0xA2: 'imm', 0xA6: 'zp', 0xAE: 'abs', 0xB6: 'zpy', 0xBE: 'absy'}, _ld('x'))
_reg({0xA0: 'imm', 0xA4: 'zp', 0xAC: 'abs', 0xB4: 'zpx', 0xBC: 'absx'}, _ld('y'))
_reg({0x86: 'zp', 0x8E: 'abs', 0x96: 'zpy'}, _st('x'))
_reg({0x84: 'zp', 0x8C: 'abs', 0x94: 'zpx'}, _st('y'))
_reg({0xE0: 'imm', 0xE4: 'zp', 0xEC: 'abs'}, lambda c, m: c.cmp(c.x, c.rd(c.ea(m))))
_reg({0xC0: 'imm', 0xC4: 'zp', 0xCC: 'abs'}, lambda c, m: c.cmp(c.y, c.rd(c.ea(m))))
_reg({0x24: 'zp', 0x2C: 'abs'}, _bit)
for op, fl, want in [(0x10, N, False), (0x30, N, True), (0x50, V, False), (0x70, V, True),
                     (0x90, C, False), (0xB0, C, True), (0xD0, Z, False), (0xF0, Z, True)]:
    OPS[op] = ((lambda fl, want: lambda c, m: c.branch(bool(c.p & fl) == want))(fl, want), 'rel')
OPS[0x20] = (_jsr, 'abs')
OPS[0x4C] = (_jmp, 'abs')
OPS[0x6C] = (_jmp, 'ind')
OPS[0x60] = (_rts, None)
OPS[0x40] = (_rti, None)
OPS[0x00] = (_brk, None)
for op, fn in {
    0x18: lambda c: c.flag(C, 0), 0x38: lambda c: c.flag(C, 1),
    0x58: lambda c: c.flag(I, 0), 0x78: lambda c: c.flag(I, 1),
    0xB8: lambda c: c.flag(V, 0), 0xD8: lambda c: c.flag(D, 0), 0xF8: lambda c: c.flag(D, 1),
    0xAA: _xfer('a', 'x'), 0x8A: _xfer('x', 'a'), 0xA8: _xfer('a', 'y'), 0x98: _xfer('y', 'a'),
    0xBA: _xfer('s', 'x'), 0x9A: _xfer('x', 's', False),
    0xE8: lambda c: setattr(c, 'x', c.nz((c.x + 1) & 0xFF)),
    0xCA: lambda c: setattr(c, 'x', c.nz((c.x - 1) & 0xFF)),
    0xC8: lambda c: setattr(c, 'y', c.nz((c.y + 1) & 0xFF)),
    0x88: lambda c: setattr(c, 'y', c.nz((c.y - 1) & 0xFF)),
    0x48: lambda c: c.push(c.a), 0x68: lambda c: setattr(c, 'a', c.nz(c.pull())),
    0x08: lambda c: c.push(c.p | B | U), 0x28: lambda c: setattr(c, 'p', (c.pull() | U) & ~B),
    0xEA: lambda c: None,
}.items():
    OPS[op] = (_imp(fn), None)

# --------------------------------------------------------- machine + KERNAL


def load_symbols():
    syms = {}
    with open(os.path.join(HERE, 'basic-c64.sym')) as f:
        for line in f:
            m = re.match(r'(\S+)\s*=\s*\$([0-9A-F]+)', line)
            if m:
                syms[m.group(1)] = int(m.group(2), 16)
    return syms


SYM = load_symbols()


class WaitingForInput(Exception):
    pass


class Machine:
    """64 KB RAM with the two ROM images loaded, and KERNAL stubs."""

    def __init__(self):
        self.mem = bytearray(0x10000)
        with open(os.path.join(HERE, 'basic-c64.bin'), 'rb') as f:
            self.mem[0xA000:0xC000] = f.read()
        with open(os.path.join(HERE, 'basic-c64-e000.bin'), 'rb') as f:
            hi = f.read()
            self.mem[0xE000:0xE000 + len(hi)] = hi
        self.cpu = Cpu(self.mem)
        self.out = []
        self.keys = []          # lines typed at CHRIN, without CR
        self.calls = {}
        t = self.cpu.traps
        for addr, name in [(0xFFC0, 'OPEN'), (0xFFC3, 'CLOSE'), (0xFFC6, 'CHKIN'),
                           (0xFFC9, 'CHKOUT'), (0xFFCC, 'CLRCHN'), (0xFFD5, 'LOAD'),
                           (0xFFD8, 'SAVE'), (0xFFDB, 'SETTIM'), (0xFFDE, 'RDTIM'),
                           (0xFFE7, 'CLALL')]:
            t[addr] = self._count(name, self._clc)
        t[0xFFD2] = self._count('CHROUT', self.chrout)
        t[0xFFCF] = self._count('CHRIN', self.chrin)
        t[0xFFE4] = self._count('GETIN', self.getin)
        t[0xFFE1] = self._count('STOP', self.stop)
        self.pending = ''

    def _count(self, name, fn):
        def f(cpu):
            self.calls[name] = self.calls.get(name, 0) + 1
            fn(cpu)
        return f

    @staticmethod
    def _clc(cpu):
        cpu.flag(C, 0)

    def chrout(self, cpu):          # A = character; A, X, Y preserved
        self.out.append(cpu.a)
        # the KERNAL keeps the cursor column at $D3 (POS, TAB and "," read it)
        if cpu.a == 13:
            self.mem[0xD3] = 0
        elif cpu.a >= 32 or cpu.a == 0x1D:
            self.mem[0xD3] = (self.mem[0xD3] + 1) % 80
        cpu.flag(C, 0)

    def chrin(self, cpu):           # returns the next character of the line in A
        if not self.pending:
            if not self.keys:
                raise WaitingForInput()
            self.pending = self.keys.pop(0) + '\r'
        cpu.a = ord(self.pending[0])
        self.pending = self.pending[1:]
        cpu.nz(cpu.a)
        cpu.flag(C, 0)

    def getin(self, cpu):           # no key: A = 0
        cpu.a = 0
        cpu.nz(0)
        cpu.flag(C, 0)

    def stop(self, cpu):            # not pressed: Z = 0; X, Y preserved
        cpu.a = 0xFF
        cpu.nz(cpu.a)

    def run(self, pc, limit=20_000_000):
        """Run from pc until BASIC asks for a line with no input left."""
        self.cpu.pc = pc
        start = self.cpu.count
        try:
            while self.cpu.count - start < limit:
                self.cpu.step()
        except WaitingForInput:
            return self.cpu.count - start
        raise RuntimeError("no input request within %d instructions (hang?) PC=%04X"
                           % (limit, self.cpu.pc))

    def text(self):
        s = bytes(self.out).decode('latin-1')
        self.out = []
        return s

    # ---- programs

    def load_program(self, lines, at=0x0801):
        """Tokenise BASIC lines with the C64 V2 token table, put them at
        TXTTAB=$0801 and set VARTAB to the end, as the C64's LOAD does."""
        p = at
        for line in lines:
            num, body = line.split(' ', 1)
            code = crunch(body)
            nxt = p + 4 + len(code) + 1
            self.mem[p:p + 2] = nxt.to_bytes(2, 'little')
            self.mem[p + 2:p + 4] = int(num).to_bytes(2, 'little')
            self.mem[p + 4:nxt - 1] = code
            self.mem[nxt - 1] = 0
            p = nxt
        self.mem[p:p + 2] = b'\0\0'
        end = p + 2
        self.mem[SYM['VARTAB']:SYM['VARTAB'] + 2] = end.to_bytes(2, 'little')
        return end


C64_TOKENS = ('END FOR NEXT DATA INPUT# INPUT DIM READ LET GOTO RUN IF RESTORE GOSUB '
              'RETURN REM STOP ON WAIT LOAD SAVE VERIFY DEF POKE PRINT# PRINT CONT LIST '
              'CLR CMD SYS OPEN CLOSE GET NEW TAB( TO FN SPC( THEN NOT STEP + - * / ^ AND '
              'OR > = < SGN INT ABS USR FRE POS SQR RND LOG EXP COS SIN TAN ATN PEEK LEN '
              'STR$ VAL ASC CHR$ LEFT$ RIGHT$ MID$ GO').split()


def crunch(text):
    """Tokenise one line body as C64 BASIC V2 does (first match in table order)."""
    out, i, quote, data, rem = bytearray(), 0, False, False, False
    while i < len(text):
        ch = text[i]
        if quote or rem or (data and ch != ':'):
            out.append(ord(ch))
            if ch == '"':
                quote = not quote
            i += 1
            continue
        if ch == '"':
            quote = True
            out.append(34)
            i += 1
            continue
        if ch == ':':
            data = False
        if ch == '?':
            out.append(0x99)
            i += 1
            continue
        if not ('0' <= ch <= ';' or ch == ' '):
            for k, tok in enumerate(C64_TOKENS):
                if text.startswith(tok, i):
                    out.append(0x80 + k)
                    i += len(tok)
                    data = tok == 'DATA'
                    rem = tok == 'REM'
                    break
            else:
                out.append(ord(ch))
                i += 1
            continue
        out.append(ord(ch))
        i += 1
    return bytes(out)


def show(s):
    """CR LF as a newline, cursor right ($1D, printed after numbers) as a space."""
    return s.replace('\r\n', '\n').replace('\r', '\n').replace('\x1d', ' ')


# ------------------------------------------------------------------- tests

FAILS = []


def check(name, got, want):
    ok = got == want
    print("%s  %s" % ("ok  " if ok else "FAIL", name))
    if not ok or VERBOSE:
        print("      got:  %r" % (got,))
        if not ok:
            print("      want: %r" % (want,))
            FAILS.append(name)


def cold_machine():
    m = Machine()
    n = m.run(SYM['INIT'])
    return m, n


def run_program(m, lines, poke=None):
    m.load_program(lines)
    if poke:
        poke(m)
    m.run(SYM['C64RUN'])
    return show(m.text())


def main():
    # (a) cold start
    m, n = cold_machine()
    banner = show(m.text())
    print("cold start: %d instructions, CHROUT %d, STOP %d calls" % (
        n, m.calls.get('CHROUT', 0), m.calls.get('STOP', 0)))
    print(banner)
    memsiz = m.mem[SYM['MEMSIZ']] | (m.mem[SYM['MEMSIZ'] + 1] << 8)
    txttab = m.mem[SYM['TXTTAB']] | (m.mem[SYM['TXTTAB'] + 1] << 8)
    check("(a) cold start reaches READY.",
          banner, "### COMMODORE BASIC ###\n\n 30719 BYTES FREE\n\nREADY.\n")
    check("(a) TXTTAB=$0801 MEMSIZ=$8000", (txttab, memsiz), (0x0801, 0x8000))

    # (b) a tokenised program at $0801, started with C64RUN
    out = run_program(m, [
        '10 FOR I=1 TO 3:PRINT I*2.5:NEXT',
        '20 POKE 54296,15:PRINT PEEK(54296)',
        '30 A$="HI"+CHR$(33):PRINT A$;LEN(A$)',
    ])
    check("(b) FOR/PRINT/POKE/PEEK/strings", out,
          " 2.5 \n 5 \n 7.5 \n 15 \nHI! 3 \n\nREADY.\n")

    # (c) DATA/READ, GOSUB, ON..GOTO, arrays (float, integer, string, 2-D)
    out = run_program(m, [
        '10 DIM A(10),B%(3,3),N$(4)',
        '20 FOR I=0 TO 4:READ N$(I),A(I):NEXT',
        '30 FOR I=0 TO 3:FOR J=0 TO 3:B%(I,J)=I*J:NEXT J,I',
        '40 S=0:FOR I=0 TO 4:S=S+A(I):NEXT:PRINT "SUM";S',
        '50 PRINT N$(2);B%(3,2);B%(1,3)',
        '60 FOR K=1 TO 3:ON K GOTO 70,80,90',
        '70 PRINT "ONE";:GOTO 100',
        '80 PRINT "TWO";:GOTO 100',
        '90 GOSUB 200',
        '100 NEXT K:PRINT',
        '110 RESTORE:READ X$:PRINT X$;LEN(X$)',
        '120 END',
        '200 PRINT "THREE";:RETURN',
        '300 DATA ALPHA,1.5,"BE TA",-2,GAMMA,3E2,DELTA,.25,EPS,7',
    ])
    check("(c) DATA/READ/GOSUB/ON..GOTO/arrays", out,
          "SUM 306.75 \nGAMMA 6  3 \nONETWOTHREE\nALPHA 5 \n\nREADY.\n")

    # SYS: machine code at $C000 prints the A it got from $030C, sets X
    def poke_code(m):
        m.mem[0xC000:0xC008] = bytes([0x20, 0xD2, 0xFF, 0xA2, 0x2A, 0x60, 0, 0])  # JSR CHROUT, LDX #42, RTS
    out = run_program(m, [
        '10 POKE 780,65:SYS 49152:PRINT PEEK(781)',
        '20 SYS 12*4096:PRINT',
    ], poke_code)
    check("SYS with $030C-$030F registers", out, "A 42 \nA\n\nREADY.\n")

    # TI from the jiffy clock at $A0-$A2 (high byte first), TI$, ST, POS, PEEK of the ROM
    def set_clock(m):
        m.mem[0xA0:0xA3] = bytes([0x01, 0x02, 0x03])   # 66051 jiffies = 18:20:50 + 51
    out = run_program(m, [
        '10 PRINT TI;TI$;ST;PEEK(40960)>0',
        '20 PRINT "AB";POS(0):PRINT SQR(2);SIN(1);\xff;2^10;-7/2;INT(-3.5)',
        '30 PRINT 1E10;1/3;123456789;.001',
    ], set_clock)
    check("TI, TI$, ST, POS, PEEK(ROM), maths", out,
          " 66051 001820 0 -1 \nAB 2 \n 1.41421356  .841470985  3.14159265  1024 -3.5 -4 \n"
          " 1E+10  .333333333  123456789  1E-03 \n\nREADY.\n")

    # errors come back to READY.
    out = run_program(m, ['10 PRINT 1:PRINT 1/0', '20 PRINT 2'])
    check("error message", out, " 1 \n\n?DIVISION BY ZERO ERROR IN  10\nREADY.\n")
    out = run_program(m, ['10 GOTO 50'])
    check("undefined line", out, "\n?UNDEF'D STATEMENT ERROR IN  10\nREADY.\n")

    # GET with no key gives "", WAIT returns when the bits match
    out = run_program(m, ['10 GET A$:PRINT LEN(A$):POKE 828,3:WAIT 828,2:PRINT "W"'])
    check("GET, WAIT", out, " 0 \nW\n\nREADY.\n")

    # the STOP key (KERNAL STOP returns Z=1) breaks a program, as on a C64
    presses = {'n': 0}

    def stop_after_50(cpu):
        presses['n'] += 1
        cpu.a = 0x7F if presses['n'] > 50 else 0xFF
        cpu.nz(cpu.a ^ 0x7F)
    m.cpu.traps[0xFFE1] = stop_after_50
    out = run_program(m, ['10 GOTO 10'])
    m.cpu.traps[0xFFE1] = m._count('STOP', m.stop)
    check("STOP key", out, "\nBREAK IN  10\nREADY.\n")

    # typing at the keyboard (CHRIN): direct mode, program entry, LIST, RUN
    m.keys = ['PRINT 6*7', '10 FORX=1TO2:PRINTX;:NEXT', '5 REM HELLO', 'LIST', 'RUN', 'NEW', 'LIST']
    m.run(SYM['READY'])
    # the stub KERNAL does not echo typed lines, so compare the non-empty lines
    lines = [ln for ln in show(m.text()).split('\n') if ln]
    check("keyboard: direct mode, LIST, RUN", lines,
          ['READY.', ' 42 ', 'READY.', ' 5 REM HELLO', ' 10 FORX=1TO2:PRINTX;:NEXT', 'READY.',
           ' 1  2 ', 'READY.', 'READY.', 'READY.'])

    print()
    if FAILS:
        print("%d test(s) failed: %s" % (len(FAILS), ", ".join(FAILS)))
        sys.exit(1)
    print("all tests passed")


if __name__ == '__main__':
    main()
