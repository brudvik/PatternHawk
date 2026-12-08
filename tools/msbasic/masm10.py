#!/usr/bin/env python3
"""A two-pass assembler for the subset of DEC MACRO-10 that Microsoft's
6502 BASIC source (m6502.asm, 1978) uses. Standard library only.

Written for PatternHawk. The BASIC source was assembled by Microsoft with
MACRO-10 on a PDP-10, with a universal file "M6502" (SEARCH M6502) that
defined the 6502 instructions as MACRO-10 macros. That file is not public,
so the instruction set below is inferred from how the source uses it:

    LDA X        absolute, or zero page when X is known (defined earlier in
                 the source) and below 256
    LDA X,X      abs,X or zp,X      (a trailing comma, "LDA X,X,", is allowed)
    LDA X,Y      abs,Y or zp,Y (zp,Y only for LDX/STX)
    LDAI X       immediate          (suffix I: LDAI LDXI LDYI CMPI CPXI CPYI
                                     ADCI SBCI ANDI ORAI EORI)
    LDADY X      (zp),Y             (suffix DY: LDADY STADY CMPDY ADCDY SBCDY ...)
    LDADX X      (zp,X)             (suffix DX, not used by BASIC)
    JMPD X       JMP (X)
    ASL A / ASL A,   accumulator
    BNE X        relative branch

Data:  a bare expression on a line is one byte; EXP a,b,... one byte each;
ADR(x) a little-endian word; DT"text" the characters; DC"text" the characters
with bit 7 set on the last one; XWD ^O1000,b the single byte b (the M6502
convention for a one-byte "word", used by SKIP1/SKIP2); BLOCK n reserves n.

MACRO-10 features handled: RADIX, ^O/^D/^B literals, "c" character values,
operators + - * / & ! and <...> grouping, "." (location counter), = and ==
assignments, labels (NAME:, NAME::, NAME:!), symbols significant to six
characters and case-insensitive, IFE/IFN/IF1/IF2/IFDEF/IFNDEF with <...>
bodies spanning lines, DEFINE macros with parameters, REPEAT, ORG, COMMENT
blocks and ; comments. Listing directives (TITLE, SUBTTL, PAGE, SEARCH, SALL,
XLIST, LIST, .XCREF, .CREF, PURGE, PRINTX) are accepted and ignored.
"""

import re
import sys

SYMLEN = 6          # MACRO-10 symbols are significant to six characters
SYMCHARS = set("ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789.$%")

