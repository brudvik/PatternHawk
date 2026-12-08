#!/usr/bin/env python3
"""Build PatternHawk's C64 BASIC ROM images from Microsoft's 6502 BASIC 1.1.

Inputs:  m6502.asm (Microsoft's source, verbatim), c64-config.asm (the
         configuration), c64-ext.asm (PatternHawk's additions), PATCHES below.
Outputs: basic-c64.bin       8192 bytes, $A000-$BFFF
         basic-c64-e000.bin  the second segment, from $E000 (see C64HI)
         basic-c64-calls.bin pairs of 16-bit little-endian addresses: Commodore's BASIC
                             routine, this build's (see COMMODORE_CALLS)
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
    ("NEWSTT goes to the next statement through the vector IGONE ($0308), as "
     "C64 BASIC does: BASIC extensions in tunes point it at their own code to "
     "add statements. C64RUN points it at GONE.",
     "\tBCC\tGONE\n\tINC\tTXTPTR+1\nGONE:\tJSR\tCHRGET",
     "\tBCC\tXGONE\n\tINC\tTXTPTR+1\nXGONE:\nIFN\tC64,<\tJMPD\tIGONE>\n"
     "GONE:\tJSR\tCHRGET"),
    ("The same for a statement after a colon.",
     "\tBEQ\tGONE\t\t;IF A \":\" CONTINUE STATEMENT",
     "\tBEQ\tXGONE\t\t;IF A \":\" CONTINUE STATEMENT"),
    ("EVAL reads a term through the vector IEVAL ($030A), as C64 BASIC does: "
     "BASIC extensions point it at their own code to add functions or number "
     "forms such as $1A00. C64RUN points it at XEVAL.",
     "EVAL:\tCLR\tVALTYP\t\t;ASSUME VALUE WILL BE NUMERIC.\n",
     "EVAL:\nIFN\tC64,<\tJMPD\tIEVAL>\nXEVAL:\tCLR\tVALTYP\t\t;ASSUME VALUE WILL BE NUMERIC.\n"),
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


# Commodore's C64 BASIC V2 grew out of Microsoft's 6502 BASIC, so its routines are Microsoft's, at other
# addresses. Machine code in BASIC tunes calls them by Commodore's address (JSR $AEFD to check for a comma,
# JSR $B7F7 for an address, ...). The host sends a JSR or JMP from RAM to one of these addresses to the routine
# of this build. The addresses are those documented in C64 memory maps (no Commodore code is used); each pair
# was checked against the offset of its neighbours. Only routines that work the same in both are listed: ERROR,
# for one, takes an error number on a C64 and an offset here, and is left out. "LABEL+n" is n bytes into LABEL.
COMMODORE_CALLS = [
    (0xA408, "REASON"),   # room for A(low)/Y(high) bytes on the stack of strings and arrays
    (0xA533, "LNKPRG"),   # relink the program lines
    (0xA613, "FNDLIN"),   # find line LINNUM
    (0xA659, "RUNC"),     # TXTPTR to the start, CLR
    (0xA65E, "CLEAR"),    # the CLR statement
    (0xA660, "CLEARC"),   # CLR
    (0xA68E, "STXTPT"),   # TXTPTR to the start of the program
    (0xA7AE, "NEWSTT"),   # go on with the next statement
    (0xA7E1, "XGONE"),    # the next statement, through IGONE ($0308)
    (0xA7E4, "GONE"),     # IGONE's own target: CHRGET, run the statement, NEWSTT
    (0xA7E7, "GONE+3"),   # run the statement whose first character CHRGET got, NEWSTT
    (0xA7ED, "GONE3"),    # JSR: run the statement whose first character CHRGET got
    (0xA8F8, "DATA"),     # skip to the end of the statement
    (0xA906, "DATAN"),    # offset of the end of the statement in Y
    (0xA909, "REMN"),     # offset of the end of the line in Y
    (0xAAD7, "CRDO"),     # print a new line
    (0xAB1E, "STROUT"),   # print the zero-terminated string at A(low)/Y(high)
    (0xAB3B, "OUTSPC"),   # print a space (cursor right)
    (0xAB45, "OUTQST"),   # print "?"
    (0xAB47, "OUTDO"),    # print the character in A
    (0xAD8A, "FRMNUM"),   # evaluate a numeric expression into FAC
    (0xAD8D, "CHKNUM"),   # TYPE MISMATCH unless numeric
    (0xAD8F, "CHKSTR"),   # TYPE MISMATCH unless a string
    (0xAD9E, "FRMEVL"),   # evaluate any expression
    (0xADA6, "FRMEV1+2"), # the same, TXTPTR not backed up
    (0xAE83, "EVAL"),     # evaluate one term, through IEVAL ($030A)
    (0xAE86, "XEVAL"),    # IEVAL's own target
    (0xAE8A, "EVAL0"),    # the same, VALTYP already set
    (0xAE8D, "EVAL0+3"),  # the same after CHRGET: a number if C=0
    (0xAEF1, "PARCHK"),   # an expression in parentheses
    (0xAEF7, "CHKCLS"),   # check for ")"
    (0xAEFA, "CHKOPN"),   # check for "("
    (0xAEFD, "CHKCOM"),   # check for ","
    (0xAEFF, "SYNCHR"),   # check for the character in A
    (0xAF08, "SNERR"),    # ?SYNTAX ERROR
    (0xB08B, "PTRGET"),   # find or make a variable
    (0xB1BF, "AYINT"),    # FAC to a signed 16-bit integer in $64/$65
    (0xB248, "FCERR"),    # ?ILLEGAL QUANTITY ERROR
    (0xB391, "GIVAYF"),   # A(high)/Y(low) to FAC
    (0xB3A2, "SNGFLT"),   # Y to FAC
    (0xB6A3, "FRESTR"),   # free a temporary string; length in A, address in $22/$23
    (0xB79B, "GTBYTC"),   # CHRGET, then GETBYT
    (0xB79E, "GETBYT"),   # evaluate 0..255 into X
    (0xB7A1, "CONINT"),   # FAC to 0..255 in X
    (0xB7EB, "GETNUM"),   # an address into $14/$15, a comma, a byte into X
    (0xB7F1, "COMBYT"),   # a comma, a byte into X
    (0xB7F7, "GETADR"),   # FAC to 0..65535 in $14/$15
    (0xB850, "FSUB"),     # FAC = memory at A(low)/Y(high) - FAC
    (0xB867, "FADD"),     # FAC = memory at A(low)/Y(high) + FAC
    (0xB86A, "FADDT"),    # FAC = ARG + FAC
    (0xBA28, "FMULT"),    # FAC = memory at A(low)/Y(high) * FAC
    (0xBAE2, "MUL10"),    # FAC = FAC * 10
    (0xBAFE, "DIV10"),    # FAC = FAC / 10
    (0xBB0F, "FDIV"),     # FAC = memory at A(low)/Y(high) / FAC
    (0xBBA2, "MOVFM"),    # FAC from memory at A(low)/Y(high)
    (0xBBD4, "MOVMF"),    # FAC to memory at X(low)/Y(high)
    (0xBBFC, "MOVFA"),    # FAC = ARG
    (0xBC0C, "MOVAF"),    # ARG = FAC, rounded
    (0xBC1B, "ROUND"),    # round FAC
    (0xBC2B, "SIGN"),     # the sign of FAC in A: 1, 0 or $FF
    (0xBC3C, "FLOAT"),    # FAC = the signed byte in A
    (0xBC5B, "FCOMP"),    # compare FAC with memory at A(low)/Y(high)
    (0xBC9B, "QINT"),     # FAC to a 32-bit integer
    (0xBCCC, "INT"),      # FAC = INT(FAC)
    (0xBCF3, "FIN"),      # read a number from the text into FAC
    (0xBD7E, "FINLOG"),   # FAC = FAC * 10 + the digit value in A (FAC saved in ARG)
    (0xBDCD, "LINPRT"),   # print A(high)/X(low) as a number
    (0xBDDD, "FOUT"),     # FAC to a string at $0100
]


def commodore_calls(asm):
    """COMMODORE_CALLS resolved: Commodore's address -> this build's."""
    out = []
    for commodore, label in COMMODORE_CALLS:
        name, _, plus = label.partition("+")
        out.append((commodore, asm.syms[name] + int(plus or 0)))
    return out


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
        "commodore_calls": {"$%04X" % c: "$%04X" % m for c, m in commodore_calls(asm)},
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
    if asm.warnings:
        # An address written twice (overlapping blocks) or a value truncated means a wrong binary: write nothing.
        sys.exit("build.py: %d warning(s); nothing written" % len(asm.warnings))
    print("$A000-$%04X: %d bytes used, %d free" % (lo_top - 1, lo_top - LO_START, LO_END - lo_top))
    print("$E000-$%04X: %d bytes" % (HI_START + len(rom_hi) - 1, len(rom_hi)))
    print("total %d bytes; page zero $%02X-$%02X" % (
        lo_top - LO_START + len(rom_hi),
        min(a for a in asm.image if a < 0x100), asm.syms['RNDX'] + 4))
    info = entry_points(asm)
    info["rom"]["basic-c64-e000.bin"]["size"] = len(rom_hi)
    calls = b"".join(c.to_bytes(2, "little") + m.to_bytes(2, "little") for c, m in commodore_calls(asm))
    out = {'basic-c64.bin': rom_lo, 'basic-c64-e000.bin': rom_hi, 'basic-c64-calls.bin': calls,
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
