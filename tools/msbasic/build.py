#!/usr/bin/env python3
"""Build PatternHawk's C64 BASIC ROM images from Microsoft's 6502 BASIC 1.1.

Inputs:  m6502.asm (Microsoft's source, verbatim), c64-config.asm (the
         configuration), c64-ext.asm (PatternHawk's additions), PATCHES below.
Outputs: basic-c64.bin       8192 bytes, $A000-$BFFF
         basic-c64-e000.bin  the second segment, from $E000 (see C64HI)
         basic-c64.sym       symbol table (labels and assignments)

    python build.py            build and write the files
    python build.py --check    build and compare with the files on disk
"""

import json
import os
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)
import masm10  # noqa: E402

LO_START, LO_END = 0xA000, 0xC000      # basic-c64.bin
HI_START, HI_END = 0xE000, 0xE800      # basic-c64-e000.bin (must stay below
                                       # PatternHawk's KERNAL routines at $EA31)

# Source patches: (why, exact old text, new text). Each old text must occur
# exactly once in m6502.asm. Keep this list short; prefer c64-config.asm.
PATCHES = [
    ("PEEK: the PET build returns 0 for PEEK of the BASIC ROM (from ROMLOC "
     "up to LASTWR). C64 BASIC has no such protection; off when C64=1.",
     "\tLDYI\t0\nIFE\tREALIO-3,<\n\tCMPI\tROMLOC/256",
     "\tLDYI\t0\nIFE\t<REALIO-3>!C64,<\n\tCMPI\tROMLOC/256"),
    ("WAIT 6502,N: the PET build writes MICROSOFT! to the PET screen at $8000 "
     "instead of waiting. C64 BASIC V2 has no such easter egg; off when C64=1, "
     "so WAIT 6502,N waits on address 6502 as on a C64.",
     "IFN\tREALIO-3,<ZSTORDO=STORDO>\nIFE\tREALIO-3,<\nZSTORD:!",
     "IFN\t<REALIO-3>!C64,<ZSTORDO=STORDO>\nIFE\t<REALIO-3>!C64,<\nZSTORD:!"),
    ("Second ROM segment: SIN, COS, TAN, ATN and everything after them (cold "
     "start, CHRGET image, banner, then c64-ext.asm) go to C64HI ($E000): the "
     "Commodore build does not fit in $A000-$BFFF (C64 BASIC does the same).",
     "PAGE\nSUBTTL\tSINE, COSINE AND TANGENT FUNCTIONS.\n",
     "PAGE\n\tORG\tC64HI\nSUBTTL\tSINE, COSINE AND TANGENT FUNCTIONS.\n"),
    # The next four make page zero below LINNUM ($14) the same as C64 BASIC
    # V2's too: $03/$05 the AYINT/GIVAYF vectors, $07 CHARAC, $08 ENDCHR,
    # $09/$0A unused (TRMPOS and VERCK on a C64), $0B COUNT ... $0F DORES
    # (GARBFL on a C64) ... $13 CHANNL. Tunes read these: one takes its SID
    # volume from $0F, which BASIC's CRUNCH leaves at 4 after RUN is typed.
    ("Page zero from $03: the C64's AYINT and GIVAYF vectors; the USR jump "
     "moves to $0310 as on a C64 (USRPOK in c64-config.asm).",
     "IFN\tROMSW,<\nUSRPOK: JMP\tFCERR>",
     "IFN\tROMSW!C64,<\nIFE\tC64,<\nUSRPOK: JMP\tFCERR>\nIFN\tC64,<\n"
     "ADRAYI: BLOCK\t2\nADRGAY: BLOCK\t2>>"),
    ("Page zero: two bytes after ENDCHR, where the C64 has TRMPOS and VERCK, "
     "so that COUNT lands on $0B and DORES on $0F.",
     "ENDCHR: BLOCK\t1\t\t;THE OTHER DELIMITING CHARACTER.\n",
     "ENDCHR: BLOCK\t1\t\t;THE OTHER DELIMITING CHARACTER.\n"
     "IFN\tC64,<\tBLOCK\t2>\n"),
    ("Page zero: CNTWFL (output suppression by ^O) moves to $0313, unused on "
     "a C64 (C64 BASIC has no such flag), so that CHANNL lands on $13.",
     "IFN\tREALIO,<\nCNTWFL: BLOCK\t1>",
     "IFN\tREALIO,<\nIFE\tC64,<\nCNTWFL: BLOCK\t1>>"),
    ("Page zero: LINWID and NCMWID (line width, last comma field) move into "
     "the ROM (c64-ext.asm): on a C64 they are constants, and INIT's stores "
     "to them then go to the RAM under the ROM. LINNUM stays on $14.",
     "LINWID: LINLEN\t\t\t;LENGTH OF LINE (WIDTH).\nNCMWID: NCMPOS",
     "IFE\tC64,<\nLINWID: LINLEN\t\t\t;LENGTH OF LINE (WIDTH).\nNCMWID: NCMPOS>"),
]