# 6502 opcodes: mnemonic -> {mode: opcode}
_OPS = {
    'ADC': dict(imm=0x69, zp=0x65, zpx=0x75, abs=0x6D, absx=0x7D, absy=0x79, indx=0x61, indy=0x71),
    'AND': dict(imm=0x29, zp=0x25, zpx=0x35, abs=0x2D, absx=0x3D, absy=0x39, indx=0x21, indy=0x31),
    'ASL': dict(acc=0x0A, zp=0x06, zpx=0x16, abs=0x0E, absx=0x1E),
    'BIT': dict(zp=0x24, abs=0x2C),
    'BPL': dict(rel=0x10), 'BMI': dict(rel=0x30), 'BVC': dict(rel=0x50), 'BVS': dict(rel=0x70),
    'BCC': dict(rel=0x90), 'BCS': dict(rel=0xB0), 'BNE': dict(rel=0xD0), 'BEQ': dict(rel=0xF0),
    'BRK': dict(imp=0x00),
    'CMP': dict(imm=0xC9, zp=0xC5, zpx=0xD5, abs=0xCD, absx=0xDD, absy=0xD9, indx=0xC1, indy=0xD1),
    'CPX': dict(imm=0xE0, zp=0xE4, abs=0xEC),
    'CPY': dict(imm=0xC0, zp=0xC4, abs=0xCC),
    'DEC': dict(zp=0xC6, zpx=0xD6, abs=0xCE, absx=0xDE),
    'EOR': dict(imm=0x49, zp=0x45, zpx=0x55, abs=0x4D, absx=0x5D, absy=0x59, indx=0x41, indy=0x51),
    'CLC': dict(imp=0x18), 'SEC': dict(imp=0x38), 'CLI': dict(imp=0x58), 'SEI': dict(imp=0x78),
    'CLV': dict(imp=0xB8), 'CLD': dict(imp=0xD8), 'SED': dict(imp=0xF8),
    'INC': dict(zp=0xE6, zpx=0xF6, abs=0xEE, absx=0xFE),
    'JMP': dict(abs=0x4C, ind=0x6C),
    'JSR': dict(abs=0x20),
    'LDA': dict(imm=0xA9, zp=0xA5, zpx=0xB5, abs=0xAD, absx=0xBD, absy=0xB9, indx=0xA1, indy=0xB1),
    'LDX': dict(imm=0xA2, zp=0xA6, zpy=0xB6, abs=0xAE, absy=0xBE),
    'LDY': dict(imm=0xA0, zp=0xA4, zpx=0xB4, abs=0xAC, absx=0xBC),
    'LSR': dict(acc=0x4A, zp=0x46, zpx=0x56, abs=0x4E, absx=0x5E),
    'NOP': dict(imp=0xEA),
    'ORA': dict(imm=0x09, zp=0x05, zpx=0x15, abs=0x0D, absx=0x1D, absy=0x19, indx=0x01, indy=0x11),
    'TAX': dict(imp=0xAA), 'TXA': dict(imp=0x8A), 'DEX': dict(imp=0xCA), 'INX': dict(imp=0xE8),
    'TAY': dict(imp=0xA8), 'TYA': dict(imp=0x98), 'DEY': dict(imp=0x88), 'INY': dict(imp=0xC8),
    'ROL': dict(acc=0x2A, zp=0x26, zpx=0x36, abs=0x2E, absx=0x3E),
    'ROR': dict(acc=0x6A, zp=0x66, zpx=0x76, abs=0x6E, absx=0x7E),
    'RTI': dict(imp=0x40), 'RTS': dict(imp=0x60),
    'SBC': dict(imm=0xE9, zp=0xE5, zpx=0xF5, abs=0xED, absx=0xFD, absy=0xF9, indx=0xE1, indy=0xF1),
    'STA': dict(zp=0x85, zpx=0x95, abs=0x8D, absx=0x9D, absy=0x99, indx=0x81, indy=0x91),
    'TXS': dict(imp=0x9A), 'TSX': dict(imp=0xBA), 'PHA': dict(imp=0x48), 'PLA': dict(imp=0x68),
    'PHP': dict(imp=0x08), 'PLP': dict(imp=0x28),
    'STX': dict(zp=0x86, zpy=0x96, abs=0x8E),
    'STY': dict(zp=0x84, zpx=0x94, abs=0x8C),
}

DIRECTIVES_IGNORED_LINE = {'TITLE', 'SUBTTL', 'SEARCH', 'PRINTX', 'PURGE'}
DIRECTIVES_IGNORED = {'SALL', 'PAGE', 'XLIST', 'LIST', '.XCREF', '.CREF'}
CONDITIONALS = {'IFE', 'IFN', 'IF1', 'IF2', 'IFDEF', 'IFNDEF'}


class AsmError(Exception):
    pass


def norm(name):
    return name.upper()[:SYMLEN]


def match_bracket(text, i):
    """text[i] == '<'; return the index of the matching '>'."""
    depth = 0
    n = len(text)
    while i < n:
        c = text[i]
        if c == '<':
            depth += 1
        elif c == '>':
            depth -= 1
            if depth == 0:
                return i
        i += 1
    raise AsmError("unbalanced <")


def split_top(s, sep=','):
    """Split at sep outside <...>, (...) and "..."."""
    parts, depth, cur, inq = [], 0, [], False
    for c in s:
        if inq:
            cur.append(c)
            if c == '"':
                inq = False
            continue
        if c == '"':
            inq = True
        elif c in '<(':
            depth += 1
        elif c in '>)':
            depth -= 1
        elif c == sep and depth == 0:
            parts.append(''.join(cur))
            cur = []
            continue
        cur.append(c)
    parts.append(''.join(cur))
    return parts


def strip_comment(line):
    inq = False
    for i, c in enumerate(line):
        if c == '"':
            inq = not inq
        elif c == ';' and not inq:
            return line[:i]
    return line


