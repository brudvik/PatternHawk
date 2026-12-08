# Microsoft 6502 BASIC 1.1 for PatternHawk's C64

ROM images of Microsoft's 6502 BASIC, configured for a Commodore 64-like
machine, so that PatternHawk's SID player can run the BASIC programs in RSID
tunes with the BASIC flag. No Commodore ROM is used or needed: everything here
is built from Microsoft's source and PatternHawk's own configuration and code.

## Origin and licence

- `m6502.asm` is Microsoft's source of BASIC M6502 8K version 1.1 (1978), copied
  verbatim from <https://github.com/microsoft/BASIC-M6502> (commit 7460af2,
  SHA-256 `b4a04c099c4cb866…`). MIT licence, `LICENSE-Microsoft.txt`,
  Copyright (c) Microsoft Corporation. Its `REALIO=3` configuration is the
  Commodore one, from which PET BASIC came and, later, C64 BASIC V2.
- Everything else in this folder is PatternHawk's (MIT): the assembler
  (`masm10.py`), the configuration (`c64-config.asm`), the additions
  (`c64-ext.asm`), three small source patches (`PATCHES` in `build.py`), the
  test (`test_basic.py`).
- The ROM images are a build of Microsoft's code, so wherever they ship,
  Microsoft's copyright and MIT notice must go with them (the About dialog's
  third-party licences).

## Files

| File | What |
|---|---|
| `basic-c64.bin` | 8192 bytes for $A000-$BFFF (8115 used, padded with 0) |
| `basic-c64-e000.bin` | 644 bytes for $E000-$E283 |
| `basic-c64-calls.bin` | Commodore's address of a BASIC routine and this build's, 2+2 bytes little-endian each (see below) |
| `basic-c64.sym` | every label and assignment: `NAME = $XXXX ; label/equ` |
| `entry.json` | entry points, page zero, KERNAL contract (generated) |
| `build.py` | `python build.py` rebuilds all of the above; `--check` compares |
| `masm10.py` | the MACRO-10 subset assembler |
| `test_basic.py` | 6502 emulator with stub KERNAL, and the tests |

Python 3, standard library only.

## What PatternHawk changed

Only configuration, three patches and additions; `m6502.asm` stays verbatim.
`build.py` inserts the two sections of `c64-config.asm` into the source (PRE
after the `REALIO=4` line, POST after the per-machine blocks), applies
`PATCHES` (each must match exactly once) and puts `c64-ext.asm` before the
final `END`.

Configuration (`REALIO=3`, Commodore, otherwise as Microsoft set it: TIME,
EXTIO, DISKO, 5-byte floats, integer arrays, 40 columns, `BUF` at $0200, stack
top $01FB as on the PET):

| Symbol | PET (source) | C64 build | Why |
|---|---|---|---|
| page zero origin | 0 | 3 | $00/$01 is the 6510 port. With 3, `TXTTAB` lands on $2B and every address from $14 to $8F equals C64 BASIC V2's |
| `ROMLOC` | $C000 | $A000 | |
| `RAMLOC` | $0400 | $0800 | program text at $0801 |
| `CQTIMR` | $8D | $A0 | jiffy clock; high byte first in both |
| `CQSTAT` | $96 | $90 | ST |
| `TRMPOS` | $C6 | $D3 | cursor column, kept by the KERNAL |
| `CQHTIM` | $E844 | $DC04 | RND(0) seed from CIA 1 |
| `CQSYS` | $FFDE | `C64SYS` | the PET KERNAL took whole statements at $FFC0/$FFC3/$FFD5/$FFD8/$FFDB/$FFDE |
| `CQOPEN` `CQCLOS` `CQLOAD` `CQSAVE` `CQVERF` | $FFC0.. | `DATA` | OPEN, CLOSE, LOAD, SAVE, VERIFY skip their statement (no files) |
| `ISCNTC` | $FFE1 | `C64STP` | C64-style STOP check |
| `LNGERR` | 0 | 1 | long error messages, as PET and C64 |

Patches (only with `C64=1`): PEEK of the BASIC ROM is no longer forced to 0
(PET copy protection); `WAIT 6502,n` waits instead of writing MICROSOFT! to
$8000 (PET easter egg); `ORG $E000` before SIN/COS/TAN/ATN; page zero as on a
C64; and NEWSTT and EVAL go through the vectors IGONE ($0308) and IEVAL
($030A), as on a C64 (see "BASIC extensions" below).

### Size: it does not fit in 8 KB

The Commodore build is 8683 bytes (the real C64 BASIC does not fit either: it
continues at $E000-$E4D2). Split like the C64's:

