# Mega Drive

Use `md` in a project’s target list or pass `--target md`. The current
backend builds byte programs for the 68000. Try the
[byte checksum](../samples/byte-checksum/README.md) from the repository root.

```sh
retrosharp --target md --out checksum.md --symbols-out checksum.sym \
  --build-report-out checksum.json samples/byte-checksum/checksum.rcs
```

Open the cartridge in a Mega Drive debugger and load the symbol file.
After the first frame, `result` should hold 221. The program leaves the
display off. The intended screen is 256×224. Graphics, sound, input,
word storage and plugin sidecars are unavailable in this first stage.

The ROM contains reset and exception vectors, a Sega header and a checksum.
Startup masks interrupts and unlocks TMSS where present. When Main returns,
the CPU loops in place. A CPU exception sets `$fault` at $FF8000 to 1 and
stops there. Normal startup clears it.

The compiler places byte variables and arrays above the fault byte. It
reserves stack space at the top of work RAM for shared calls and an
exception. The 68000 sign-extends short absolute addresses, so the storage
allocator can use $8000–$FFFF for $FF8000–$FFFFFF. Code and data in the
cartridge use absolute long addresses and can cross $FFFF. Debugger symbols
use hexadecimal bus addresses. The build report lists code owners, function
copies, sharing decisions and compiler storage, including temporary values
that could not stay in registers.