def read(name):
    with open(os.path.join(HERE, name), encoding='latin-1') as f:
        return f.read().replace('\r\n', '\n')


def config_sections():
    sections, cur = {}, None
    for line in read('c64-config.asm').split('\n'):
        if line.startswith(';=== '):
            cur = line[5:].split(':')[0].strip()
            sections[cur] = []
        elif cur:
            sections[cur].append(line)
    return {k: '\n'.join(v) + '\n' for k, v in sections.items()}


def insert_before(src, anchor, text):
    if src.count(anchor) < 1:
        raise SystemExit("anchor not found: %r" % anchor)
    i = src.index(anchor)
    return src[:i] + text + src[i:]


def make_source():
    """The Microsoft source with the configuration, patches and extensions."""
    src = read('m6502.asm')
    cfg = config_sections()
    # PRE: right after the "REALIO=4" line near the top
    line_end = src.index('\n', src.index('\nREALIO=4') + 1) + 1
    src = src[:line_end] + cfg['PRE'] + src[line_end:]
    # POST: before the first "IFE RORSW,<", i.e. after the per-machine blocks
    src = insert_before(src, '\nIFE\tRORSW,<', '\n' + cfg['POST'])
    for why, old, new in PATCHES:
        if src.count(old) != 1:
            raise SystemExit("patch does not apply exactly once: %s" % why)
        src = src.replace(old, new)
    # PatternHawk's additions go before the final "END $Z+START"
    return insert_before(src, '\n\tEND\t', '\n' + read('c64-ext.asm'))


def build():
    asm = masm10.Assembler().assemble(make_source())
    lo = [a for a in asm.image if LO_START <= a < LO_END]
    hi = [a for a in asm.image if HI_START <= a < HI_END]
    stray = sorted(a for a in asm.image
                   if a >= 0x200 and not (LO_START <= a < LO_END or HI_START <= a < HI_END))
    if stray:
        raise SystemExit("bytes outside the ROM segments: $%04X.." % stray[0])
    lo_top, hi_top = max(lo) + 1, max(hi) + 1
    rom_lo = bytes(asm.image.get(a, 0) for a in range(LO_START, LO_END))
    rom_hi = bytes(asm.image.get(a, 0) for a in range(HI_START, hi_top))
    return asm, rom_lo, rom_hi, lo_top


