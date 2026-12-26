# NES APU Trace Format

Status: implemented v1 internal ROM representation for VGM/VGZ-sourced NES BGM.

RetroSharp uses VGM/VGZ as the user-facing faithful input format for NES music.
The VGM importer reads 2A03 register writes, quantizes 44100 Hz waits into 60 Hz
frame buckets, and passes the ordered per-frame writes to the NES asset
compiler. The raw VGM is not embedded in the cartridge.

## Scope

The v1 NES path supports frame-driven writes for:

- Pulse 1 registers `$4000-$4003`
- Pulse 2 registers `$4004-$4007`
- Triangle registers `$4008-$400B`
- Noise registers `$400C-$400F`
- DMC registers `$4010-$4013`
- Channel enable/status `$4015`
- Frame counter `$4017`

Writes keep their authored values, but for three bits. Two would let the APU
raise an IRQ, which an MMC3 program, running with interrupts enabled, must
never take: bit 6 of every `$4017` write is set (frame IRQ inhibited) and bit 7
of every `$4010` write is clear (DMC IRQ off). Neither changes the sound. The
third is bit 4 of `$4015`, clear in every write of a log that never starts a
sample after setting both `$4012` and `$4013`: the DMC would fetch whatever
lies at `$C000`, and a fetch can spoil a pad read.

NES DPCM data blocks are imported from VGM stream data (`0x07`) and NES APU RAM
writes (`0xC2`). C2 starts in `0..$3FFF` are interpreted relative to the NES
DPCM CPU window and normalized to `$C000..$FFFF`; absolute CPU addresses remain
accepted. The ROM builder places those sample bytes in PRG ROM at the CPU
addresses used by `$4012/$4013`; samples must fit in `$C000-$FFF9` so the
interrupt vectors remain available. Expansion audio remains out of scope for v1,
and unsupported chip commands fail explicitly.

## On-ROM Stream

The compiled NES asset uses a compact group-pool stream analogous to the Game Boy music stream (`GameBoyMusicStream.md`):

```text
[0]    marker 0x03
[1..2] orderStartOffset (u16, from data start)
[3..4] loopOrderOffset  (u16, from data start)
[5..]  pool: concatenated group bodies
order: { bodyOffsetLo, bodyOffsetHi, waitAfter } per frame
end:   { 0, 0, 0 } loop sentinel
```

Each group body is:

```text
commandCount
{ registerOffset, value } * commandCount
```

`registerOffset` is the low byte relative to `$4000`, for example `0x00` for
`$4000`, `0x10` for `$4010`, and `0x15` for `$4015`. Identical frame bodies are
stored once in the pool and referenced by multiple order entries. At ROM
emission time, relative offsets are turned into absolute PRG pointers so the
6502 runtime can read them directly. DPCM sample data is not part of the
group-pool stream; it is emitted separately at its target PRG address.

## Runtime

`Audio.Init()` enables pulse, triangle, and noise channels through `$4015`,
initializes `$4017`, and resets music state. DMC playback starts when the
imported stream writes `$4015` with bit 4 set after configuring
`$4010/$4012/$4013`. `Music.Play(theme)` re-enables the four non-DMC channels
and points the runtime at the selected asset's order stream and loop point.
`Audio.Update()` should be called once per frame; it waits the compiled frame
delay, decodes the next group body, and writes the contained values to
`$4000-$4017`. Zero-wait order entries continue in the same `Audio.Update()`
call so dense bursts do not gain accidental blank frames.

## Sound effects (SFX)

Sound effects use a separate, simpler flat per-frame format. An effect owns a
tone voice only when its trace starts a note on it, that is, writes its length
register (`$4003`, `$4007`, `$400B` or `$400F`), and owns DMC when it triggers a
configured sample. The compiler keeps the registers of the voices the effect
owns plus channel-enable and frame-counter state (`$4015/$4017`), and drops its
writes to voices it only sets up, such as an emulator log's start-up writes, so
the BGM keeps them. A DPCM SFX carries its imported sample blocks through the same
fixed-window placement and `$4012` relocation as BGM. Incidental DMC register
state is still dropped from a tone-only effect unless the trace both configures
DMC and triggers bit 4 of `$4015`. There is no header, pool, or order stream:

```text
frame body * N        // one body per register frame, in order
0xFF                  // end-of-effect marker (followed by a runtime ring-out linger)
```

Each frame body is `commandCount` followed by
`{ registerOffset, value } * commandCount`, exactly like a BGM group body. A gap
frame (no SFX state change) is encoded as an empty body (`commandCount = 0`).
When the source has an authored `$4015` note-off after its last sound-register
frame, that frame is retained; otherwise the runtime adds a short fallback
linger so the sound can ring out. The `0xFF` byte sits where a body's
`commandCount` would be and is an unambiguous stop marker because a frame cannot
contain 255 retained APU writes.

The frame stream is position-independent — the runtime walks it from a start label — so it is emitted after the DPCM samples and does not consume the DPCM window.

### SFX runtime

`Sfx.Play(name)` arms the engine: it sets a zero-page cursor to the effect's
first frame body, seeds a linger counter, and stores the effect's five-bit
voice-ownership mask in `SfxActive`. It never changes the BGM order/body/tick
state. After the BGM update, `Audio.Update()` ticks the SFX through the shared
APU body writer and advances the cursor. A standalone SFX owns every voice it
starts, including its retained `$4015/$4017` state; when it ends, the runtime
clears those channels. A later `Music.Play(...)` re-enables the tone channels.

With active BGM, the SFX has priority on every voice it starts: pulse 1, pulse
2, triangle, noise, and/or DPCM. BGM sequencing and timing continue, but
hardware writes for SFX-owned voices are suppressed. `$4015` writes from both
streams are merged through separate BGM/SFX enable shadows so one owner cannot
disable another owner's voices; the SFX cannot take over the global `$4017`
frame counter while BGM is active. Completion clears the SFX channels and
re-enables eligible BGM tone channels without restoring old APU register state
or retriggering the overwritten note/sample. For every voice that a declared SFX
can overwrite, each compiled BGM trigger carries the latest known setup
(including `$4010-$4013` for DPCM), so a later authored trigger replaces any SFX
residue before it starts the released voice. Other BGM voices keep the compact
original trace.

The trace retains the first `$4015` write after the last sound-register frame
that disables every channel used by the effect. If no such note-off exists, the
runtime uses a bounded fallback linger instead.
