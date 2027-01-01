# ADR 0006: Master System audio plays SN76489 logs or transcodes 2A03 and DMG logs

- Status: Accepted
- Date: 2026-10-02

## Context

The Master System plays music and sound effects on its SN76489 PSG: three
square-wave tone channels and a noise channel, each with a 4-bit attenuation.
The PSG player (#1095) plays SN76489 VGM logs. The samples and games only ship
VGM logs for the NES 2A03 (two pulses, a triangle, noise and DPCM) and the Game
Boy DMG APU (two squares, a wave channel and noise), as `.nes`/`.gb` variants or
as an unsuffixed 2A03 log. Writing an SN76489 variant of every asset by hand
would make portable sources depend on new assets before they build for `sms`.

## Decision

1. **SN76489 logs play as they are.** An asset's `.sms.vgm`/`.sms.vgz`
   variant, or a log that declares an SN76489 clock, plays without changes.
2. **Otherwise the asset's other logs are transcoded when it is compiled.**
   The candidates are tried in this order: the `.sms` variant, the declared
   path, which is the log meant for every target, the `.nes` variant, then the
   `.gb` variant; with none of them the build fails at the declaration. A `retrosharp.music.v1`
   envelope offers its `sms`, `nes` and `gb` platform logs in that order. NES
   comes first because its two pulses, triangle and noise map one to one onto
   three tones and noise, and its NTSC frame matches the 60 Hz frame. A
   transcoded log that leaves the PSG silent (an effect made only of DPCM)
   gives way to the next candidate, and a warning names it. A silent SN76489
   log is an authoring error and fails. An asset with no usable log fails with
   a diagnostic.
3. **The source chip is replayed one frame at a time.** For each 60 Hz frame,
   its register writes are applied in order, and then its units are clocked for
   the time the frame spans:
   - 2A03: the frame counter runs on CPU cycles in 4-step or 5-step mode, and a
     `$4017` write restarts it as on hardware; its quarter frames clock the
     envelopes and the linear counter, its half frames the length counters and
     sweeps;
   - DMG: 512/60 frame sequencer steps (length, sweep, envelope); NR50 scales
     every volume by its louder side, NR51 silences a channel routed nowhere,
     and turning NR52 off clears the APU.

   Each frame yields the voices the PSG should play. Hardware envelopes,
   sweeps and length counters are therefore played, not lost: the PSG has none,
   so their effect is written as volume and period changes, sampled once per
   frame. Only finer changes within a frame are lost, as with any 60 Hz
   playback.
4. **Channels map one to one.** 2A03 pulse 1 and 2 and DMG square 1 and 2
   become tones 0 and 1; the 2A03 triangle and the DMG wave channel become
   tone 2; noise becomes noise. Only channels that actually sound are written,
   so a transcoded sound effect owns only those channels, not ones its log
   merely sets up or silences.
5. **Frequencies and volumes are converted, not approximated by ear.** A
   frequency becomes the PSG period `3579545 / (32 * f)`; notes under the
   PSG's 109.3 Hz floor rise by whole octaves. A linear volume `v` (0-15)
   becomes the attenuation `round(20 * log10(15 / v) / 2)` in 2 dB steps, and
   0 is off. The triangle plays at volume 12; the wave channel at its output
   level (100%, 50%, 25%). The noise clock rate maps to the nearest of the
   PSG's three fixed rates on a log scale; NES short mode and the DMG 7-bit
   width become periodic noise, the rest white noise. A noise restart (a 2A03
   `$400F` write, a DMG trigger) rewrites the noise control, which restarts the
   PSG generator.
6. **What the PSG cannot play is dropped or approximated, and reported.** Each
   asset reports each loss once, as a compile warning the CLI prints:
   - DPCM is dropped (a sample that plays, or direct output);
   - pulse and square duty cycles other than 50% play as square waves;
   - the triangle wave and the wave channel play as square tones;
   - noise pitch is limited to the PSG's three rates, and 2A03 short-mode
     noise plays as the PSG's periodic noise;
   - stereo panning plays as mono, and a channel routed to neither side is
     silent;
   - notes are raised by octaves when they are too low.

   Losses are reported only for channels that sound. Every transcoded asset
   also reports which log it came from.

## Consequences

- Every VGM music and sound effect in the samples and games builds for `sms`
  without a new asset. A test walks every VGM log in the samples and the
  frozen benchmark copies of the games, plus push-box's level music, frozen in
  a validation fixture, and the CLI prints the losses.
- Transcoding is deterministic and happens at compile time; the runtime only
  ever plays PSG streams.
- An SN76489 variant is still the way to get a hand-tuned result. Adding one
  replaces the transcoded log without touching the source.
- The frame models live in `RetroSharp.MasterSystem`
  (`MasterSystemPsgTranscoder`). They are not shared, because only the Master
  System consumes them; the shared `VgmImporter` only reports which chips a log
  declares.

## Amendment (2026-11-14): one music format

The Game Boy-only `.gbapu` trace, and with it the VGM logs found beside one
(amendment of 2026-10-02), is retired (#2677): music is a VGM/VGZ log on every
target, so every music asset has candidates of its own.

## Amendment (2026-12-01): cross-target conversion by SoulConverter

Chip-to-chip VGM conversion now covers all three targets in all six directions
through the `SoulConverter` NuGet library (#3966), via one shared loader
(`VgmImporter.Load` in `RetroSharp.Sdk.Portable2D`):

- Every target plays a log declaring its own chip natively (with silent or
  invalid native logs failing as authoring errors), and otherwise converts
  another available variant on the fly in memory:
  - Game Boy (`gb`): `.gb`, unsuffixed, `.nes`, `.sms`;
  - NES (`nes`): `.nes`, unsuffixed, `.gb`, `.sms`;
  - Master System / Game Gear (`sms`, `gg`): `.sms`, unsuffixed, `.nes`, `.gb`.
- `retrosharp.music.v1` envelopes try the same per-target platform order.
- A converted log that leaves the target chip silent (`IsSilent`, or no audible
  channel on the target) gives way to the next candidate; provenance, skipped
  silent logs, and every `SoulConverter` warning surface as `RS2007` warnings
  placed on the asset declaration on every target.
- `MasterSystemPsgTranscoder` and `MasterSystemPsgSource` are deleted;
  RetroSharp keeps no chip-to-chip audio conversion of its own.
- Unlike the deleted transcoder (Decision 3), `SoulConverter` samples frame 0
  at sample 0 before clocking the frame's sequencer steps, matching hardware
  timing so converted 2A03 envelopes and triangle starts appear on frame 1.
- On-the-fly conversion of all 16 Emberwick audio assets takes ~15–40 ms per
  target build, so converted logs are not cached on disk.

## Amendment: Super NES music snapshots

A direct `.spc` music declaration supplies a single input on every target.
SoulConverter reads the snapshot and produces a target log in memory. The
existing VGM importer compiles it and reports RS2007 losses as for converted
logs. Mega Drive requests FM because the SPC arrangement fits the dedicated
YM2612 music stream and leaves the PSG available for effects. Other targets
request the same chip as for VGM fallback. SFX retain their VGM contract.
