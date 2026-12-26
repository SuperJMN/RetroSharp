# Mega Drive

Use `md` in a project’s target list or pass `--target md`. By default the
compiler writes a `.gen` cartridge, so `checksum.rcs` can sit alongside
`checksum.md`. Use `--out` to choose an explicit file name. Try the
[byte checksum](../samples/byte-checksum/README.md) from the repository root.

```sh
retrosharp --target md --out checksum.gen --symbols-out checksum.sym \
  --build-report-out checksum.json samples/byte-checksum/checksum.rcs
```

Open the cartridge in a Mega Drive debugger and load the symbol file.
After the first frame, `result` should hold 221. The program leaves the
display off. The intended screen is 256×224. Graphics, sound, input
and plugin sidecars are unavailable.

## Language data

The compiler packs fields and array elements without padding. A word holds
its low byte first, including in an array, a shared call or a union. For
example, a byte followed by the word `0x1234` occupies three bytes with
`0x34` at offset 1 and `0x12` at offset 2. The 68000 reads and writes each
byte separately so words can start at odd addresses. It uses registers for
word operations, including native multiplication and division. The CPU's
stack, cartridge header, vectors and instruction stream remain big-endian.

Constant arrays and data tables live in flat ROM. A `bank_read` offset
can span all 65,536 bytes of a table. Portable2D's `Animation.Clip`,
`Animation.Frame` and `Animation.Advance` work without a display. Constant ticks fold at compile time. For a byte
counter, `Advance` compares and increments or resets the tick. `Frame`
uses a 256-byte table for each clip queried at run time.

## Cartridge layout

The ROM contains reset and exception vectors, a Sega header and a checksum.
Startup masks interrupts and unlocks TMSS where present. When Main returns,
the CPU loops in place. A CPU exception sets `$fault` at $FF8000 to 1 and
stops there. Normal startup clears it.

The compiler places variables and arrays above the fault byte. It
reserves stack space at the top of work RAM for shared calls and an
exception. The 68000 sign-extends short absolute addresses, so the storage
allocator can use $8000–$FFFF for $FF8000–$FFFFFF. Code and data in the
cartridge use absolute long addresses and can cross $FFFF. Debugger symbols
use hexadecimal bus addresses. The build report lists code owners, function
copies, sharing decisions and compiler storage, including temporary values
that could not stay in registers.