- $A000-$BFA5: everything up to and including RND (90 bytes free);
- $E000-$E26F: SIN, COS, TAN, ATN, the cold start, the CHRGET image and banner,
  then `c64-ext.asm` (SYS, the STOP check, C64RUN). PatternHawk's KERNAL
  stand-ins start at $EA31, so $E000-$E9FF is free.

To fit everything in $A000-$BFFF instead, 491 bytes would have to go without
changing any token: e.g. TI/TI$ (about 170 bytes), the direct-mode editor
(CRUNCH, line insertion, LIST: about 400), or the PET-style error texts
(back to two letters, about 210). Dropping DISKO or EXTIO is not an option:
their keywords are in the token table, and removing them renumbers every
later token.

## Using it from a host (PatternHawk)

1. Map `basic-c64.bin` at $A000 and `basic-c64-e000.bin` at $E000 (ROM, with
   $01=$37 as after a reset). The KERNAL routines below must exist.
2. Cold start: `JMP INIT` ($E13E) with RAM cleared, **before** loading the
   tune: INIT tests RAM from $0801 up, writing $55 and $AA into every byte, up
   to the first byte that fails or $8000. No questions are asked in the
   Commodore configuration (MEMORY SIZE and TERMINAL WIDTH exist only for the
   other machines). It prints `### COMMODORE BASIC ###`, `30719 BYTES FREE`,
   `READY.` and calls CHRIN ($FFCF): the first CHRIN call means "ready"
   (about 311,000 instructions).
