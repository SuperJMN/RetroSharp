# Game Boy Music Stream

Game Boy music and sound effects are Game Boy DMG VGM/VGZ logs, declared
directly (`Music.Asset("theme.vgz")`, resolved to its `.gb` variant) or through
the `gb` variant of a `retrosharp.music.v1` envelope (`format: "vgm"`). The
compiler does not store the log in ROM: `GameBoyMusicAssetCompiler` packs it
into the stream below, which `Audio.Update()` plays one VBlank frame at a time.

## Compiler Packing

The packed stream (a group pool and an order list) has this shape:

```text
02 orderStartLo orderStartHi loopOrderLo loopOrderHi   ; 5-byte header
poolBody*                                              ; unique group bodies
orderEntry*                                            ; bodyOffsetLo bodyOffsetHi waitAfter
00 00 00                                               ; loop sentinel (bodyOffset 0)
```

The leading `02` marks the asset as a music stream. `orderStartOffset` and
`loopOrderOffset` are byte offsets from the data start: the order stream begins
at `orderStartOffset`, and the loop resumes at `loopOrderOffset`.

Each pool body is one frame's writes, as runs ended by a zero byte:

```text
run* 00
run = header (registerOffset value)*count     ; header = channelBits << 4 | count
```

A run's writes all belong to one channel, its bit in `channelBits` (bit 0-3 =
channel 1-4; wave RAM `FF30..FF3F` is channel 3's), or are global (`channelBits`
0: `NR50`-`NR52`). `count` is 1 to 15. A write stores only the low high-RAM
offset of its register: address `FF24` becomes offset `24`.

Each order entry plays one frame: it references a pool body by its
data-relative `bodyOffset` (`0` is the loop sentinel, since offset 0 is the
header) and carries the `waitAfter` frame delay. Identical bodies are stored
once and shared by every order entry that needs them, so musical repetition
collapses to a small pool plus a thin order list.

Packing rules:

- The log's 60 Hz frames are the player's VBlank frames; each frame with a
  write becomes one group body.
- A write that repeats the value its register already holds is removed, unless
  it acts by itself: `NR52` writes, and trigger writes (bit 7 set) to `NR14`,
  `NR24`, `NR34` or `NR44`, are kept. From the log's loop frame on, writes are
  compared afresh, so the loop starts from a complete state.
- Within a frame each channel's writes keep their order and each global write
  keeps its place; between two global writes, each channel's writes make one
  run (of 15 writes at most, then the next). Only the order between independent
  channels within one frame changes, and the runtime tests a channel's
  ownership once per run, not once per write (#4509).
- In banked layouts, assets up to 16 KiB are packed into shared 16 KiB MBC1
  banks at `0x4000 + offset` (never crossing a bank boundary), while assets
  larger than 16 KiB start at `0x4000` of a fresh bank and span consecutive
  banks. No body straddles the end of a bank: a body that would starts in the
  next bank, so the runtime reads a body without a bank check per byte.
- Identical group bodies are deduplicated into the pool and shared by their
  order entries.
- `waitAfter` is the frame delay until the next group, or until the log's end
  after the last group.
- Waits longer than 255 frames, a frame whose body does not fit one 16 KiB
  bank, and a pool or order stream with an offset beyond 65535 bytes fail the
  build in the log's file.

## Runtime Playback

`Audio.Init()` enables the APU through `NR52`, routes channels through `NR51`,
sets master volume through `NR50`, and clears the BGM state.

`Music.Play(theme)` records the music data pointer and resets the order pointer
to the first order entry.

`Audio.Update()` should be called once per frame after `Video.WaitVBlank()`. It:

1. Checks whether the current wait counter is zero.
2. If waiting, decrements the counter and exits.
3. If ready, reads the next order entry (`bodyOffset`, `waitAfter`) and
   advances the order pointer.
4. A `bodyOffset` of zero is the loop sentinel; the runtime resets the order
   pointer to the compiled loop order offset.
5. It resolves the pooled group body at `dataPointer + bodyOffset` and plays it
   run by run, each write with `LDH (C),A`.
6. The order entry `waitAfter` value, at least 1, becomes the next wait
   counter.

MBC1 can place music in banked ROM; a banked read selects the asset's bank
before use.

## Sound effects (SFX)

Sound effects use the same packed stream and retain every supported write from
the source VGM/VGZ: channels 1-4, `NR50`/`NR51`/`NR52`, and wave RAM. This lets
a standalone fanfare reproduce its complete authored DMG state and timing.

`Sfx.Play(name)` arms the separate one-shot engine, which is ticked after the
BGM each `Audio.Update()` using the effect's order stream and per-entry frame
waits. With no BGM active, the effect owns the complete APU; playback first
establishes an enabled/routed baseline, then applies every authored
sound/global/wave-RAM write. At the one-shot sentinel the runtime silences all
four channels and does not restore shadow state from music that has already
stopped.

With active BGM, an effect owns only the channels its trace starts a note on: a
write to NR14, NR24, NR34 or NR44 with the trigger bit (bit 7), as on the NES and
the Master System. The compiler records them as the effect's channel mask, which
`Sfx.Play` stores in `SfxActive`; an effect that starts no note is rejected. The
runtime drops the effect's runs of every other channel and of NR50-NR52, such
as an emulator log's start-up writes, so the BGM keeps playing there; its wave
RAM writes reach the chip only when it owns channel 3. The BGM always shadows
its channel registers and wave RAM in the page-aligned `audio` block that
Portable2D reserves in WRAM (at the block's page : the register's low byte)
and holds back the hardware writes of a run while the effect owns its
channel. When the
effect ends, each owned channel gets its shadowed registers back in order, so
NRx4 restarts the BGM's note there, after the shadowed wave RAM, written with
channel 3's DAC off, when it owns channel 3. An effect that replaces one still
playing gives back, as it starts, the channels of the cut effect it does not own
itself. `Music.Play` clears the channel registers of the shadow, so an effect
never gives back a channel state of a song that no longer plays. NR50-NR52
remain owned by the BGM throughout: an effect on a channel the BGM routes off in
NR51 is not heard.
A later `Music.Play(...)` always restores APU
power, routing, and master volume before starting the selected song.