def entry_points(asm):
    """What a host (PatternHawk's C64) needs, with addresses from this build."""
    s = asm.syms

    def h(name, digits=4):
        return "$%0*X" % (digits, s[name])

    return {
        "rom": {
            "basic-c64.bin": {"load": "$A000", "size": 0x2000},
            "basic-c64-e000.bin": {"load": "$E000", "size": None},
        },
        "entry": {
            "INIT": {"address": h("INIT"), "use": "cold start; JMP here once, before loading the "
                     "program (it tests and overwrites RAM $0801-$7FFF). Sets the stack, copies "
                     "CHRGET to $73, sets TXTTAB=$0801, MEMSIZ=first RAM byte that fails or $8000, "
                     "prints the banner and \"READY.\", then waits in CHRIN ($FFCF). No prompts."},
            "C64RUN": {"address": h("C64RUN"), "use": "run the program at TXTTAB after the host "
                       "has set VARTAB ($2D) to the end of the loaded data: relinks, CLR, RUN"},
            "READY": {"address": h("READY"), "use": "print READY. and read direct-mode lines "
                      "(MAIN, via CHRIN); where END, errors and the end of the program go"},
            "MAIN": {"address": h("MAIN"), "use": "direct-mode line loop without the READY. message"},
            "NEWSTT": {"address": h("NEWSTT"), "use": "execute the next statement at TXTPTR"},
            "RUNC": {"address": h("RUNC"), "use": "JSR: TXTPTR=TXTTAB-1 and CLR (keeps the return address)"},
            "CLEARC": {"address": h("CLEARC"), "use": "JSR: CLR without moving TXTPTR"},
            "LNKPRG": {"address": h("LNKPRG"), "use": "JSR: recompute the line links from TXTTAB"},
            "STXTPT": {"address": h("STXTPT"), "use": "JSR: TXTPTR=TXTTAB-1"},
            "ERROR": {"address": h("ERROR"), "use": "JMP with X = offset into ERRTAB"},
            "RUN_statement": {"address": h("RUN"), "use": "the RUN statement handler (entered by the "
                              "dispatcher after CHRGET, not by a host)"},
            "C64SYS": {"address": h("C64SYS"), "use": "SYS statement (C64 semantics, $030C-$030F)"},
            "C64STP": {"address": h("C64STP"), "use": "STOP check before each statement: JSR $FFE1, "
                       "break if Z=1"},
            "USRPOK": {"address": h("USRPOK", 4), "use": "USR: JMP at $03, target at $04/$05 "
                       "(C64: $0310-$0312); INIT points it at ?ILLEGAL QUANTITY"},
            "FRMNUM": {"address": h("FRMNUM"), "use": "evaluate a numeric expression into FAC"},
            "GETADR": {"address": h("GETADR"), "use": "FAC to 0..65535 in POKER ($14/$15)"},
            "GETBYT": {"address": h("GETBYT"), "use": "evaluate an expression 0..255 into X"},
            "AYINT": {"address": h("AYINT"), "use": "FAC to signed 16-bit in $64(high)/$65(low)"},
            "GIVAYF": {"address": h("GIVAYF"), "use": "signed 16-bit A(high) Y(low) to FAC"},
            "STROUT": {"address": h("STROUT"), "use": "print the zero-terminated string at A(low) Y(high)"},
        },
        "zeropage": {name: h(name, 4) for name in (
            "TXTTAB", "VARTAB", "ARYTAB", "STREND", "FRETOP", "FRESPC", "MEMSIZ", "CURLIN",
            "OLDLIN", "OLDTXT", "DATLIN", "DATPTR", "INPPTR", "VARNAM", "VARPNT", "FORPNT",
            "LINNUM", "CHANNL", "TEMPPT", "INDEX1", "FAC", "ARGEXP", "CHRGET", "CHRGOT",
            "TXTPTR", "RNDX", "BUF", "CQSTAT", "CQTIMR", "TRMPOS")},
        "kernal": {
            "$FFD2": {"name": "CHROUT", "called_from": "OUTDO", "in": "A=character (CR is always "
                      "followed by LF; $1D cursor right after numbers and for , TAB SPC)",
                      "keep": "A X Y", "also": "keep the cursor column in $D3 (POS, TAB, comma)"},
            "$FFCF": {"name": "CHRIN", "called_from": "INCHR/INLIN (direct mode, INPUT, INPUT#)",
                      "out": "A=next character; the line ends with A=13; at most 80 before it",
                      "keep": "X", "also": "A=$0F toggles output suppression"},
            "$FFE4": {"name": "GETIN", "called_from": "GET, GET#", "out": "A=character or 0"},
            "$FFE1": {"name": "STOP", "called_from": "C64STP (every statement, LIST)",
                      "out": "Z=1 if STOP is pressed (then BREAK IN line)", "keep": "X Y"},
            "$FFC6": {"name": "CHKIN", "called_from": "GET#, INPUT#", "in": "X=file number",
                      "keep": "X"},
            "$FFC9": {"name": "CHKOUT", "called_from": "PRINT#, CMD", "in": "X=file number",
                      "keep": "X"},
            "$FFCC": {"name": "CLRCHN", "called_from": "after PRINT#/INPUT#/GET#, errors with a "
                      "channel open", "in": "A=channel (ignore)"},
            "$FFE7": {"name": "CLALL", "called_from": "CLEARC (CLR, RUN, NEW, editing, C64RUN)"},
        },
        "memory_used_directly": {
            "$0090": "ST (read by INPUT# and the ST variable)",
            "$00A0-$00A2": "jiffy clock, high byte first: TI reads, TI$= writes (SEI ... CLI)",
            "$00D3": "cursor column (POS, TAB, comma)",
            "$DC04,$DC08,$DC05,$DC09": "read by RND(0)",
            "$030C-$030F": "SYS registers A, X, Y, P",
            "$0200-$0250": "BUF, the input line",
            "$01FC-$01FF": "line link and number in front of BUF",
        },
    }


def main():
    asm, rom_lo, rom_hi, lo_top = build()
    for w in asm.warnings:
        print("warning:", w)
    print("$A000-$%04X: %d bytes used, %d free" % (lo_top - 1, lo_top - LO_START, LO_END - lo_top))
    print("$E000-$%04X: %d bytes" % (HI_START + len(rom_hi) - 1, len(rom_hi)))
    print("total %d bytes; page zero $%02X-$%02X" % (
        lo_top - LO_START + len(rom_hi),
        min(a for a in asm.image if a < 0x100), asm.syms['RNDX'] + 4))
    info = entry_points(asm)
    info["rom"]["basic-c64-e000.bin"]["size"] = len(rom_hi)
    out = {'basic-c64.bin': rom_lo, 'basic-c64-e000.bin': rom_hi,
           'entry.json': (json.dumps(info, indent=2) + '\n').encode()}
    if '--check' in sys.argv:
        ok = True
        for name, data in out.items():
            with open(os.path.join(HERE, name), 'rb') as f:
                same = f.read() == data
            print("%s %s" % (name, "matches" if same else "DIFFERS"))
            ok &= same
        sys.exit(0 if ok else 1)
    for name, data in out.items():
        with open(os.path.join(HERE, name), 'wb') as f:
            f.write(data)
    masm10.write_symbols(asm, os.path.join(HERE, 'basic-c64.sym'))
    print("wrote %s, basic-c64.sym" % ", ".join(out))


if __name__ == '__main__':
    main()