3. Optional, for C64 memory: `MEMSIZ` ($37/$38) = $A000 (INIT stops at $8000).
4. Load the program to $0801 (the tune's load address) and set `VARTAB`
   ($2D/$2E) to the end of the loaded data, as the C64's LOAD does, so that
   machine code after the BASIC text is not overwritten by variables.
5. `JMP C64RUN` ($E251): relinks the lines, CLR (FRETOP=MEMSIZ, variables,
   DATA pointer, stack), runs from the first line.
6. When the program ends (END, last line, error, STOP key) BASIC goes to
   `READY` ($A389) and calls CHRIN again. An empty line just asks again.

PatternHawk's C64 (`src/PatternHawk.Decoding.Sid`) does this in
`SidPlayer.ColdStartBasic` and `RunBasic`, clears $0800-$9FFF after INIT (as
after power-on; some HVSC files lack the two zero bytes that end a program),
and answers the KERNAL calls with its own routines: CHRIN waits with
interrupts on (as a C64 waits for the keyboard), GETIN has no key, STOP is
never pressed, and CHROUT and PLOT ($FFF0) go to a screen editor of its own
(`C64Machine.Screen.cs`): characters land in screen memory at the page in
$0288 with colours in colour RAM, as tunes that PEEK the screen, or move it
onto the SID with POKE 648,212, expect.

### Entry points (see `entry.json` and `basic-c64.sym`)

| Name | Address | |
|---|---|---|
| `INIT` | $E13E | cold start |
| `C64RUN` | $E251 | run the program at TXTTAB (host entry) |
| `READY` | $A389 | print READY., then `MAIN` ($A392) reads lines through CHRIN |
| `NEWSTT` | $A6C4 | execute the statement at TXTPTR |
| `RUNC` / `CLEARC` / `LNKPRG` | $A572 / $A579 / $A442 | JSR: TXTPTR=TXTTAB-1 and CLR / CLR / relink |
| `ERROR` | $A357 | JMP with X = offset into ERRTAB |
| `RUN` | $A784 | the RUN statement (from the dispatcher only) |
| `C64SYS` / `C64STP` | $E20C / $E247 | SYS statement / STOP check |
| `FRMNUM` `GETADR` `GETBYT` | $AC8A $B6D1 $B677 | evaluate: number to FAC / to POKER $14 / to X |
| `AYINT` `GIVAYF` | $B099 $B26C | FAC to $64(hi)/$65(lo) / A(hi) Y(lo) to FAC |
| `STROUT` | $AA1B | print string at A(lo) Y(hi), zero-terminated |

### Page zero

From $14 to $8F every location is where C64 BASIC V2 has it, so programs that
POKE 55/56 (MEMSIZ), PEEK 43/44 (TXTTAB) or 45/46 (VARTAB) work:

| | | | |
|---|---|---|---|
| `LINNUM`/`POKER` $14 | `TEMPPT` $16 | `INDEX1` $22 | `TXTTAB` $2B |
| `VARTAB` $2D | `ARYTAB` $2F | `STREND` $31 | `FRETOP` $33 |
| `FRESPC` $35 | `MEMSIZ` $37 | `CURLIN` $39 | `OLDLIN` $3B |
| `OLDTXT` $3D | `DATLIN` $3F | `DATPTR` $41 | `INPPTR` $43 |
| `VARNAM` $45 | `VARPNT` $47 | `FORPNT` $49 | `FAC` $61-$66 |
| `ARG` $69-$6E | `CHRGET` $73 | `TXTPTR` $7A | `RNDX` $8B-$8F |

Below $14 it is the same as on a C64 too (patches in `build.py`): $03/$05 the
AYINT and GIVAYF vectors (set by C64RUN), $07 `CHARAC`, $08 `ENDCHR`, $09/$0A
unused (TRMPOS and VERCK on a C64), $0B `COUNT`, $0C `DIMFLG`, $0D `VALTYP`,
$0E `INTFLG`, $0F `DORES` (GARBFL on a C64; C64RUN sets it to 4, as CRUNCH
leaves it after RUN is typed, and one HVSC tune takes its SID volume from it),
$10 `SUBFLG`, $11 `INPFLG`, $12 `TANSGN`, $13 `CHANNL`. Moved out of page
zero: the USR jump to $0310-$0312 (as on a C64), the output suppression flag
`CNTWFL` to $0313 (unused on a C64), and the line width and last comma column
(`LINWID`, `NCMWID`) into the ROM, where the C64 has them as constants. Also
used: $FF-$10F (`FBUFFR`), $0200-$0250 (`BUF`), $01FC-$01FF, $90 (ST), $A0-$A2
(TI), $D3 (cursor column), $030C-$030F (SYS).

### KERNAL routines it calls

| Address | Routine | Called from | Contract |
|---|---|---|---|
| $FFD2 | CHROUT | every output | A = character. Keep A, X and Y. Keep the cursor column in $D3 (CR sets 0; printable characters and $1D add 1). BASIC sends CR followed by LF for every new line, and $1D (cursor right) after numbers and for `,` `TAB` `SPC` |
| $FFCF | CHRIN | direct mode, INPUT, INPUT# | return the next character in A, the line ending with 13; at most 80 characters before it. Keep X. ($0F toggles output suppression.) An empty line at INPUT ends the program, as on a C64 |
| $FFE4 | GETIN | GET, GET# | A = character, 0 if none |
| $FFE1 | STOP | before every statement, each LIST line | Z=1 if STOP is pressed (BREAK IN line). Keep X and Y |
| $FFC6 / $FFC9 | CHKIN / CHKOUT | GET#, INPUT# / PRINT#, CMD | X = file number; keep X. Errors are not checked |
| $FFCC | CLRCHN | after those, and on errors with a channel open | |
| $FFE7 | CLALL | CLR, RUN, NEW, line editing, C64RUN | |

Not called: OPEN, CLOSE, LOAD, SAVE, SETTIM, RDTIM. TI reads and `TI$=`
writes $A0-$A2 directly between SEI and CLI (so they turn interrupts on).
RND(0) reads $DC04, $DC08, $DC05, $DC09.

### SYS, USR, WAIT, PEEK, POKE

- `SYS addr`: `C64SYS` evaluates the address (0-65535, else ?ILLEGAL
  QUANTITY), loads A, X, Y and P from $030C-$030F, and JSRs to it (through
  `JMP ($0014)` with a pushed return address); after the RTS it stores A, X, Y
  and P back, as on a C64.
- `SYS 42926` ($A7AE) is the exception: in Commodore's BASIC that address is
  NEWSTT, so the program goes on with the next statement, SYS never returns
  and $030C keeps the value loaded into A. HVSC's BASIC tunes with several
  songs start with `SYS42926:T=PEEK(780)+1` to read the song number (60 of the
  96 such tunes in HVSC 85). Microsoft's NEWSTT is elsewhere, so `C64SYS`
  recognises the address and jumps to its own NEWSTT.
- `USR(x)`: JMP at $0310 to the address at $0311/$0312, as on a C64, set by INIT to
  ?ILLEGAL QUANTITY. The argument and result are in FAC ($61).
- `PEEK(addr)`: `LDA (POKER),Y` with POKER=$14; `POKE addr,byte`: `STA
  (POKER),Y`. Any address, the ROM included.
- `WAIT addr,and[,eor]`: loops `LDA (POKER),Y / EOR / AND / BEQ` until
  non-zero, without a STOP check (as on a C64).

### Commodore's routines, called from machine code

Commodore's BASIC V2 grew out of Microsoft's 6502 BASIC, so its routines are
Microsoft's at other addresses. Machine code in BASIC tunes calls them by
Commodore's address: `JSR $AEFD` to check for a comma after `SYS`, `JSR $B79E`
for a byte argument, `JSR $B7F7` for an address, `JMP $A7AE` to go on with the
program. `COMMODORE_CALLS` in `build.py` lists such addresses, as documented in
C64 memory maps, with the label of the same routine here; the build resolves
them into `basic-c64-calls.bin` and the `commodore_calls` part of `entry.json`.
The host sends a JSR or JMP from outside BASIC to one of those addresses to
this build's routine (PatternHawk: `C64Machine.RedirectCall`). No Commodore code
is used, only the addresses. Each pair was checked against its neighbours: the
offset between the two builds is the same across a stretch of routines. Only
routines that work alike are listed; ERROR, for one, takes an error number on a
C64 and an offset into the message table here.

### BASIC extensions

NEWSTT reads the next statement through `JMP ($0308)` (IGONE) and EVAL a term
through `JMP ($030A)` (IEVAL), and `C64RUN` points them at `GONE` and `XEVAL`,
as a C64's start-up does. Extensions in HVSC (a music language, the C64 Speech
System) point them at their own code to add statements, functions and number
forms such as `$1A00`, and go back to BASIC at Commodore's addresses ($A7E4,
$A7E7, $A7ED, $AE86, $AE8D), which the table above sends here. The other
vectors (error, main loop, crunch, list) are not used: no one types or lists.