def preprocess(src):
    """Remove COMMENT blocks and ; comments. Returns one string."""
    src = src.replace('\r\n', '\n').replace('\r', '\n').replace('\f', '')
    # The DT macro is defined with IRPC/IFDIF over a quote character; it is
    # built into this assembler instead, so drop its two-line definition.
    src = re.sub(r'(?m)^DEFINE\s+DT\(Q\),<\nIRPC\s+Q,<IFDIF <Q><">,<EXP "Q">>>\n', '', src)
    out = []
    lines = src.split('\n')
    i = 0
    while i < len(lines):
        line = lines[i]
        m = re.match(r'\s*COMMENT\s*(\S)', line, re.I)
        if m:
            delim = m.group(1)
            rest = line[m.end():]
            while delim not in rest:
                i += 1
                out.append('')
                rest = lines[i]
            out.append('')
            i += 1
            continue
        out.append(strip_comment(line))
        i += 1
    return '\n'.join(out)


class Assembler:
    def __init__(self):
        self.syms = {}          # name -> value
        self.kinds = {}         # name -> 'label' | 'equ'
        self.macros = {}        # name -> (params, body)
        self.image = {}         # address -> byte
        self.warnings = []
        self.printx = []

    # ------------------------------------------------------------ expressions
    def eval(self, s):
        """Evaluate an expression. Returns (value, known) where known means
        every symbol was defined earlier in this pass."""
        self._toks = self._tokenize(s)
        self._p = 0
        self._known = True
        v = self._expr()
        if self._p != len(self._toks):
            raise AsmError("junk in expression: %r" % s)
        return v, self._known

    def value(self, s):
        return self.eval(s)[0]

    def _tokenize(self, s):
        toks, i, n = [], 0, len(s)
        while i < n:
            c = s[i]
            if c in ' \t\n':
                i += 1
            elif c == '^':
                base = {'O': 8, 'D': 10, 'B': 2}[s[i + 1].upper()]
                j = i + 2
                while j < n and s[j].isdigit():
                    j += 1
                toks.append(('num', self._num(s[i + 2:j], base)))
                i = j
            elif c.isdigit():
                j = i
                while j < n and s[j].isdigit():
                    j += 1
                if j < n and s[j] == '.' and not (j + 1 < n and s[j + 1] in SYMCHARS):
                    toks.append(('num', int(s[i:j])))      # 10. is decimal
                    j += 1
                else:
                    toks.append(('num', self._num(s[i:j], self.radix)))
                i = j
            elif c == '"':
                j = s.index('"', i + 1)
                v = 0
                for ch in s[i + 1:j]:
                    v = (v << 7) | (ord(ch) & 0x7F)
                toks.append(('num', v))
                i = j + 1
            elif c == '.' and not (i + 1 < n and s[i + 1] in SYMCHARS):
                toks.append(('num', self.dot))
                i += 1
            elif c in SYMCHARS:
                j = i
                while j < n and s[j] in SYMCHARS:
                    j += 1
                toks.append(('sym', s[i:j]))
                i = j
            elif c in '+-*/&!<>':
                toks.append(('op', c))
                i += 1
            else:
                raise AsmError("bad character %r in expression %r" % (c, s))
        return toks

    @staticmethod
    def _num(digits, base):
        # MACRO-10 accepts 8 and 9 in octal numbers: digit * radix accumulates
        v = 0
        for d in digits:
            v = v * base + int(d)
        return v

    def _peek(self):
        return self._toks[self._p] if self._p < len(self._toks) else (None, None)

    def _expr(self):                     # + -
        v = self._term()
        while self._peek() in (('op', '+'), ('op', '-')):
            op = self._toks[self._p][1]
            self._p += 1
            r = self._term()
            v = v + r if op == '+' else v - r
        return v

    def _term(self):                     # * /
        v = self._logic()
        while self._peek() in (('op', '*'), ('op', '/')):
            op = self._toks[self._p][1]
            self._p += 1
            r = self._logic()
            if op == '*':
                v = v * r
            else:
                if r == 0:
                    if self.pass_no == 2:
                        raise AsmError("division by zero")
                    v = 0
                else:
                    q = abs(v) // abs(r)
                    v = q if (v >= 0) == (r >= 0) else -q
        return v

    def _logic(self):                    # & ! bind tighter than * / in MACRO-10
        v = self._unary()
        while self._peek() in (('op', '&'), ('op', '!')):
            op = self._toks[self._p][1]
            self._p += 1
            r = self._unary()
            v = (v & r) if op == '&' else (v | r)
        return v

    def _unary(self):
        t = self._peek()
        if t == ('op', '-'):
            self._p += 1
            return -self._unary()
        if t == ('op', '+'):
            self._p += 1
            return self._unary()
        if t == ('op', '<'):
            self._p += 1
            v = self._expr()
            if self._peek() != ('op', '>'):
                raise AsmError("missing >")
            self._p += 1
            return v
        if t[0] == 'num':
            self._p += 1
            return t[1]
        if t[0] == 'sym':
            self._p += 1
            name = norm(t[1])
            if name not in self.defined:
                self._known = False
            if name in self.syms:
                return self.syms[name]
            if self.pass_no == 2:
                raise AsmError("undefined symbol %s" % t[1])
            return 0
        raise AsmError("bad expression")

    # ---------------------------------------------------------------- symbols
    def define(self, name, value, kind):
        name = norm(name)
        if kind == 'label' and self.pass_no == 2 and self.syms.get(name) != value:
            raise AsmError("phase error at label %s: %s vs %s" % (name, self.syms.get(name), value))
        if kind == 'label' and self.pass_no == 1 and name in self.defined:
            raise AsmError("label %s defined twice" % name)
        self.syms[name] = value
        self.kinds[name] = kind
        self.defined.add(name)

    # ----------------------------------------------------------------- output
    def emit(self, b):
        if self.pass_no == 2:
            if not -256 <= b <= 255:
                self.warnings.append("line %d: byte value %d truncated" % (self.lineno, b))
            if self.loc in self.image and self.loc >= 0x200:
                self.warnings.append("line %d: address %04X written twice" % (self.lineno, self.loc))
            self.image[self.loc] = b & 0xFF
        self.loc += 1

    def emit_word(self, w):
        self.emit(w & 0xFF)
        self.emit((w >> 8) & 0xFF)

    # ----------------------------------------------------------------- driver
    def assemble(self, src):
        text = preprocess(src)
        for self.pass_no in (1, 2):
            self.loc = 0
            self.radix = 10
            self.defined = set()
            self.macros = {}
            self.lineno = 1
            self.run(text)
        return self

    def run(self, text):
        i, n = 0, len(text)
        while i < n:
            i = self.statement(text, i)

    def statement(self, text, i):
        """Parse one statement starting at text[i]; return the index after it."""
        n = len(text)
        while i < n and text[i] in ' \t':
            i += 1
        if i >= n:
            return n
        if text[i] == '\n':
            self.lineno += 1
            return i + 1
        eol = text.find('\n', i)
        if eol < 0:
            eol = n
        self.dot = self.loc
        try:
            m = re.match(r'[A-Za-z0-9.$%]+', text[i:eol])
            word = m.group(0) if m else ''
            j = i + len(word)
            k = j
            while k < eol and text[k] in ' \t':
                k += 1
            if word and not word[0].isdigit():
                # label
                if j < eol and text[j] == ':':
                    self.define(word, self.loc, 'label')
                    j += 1
                    while j < eol and text[j] in ':!':
                        j += 1
                    return j
                # assignment
                if k < eol and text[k] == '=':
                    k += 1
                    while k < eol and text[k] in '=:':
                        k += 1
                    v, _ = self.eval(text[k:eol])
                    self.define(word, v, 'equ')
                    return eol
                up = word.upper()
                rest = text[j:eol]
                if up in CONDITIONALS or up == 'REPEAT':
                    return self.conditional(up, text, j)
                if up == 'DEFINE':
                    return self.define_macro(text, j)
                if up in DIRECTIVES_IGNORED_LINE:
                    if up == 'PRINTX' and self.pass_no == 1:
                        self.printx.append(rest.strip())
                    return eol
                if up in DIRECTIVES_IGNORED:
                    return eol
                if up == 'END':
                    if rest.strip():
                        self.start = self.value(rest)
                    return len(text)            # end of the program
                if up == 'RADIX':
                    self.radix = int(rest.strip())      # always given in decimal
                    return eol
                if up == 'ORG':
                    v, known = self.eval(rest)
                    if not known:
                        raise AsmError("ORG needs a known value")
                    self.loc = v
                    return eol
                if up == 'BLOCK':
                    v, known = self.eval(rest)
                    if not known:
                        raise AsmError("BLOCK needs a known value")
                    self.loc += v
                    return eol
                if up == 'EXP':
                    for part in split_top(rest):
                        self.emit(self.value(part))
                    return eol
                if up == 'XWD':
                    lh, rh = split_top(rest)
                    if self.value(lh) != 0o1000:
                        raise AsmError("XWD only supported as XWD ^O1000,byte")
                    self.emit(self.value(rh))
                    return eol
                name = norm(word)
                if name in self.macros:
                    return self.call_macro(name, text, j, eol)
                if up == 'ADR':
                    arg = rest.strip()
                    if arg.startswith('(') and arg.endswith(')'):
                        arg = arg[1:-1]
                    self.emit_word(self.value(arg))
                    return eol
                if up in ('DT', 'DC'):
                    s = rest.strip()
                    if s.startswith('(') and s.endswith(')'):
                        s = s[1:-1].strip()
                    if not (s.startswith('"') and s.endswith('"')):
                        raise AsmError("%s needs a quoted string" % up)
                    chars = [ord(c) for c in s[1:-1]]
                    if up == 'DC':
                        chars[-1] |= 0x80
                    for c in chars:
                        self.emit(c)
                    return eol
                if self.instruction(up, rest):
                    return eol
            # otherwise a bare expression: one data byte
            self.emit(self.value(text[i:eol]))
            return eol
        except AsmError as e:
            raise AsmError("line %d: %s\n    %s" % (self.lineno, e, text[i:eol].strip()))

    def conditional(self, kind, text, j):
        """IFE/IFN expr,<body>  IF1,<body>  IFDEF sym,<body>  REPEAT n,<body>"""
        lt = text.index('<', j) if kind in ('IF1', 'IF2') else None
        if lt is None:
            # expression up to the first top-level comma
            depth, k = 0, j
            while True:
                c = text[k]
                if c == '<':
                    depth += 1
                elif c == '>':
                    depth -= 1
                elif c == ',' and depth == 0:
                    break
                elif c == '\n':
                    raise AsmError("conditional without body")
                k += 1
            arg = text[j:k]
            lt = text.index('<', k)
        gt = match_bracket(text, lt)
        body = text[lt + 1:gt]
        if kind == 'IFE':
            take = self.value(arg) == 0
        elif kind == 'IFN':
            take = self.value(arg) != 0
        elif kind == 'IF1':
            take = self.pass_no == 1
        elif kind == 'IF2':
            take = self.pass_no == 2
        elif kind == 'IFDEF':
            take = norm(arg.strip()) in self.defined
        elif kind == 'IFNDEF':
            take = norm(arg.strip()) not in self.defined
        else:  # REPEAT
            count = self.value(arg)
            start_line = self.lineno
            for _ in range(count):
                self.lineno = start_line
                self.run(body)
            self.lineno = start_line + body.count('\n')
            return gt + 1
        if take:
            self.run(body)
        else:
            self.lineno += body.count('\n')
        return gt + 1

    def define_macro(self, text, j):
        m = re.match(r'\s*([A-Za-z0-9.$%]+)\s*(\(([^)]*)\))?\s*,\s*<', text[j:])
        if not m:
            raise AsmError("bad DEFINE")
        name = norm(m.group(1))
        params = [p.strip().upper() for p in m.group(3).split(',')] if m.group(3) else []
        lt = j + m.end() - 1
        gt = match_bracket(text, lt)
        body = text[lt + 1:gt]
        self.macros[name] = (params, body)
        self.lineno += body.count('\n')
        return gt + 1

    def call_macro(self, name, text, j, eol):
        params, body = self.macros[name]
        k = j
        while k < eol and text[k] in ' \t':
            k += 1
        if k < eol and text[k] == '(' and params:
            depth, e = 0, k
            while True:
                if text[e] == '(':
                    depth += 1
                elif text[e] == ')':
                    depth -= 1
                    if depth == 0:
                        break
                e += 1
            argstr, end = text[k + 1:e], e + 1
        else:
            argstr, end = text[k:eol], eol
        args = []
        if params:
            for a in split_top(argstr):
                a = a.strip()
                if a.startswith('<') and a.endswith('>') and match_bracket(a, 0) == len(a) - 1:
                    a = a[1:-1]
                args.append(a)
        while len(args) < len(params):
            args.append('')
        expanded = body
        if params:
            sub = dict(zip(params, args))
            expanded = re.sub(r'[A-Za-z0-9.$%]+',
                              lambda mo: sub.get(mo.group(0).upper(), mo.group(0)), body)
        line = self.lineno
        self.run(expanded)
        self.lineno = line
        return end

    def instruction(self, up, operand):
        """Assemble a 6502 instruction. Returns False if 'up' is not one."""
        operand = operand.strip()
        mode_hint = None
        if up in _OPS:
            mn = up
        elif up == 'JMPD':
            mn, mode_hint = 'JMP', 'ind'
        elif up.endswith('DY') and up[:-2] in _OPS:
            mn, mode_hint = up[:-2], 'indy'
        elif up.endswith('DX') and up[:-2] in _OPS:
            mn, mode_hint = up[:-2], 'indx'
        elif up.endswith('I') and up[:-1] in _OPS and 'imm' in _OPS[up[:-1]]:
            mn, mode_hint = up[:-1], 'imm'
        else:
            return False
        modes = _OPS[mn]
        if mode_hint in ('imm', 'indy', 'indx'):
            v = self.value(operand)
            if mode_hint == 'imm':
                if self.pass_no == 2 and not -256 <= v <= 255:
                    self.warnings.append("line %d: immediate %d truncated" % (self.lineno, v))
            elif self.pass_no == 2 and not 0 <= v <= 255:
                raise AsmError("indirect operand not in zero page")
            self.emit(modes[mode_hint])
            self.emit(v & 0xFF)
            return True
        if mode_hint == 'ind':
            self.emit(modes['ind'])
            self.emit_word(self.value(operand))
            return True
        if operand == '':
            if 'imp' in modes:
                self.emit(modes['imp'])
                return True
            if 'acc' in modes:
                self.emit(modes['acc'])
                return True
            raise AsmError("%s needs an operand" % mn)
        parts = [p.strip() for p in split_top(operand)]
        while len(parts) > 1 and parts[-1] == '':
            parts.pop()                         # "LDA X,X," trailing comma
        if len(parts) == 1 and parts[0].upper() == 'A' and 'acc' in modes:
            self.emit(modes['acc'])
            return True
        if 'rel' in modes:
            target = self.value(parts[0])
            off = target - (self.loc + 2)
            if self.pass_no == 2 and not -128 <= off <= 127:
                raise AsmError("branch out of range (%d)" % off)
            self.emit(modes['rel'])
            self.emit(off & 0xFF)
            return True
        v, known = self.eval(parts[0])
        index = parts[1].upper() if len(parts) > 1 else ''
        if index not in ('', 'X', 'Y'):
            raise AsmError("bad index %r" % parts[1])
        zpmode = {'': 'zp', 'X': 'zpx', 'Y': 'zpy'}[index]
        absmode = {'': 'abs', 'X': 'absx', 'Y': 'absy'}[index]
        if known and 0 <= v < 256 and zpmode in modes:
            self.emit(modes[zpmode])
            self.emit(v)
        elif absmode in modes:
            self.emit(modes[absmode])
            self.emit_word(v)
        else:
            raise AsmError("addressing mode not available for %s" % mn)
        return True


def write_symbols(asm, path):
    rows = sorted(asm.syms.items(), key=lambda kv: (kv[1], kv[0]))
    with open(path, 'w', newline='\n') as f:
        f.write("; symbol table: NAME = value ; kind (label or equ)\n")
        for name, v in rows:
            if v < 0 or v > 0xFFFF:
                f.write("%-8s = %d ; %s\n" % (name, v, asm.kinds[name]))
            else:
                f.write("%-8s = $%04X ; %s\n" % (name, v, asm.kinds[name]))


if __name__ == '__main__':
    if len(sys.argv) < 2:
        print("usage: masm10.py source.asm [out.bin start end]")
        sys.exit(2)
    with open(sys.argv[1], encoding='latin-1') as f:
        a = Assembler().assemble(f.read())
    for w in a.warnings:
        print("warning:", w)
    print("assembled; %d bytes emitted" % len(a.image))
