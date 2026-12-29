# ADR 0013: Game Gear is a profile of the Master System target

- Status: Accepted
- Date: 2026-10-03

## Context

The Game Gear runs the Master System's Z80, VDP and PSG. Four things differ:

- **Screen.** The VDP still draws its 256x192 image, but the LCD shows only the
  160x144 window from (48, 24).
- **Color.** CRAM holds 32 colors of 12 bits, two bytes each, instead of 32
  RGB222 bytes.
- **Start.** Start is bit 7 of port `$00`, active low, instead of Pause's NMI.
- **Stereo.** The PSG has a stereo register at port `$06`.

The Master System backend hard-coded `sms`, 256x192 and RGB222 in about 25
places (#1169, split from #1038).

## Decision

1. **A profile, not a second backend.** `MasterSystemProfile` names the machine:
   - its target id (`sms` or `gg`) and ROM extension (`.sms` or `.gg`);
   - its intrinsics, 2D capabilities and audio capabilities;
   - the window's place in the VDP image;
   - the header region.

   The compiler takes a profile and the video image carries it, so every
   emitter reads it from the image. The CLI maps `--target gg` and project
   targets `gg` to the Game Gear profile. Plugins register their `sms` lowerings
   for `gg` too.
2. **The program sees the window.** `Target2DCapabilities` for `gg` give a
   160x144 screen (20x18 tiles), so `Viewport.Width` and `Viewport.Height` are
   160 and 144. Screen positions move into the window in the generated code:
   - **Sprites.** A draw adds (48, 24) to its position. Pieces outside the
     window land off the LCD or are hidden as on the Master System.
   - **Background.** Without a camera, boot sets the scroll registers so name
     table cell (0, 0) is the window's corner: register 8 is 48, and register 9
     is 224 - 24.

   - **Camera** (#1175). The scroll registers add the window's offset:
     register 8 is 48 - X, and register 9 is the camera's line minus 24, mod
     224. Streaming plans for the 20x18-tile window. The 20 columns leave 12
     spare in the name table, so the leading column is written off the
     window, the trailing one at the window's left, and no column is
     blanked. As on the Master System, an edge that shows is written in the
     VBlank before it does. The camera reaches the scene's far edges at
     width - 160 and height - 144. `Camera.VerticalScrollMax` uses
     160x144.
3. **12-bit color from the art.** The `gg` color space is RGB444
   (`TargetColorSpace.Rgb444`): the palette plan quantizes art to the nearest
   4-bit level of each channel, and CRAM takes `%0000BBBBGGGGRRRR`, low byte
   first. Raw `Palette.Set` values and the logical-tone grays stay RGB222
   Master System colors, and each 2-bit level spreads to 4 bits (0, 5, 10,
   15). The same source therefore shows the same colors on both machines.
4. **Start from port `$00`.** The poll reads bit 7 and holds Start like any other
   button, with no NMI. Select still reads as never held (ADR 0008).
5. **Stereo on.** Boot writes `$FF` to port `$06`, so every channel plays on both
   speakers.
6. **Art and audio variants.** A `.gg.png` variant wins, then the Master System
   `.sms.png` variant (which shares the 16-color VDP and precedes the unsuffixed
   portable file), then the unsuffixed file, then NES and Game Boy (ADR 0010).
   Audio uses the Master System logs.
7. **Header.** The ROM keeps `TMR SEGA` and its checksum, with region `$7`
   (international Game Gear).
8. **`[target("gg")]` is its own target.** `[target("sms")]` functions do not
   apply to `gg`: a 160x144 screen needs its own layout, as on Game Boy.

## Consequences

- One backend serves both machines. `sms` ROMs do not change, and neither do
  Game Boy and NES ROMs.
- Programs without per-target functions build for `gg` as they are:
  `sprite-draw`, `input-response` and `music-switch` have tracked `.gg` ROMs.
  `static-drawing` adds `[target("gg")]` functions with the Game Boy layout,
  which fits the window.
- A program with `[target("sms")]` functions needs `[target("gg")]` variants
  before it builds for `gg`. `push-box` has them since #1172 (the Game Boy
  layout, moved with the raw `scroll_set`, which the Master System backend now
  lowers too). Its layout and scrolling now come from `Viewport`, and only its
  cell offsets and NES backdrop keep per-target variants.
- RGB444 tells more art colors apart than RGB222. Sprite art that just fits
  the 15 opaque sprite entries on the Master System may need more on the Game
  Gear, and its build then shows the nearest colors kept, with a warning.
- Messages that name the target still say `sms` in places that both profiles
  share.

## Considered alternatives

### A separate Game Gear backend

Duplicating the runtime would let the two machines drift apart for no benefit:
the hardware is the same apart from the points above.

### A 256x192 screen with the LCD as a crop

The program would draw for a screen it cannot see. `Viewport` would answer 256x192
on a machine whose players see 160x144, and Game Boy-sized layouts would not
carry over.