## Tokens

The keyword table is the C64 V2 table, token for token: $80 END … $A2 NEW,
$A3 TAB( … $B3 <, $B4 SGN … $CA MID$, $CB GO, and π = $FF. Programs
tokenised on a C64 run unchanged. `test_basic.py` checks the table.

## Other differences from C64 BASIC V2

- Line numbers print with a leading space in LIST and in "IN  10" (Microsoft
  1.1's LINPRT; Commodore removed it later).
- Of the BASIC vectors at $0300-$030B only IGONE (statement) and IEVAL
  (expression) are used; hooks in the others (error, main loop, crunch, list)
  do nothing.
- MEMSIZ is $8000 after INIT unless the host sets it (C64: $A000).
- Error texts are Microsoft's ("UNDEF'D STATEMENT", "CAN'T CONTINUE").
- OPEN, CLOSE, LOAD, SAVE and VERIFY do nothing.

## The assembler

`masm10.py` assembles the MACRO-10 subset that `m6502.asm` uses, in two
passes: RADIX (the maths package is octal), `^O`/`^D` literals, `"c"`
characters, `+ - * / & !` with `<…>` grouping, `.`, `=`/`==`, labels
(`X:`, `X::`, `X:!`), six-character case-insensitive symbols (the source
relies on it: `ZSTORDO` is `ZSTORD`), IFE/IFN/IF1/IF2/IFDEF/IFNDEF,
DEFINE with parameters, REPEAT, ORG, BLOCK, EXP, XWD, COMMENT, END.

Microsoft's universal file M6502 (`SEARCH M6502`), which defined the
instructions, is not public; the naming is read from the source:

| Source | 6502 |
|---|---|
| `LDA X` | absolute, or zero page if X is defined earlier and < 256 |
| `LDA X,X` / `LDA X,Y` (a trailing comma is allowed) | abs/zp indexed |
| `LDAI X` (also LDXI LDYI CMPI CPXI CPYI ADCI SBCI ANDI ORAI EORI) | immediate |
| `LDADY X` (also STADY CMPDY ADCDY SBCDY) | (zp),Y |
| `JMPD X` | JMP (X) |
| `ASL A` / `ASL A,` | accumulator |
| `ADR(x)` / `DT"…"` / `DC"…"` | word / text / text with bit 7 on the last character |
| `XWD ^O1000,b` | the byte b (SKIP1 = $24, SKIP2 = $2C) |
| a bare expression | one byte |

`DT` is built in (the source defines it with IRPC/IFDIF over a quote
character).

## Tests

`python test_basic.py` (`-v` shows the output): cold start to READY.;
the tokenised program `10 FOR I=1 TO 3:PRINT I*2.5:NEXT` /
`20 POKE 54296,15:PRINT PEEK(54296)` / `30 A$="HI"+CHR$(33):PRINT A$;LEN(A$)`
run through C64RUN; DATA/READ/RESTORE, GOSUB, ON…GOTO, float/integer/string
and 2-D arrays; SYS with the $030C registers; TI, TI$, ST, POS, π and maths;
error messages; GET and WAIT; the STOP key; typing lines, LIST, RUN and NEW.
