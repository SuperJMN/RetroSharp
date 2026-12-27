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
display off. The [sprite sample](../samples/sprite-draw/README.md)
uses the 256×224 display. Plugin sidecars remain unavailable.

## Music and effects

Build a cartridge from the repository root and press Start to change songs.
The sample plays with a blank screen.

```sh
dotnet run --project src/RetroSharp.Cli -c Release -- --target md --out music-switch.gen samples/music-switch/music-switch.rcs
```

The [effects sample](../samples/audio-sfx-priority/README.md) uses A and B
to play effects over music. Both samples use the SN76489 PSG. Startup
silences all four channels. The 68000 writes to $C00011 directly and
leaves the Z80 and FM chip unused.

Declare tracks with `Music.Asset` and effects with `Sfx.Asset`. The compiler
uses the [same log selection and conversion as Master System](adr/0006-master-system-audio-transcoding.md),
including `.sms.vgm` and `.sms.vgz` variants. Warnings describe conversion losses.
Call `Music.Play`, `Music.Stop`, `Sfx.Play` and `Sfx.Stop` to control playback.
`Game.Run` handles initialization and updates. In a manual loop, call
`Audio.Init()` before starting music and `Audio.Update()` once per frame.

## Source libraries

The [hardware board](../samples/hardware-board/README.md) runs with
`--no-default-libraries`. Its source calls `pad_read`, `vblank_wait`,
`vblank_cell_write`, `sprite_entry_set` and `vblank_palette_write`.
The VDP publishes a queue of up to 64 plane A cells, a 64-entry sprite
table and the palette in vertical blank. Raw sprite coordinates are
screen pixels. The backend adds the VDP bias of 128. Colors use byte
offsets into the 128-byte CRAM image, high byte first.

## Sprites and input

Build with `retrosharp --target md --out sprite.gen samples/sprite-draw/sprite.rcs`.
Use Left and Right to walk. The first pad supplies the four directions,
A, B and Start. Select is unavailable. `Input.Poll()` samples the pad once
and `Input.IsDown` reads that sample. See also the
[input sample](../samples/input-response/README.md).

Call `Video.Init()` before the loop. Each `Video.WaitVBlank()` shows the
draws since the previous wait. Redraw every sprite you want to keep.
The playfield is 256 pixels wide and 224 high before the HUD. Signed coordinates
clip at each edge, including the part of a sprite that starts above or
left of the screen.

`Sprite.Asset` accepts a PNG or a horizontal strip. A sibling `.md.png`
takes precedence. Each sheet uses one of four palettes, with transparent
entry zero and 15 opaque colors from the machine's 512. `Sprite.Width`
reports the logical width. `Sprite.Draw` and `Sprite.DrawTransformed` use
hardware flips around the logical box. A 24×24 frame uses one sprite.
Larger frames split into rectangles up to 32×32. The 64 table entries
are shared across mutually exclusive draws. The compiler reports a
known excess over 16 sprites on a scanline. The VDP drops excess sprites
on each full line (Portable2D, "Sprites on a full line"). Omit the optional
effect argument on Mega Drive.

The first wait uploads all drawn sheets in slices of up to 1 KiB per
vertical blank. The palette and complete sprite table appear together
once the last slice fits. All frames stay in VRAM (1,535 tiles plus
blank tile zero), so changing frame needs only a table update. The
build report includes the pending sprite table.

## Tiled rooms

Load one static room with `SceneAsset Stage = Scene.Load("stage.tmx");`
or call `Scene.Load("stage.tmj")` at setup. The scene slice starts at
stream row zero and fits the 32×32 cells of plane A. The compiler expands
Tiled tiles into 8×8 patterns. Each tile uses one palette. Sprites, the
room and the window share four palettes and 1,535 patterns. The compiler
reports room overflow at the declaration. Tileset images accept a
`.md.png` variant.

Manual positions show the backdrop beyond either vertical edge. A jump across
several rows refills the view with the display off. Follow stays within the room.
Use `Camera.SetPosition(0, y)`
or `Camera.SetY(y)` and `Camera.Apply()` for vertical movement, or
register `Camera.Follow` in the game's Start and choose a profile with
`Camera.SetFollowProfile`. The first picture shows the followed sprite
at the requested start. Use `Camera.ScreenX` and `Camera.ScreenY` for
drawing. `Camera.AabbOverlaps` and `Camera.AabbHitTop` take a screen X
and a world Y. The latter returns the highest matching tile's world Y
or −1. `Scene.TileKindAt` reads the kind at a world pixel.

Build the [frozen frost-arena](../benchmarks/frost-arena/) from the repository root.

```sh
retrosharp --target md --out frost-arena.gen --symbols-out frost-arena.sym benchmarks/frost-arena/frost-arena.retrosharp.json
python3 tools/perf/frame_budget.py --benchmarks frost-arena --target md
```

Walk with Left and Right, jump with A and shoot with B. The 256×240 room
scrolls through 16 vertical pixels on the 256×224 display.

## Vertical scrolling

A strip fills the 32 columns of plane A. The left border reflects at
the right edge unless you supply an end border. The floor repeats
between the borders. Use a PNG whose dimensions are multiples of eight,
up to 255 rows of tiles. The strip takes one palette and shares the
1,535 pattern slots and four palettes with sprites and the HUD. A reflected tile
uses the VDP flip bit and the original pattern.

```csharp
import RetroSharp.Portable2D;

void Main()
{
    Video.Init();
    Scene.Strip("assets/bg.png", border: 16, fill: 8);
    Camera.Init(32, 0, 10);
    i16 y = 0;
    while (true)
    {
        y -= 4;
        Camera.SetPosition(0, y);
        Camera.Apply();
        Video.WaitVBlank();
    }
}
```

![Ten-row corridor with two ships and a shot](mega-drive-scroll.png)

The picture adds three sprites to the example, using the
[ship artwork](../benchmarks/ship/assets/) under its
[license](../benchmarks/ship/LICENSE).

Use zero for X or call `Camera.SetY(y)`. Horizontal scrolling is
unavailable. Each `Camera.Apply()` requests a step of up to eight
pixels toward the target. The next frame wait publishes the step,
any new row and the sprite table together. In a program without frame
waits, `Apply` waits for vertical blank itself. Calling `Camera.Init`
again brings the camera back to the origin and reloads the plane with
the display off.

The strip and the plane wrap independently. Without a HUD the VDP reads
28 complete rows, or parts of 29 when the first row starts above the screen.
Each HUD row takes one row off that count. On a
tile crossing the program replaces the new top or bottom row, so a
ten-row strip repeats continuously on the 32-row plane.

## Fixed HUD

Declare a font with `Font.Asset`. Use `Hud.Print(Ui, 0, 0, $"SC{score,5:D4}")`
to show a label and a number. The highest row used plus one determines
`Hud.Rows`. Two rows leave `Viewport.Height` at 208 pixels. The window
replaces plane A below the playfield, with its own table at $D000.
Plane B stays empty at $E000. Every window cell has priority and uses
opaque black behind the ink, so sprites disappear even under spaces.
The fonts share a palette with up to 14 ink colors plus black.

A print updates the cells it covers. Print spaces to erase any remaining
letters of a longer label. Before each frame wait the program compares
the pending and displayed cells in RAM. Up to 64 changes go to VRAM in
the same vertical blank as the sprite table, scroll and entering row.
The next scan resumes where the queue filled. Without frame waits each
print waits for vertical blank itself. The first publication with a
window uses a fresh blank after the last pattern upload.

![The frozen ship with its two score rows](mega-drive-hud.png)

## Play and measure ship

Build the [frozen ship](../benchmarks/ship/) from the repository root.
See the [art license](../benchmarks/ship/LICENSE).

```sh
retrosharp --target md --out ship.gen --symbols-out ship.sym \
  --build-report-out ship.json benchmarks/ship/ship.retrosharp.json
```

Open `ship.gen` in a Mega Drive emulator. Move with Left and Right and
hold A to fire. After an explosion, press A to launch the next ship.
Press A after GAME OVER to start a new game.

Use the symbols to inspect the running game by name. The score counts
hundreds and uses the language's little-endian word layout.

```sh
retrodebug open ship.gen --symbols ship.sym
retrodebug run 25
retrodebug press right+a --frames 10
retrodebug read game.playerX game.lives
retrodebug read game.scoreHundreds --length 2 --endian little
retrodebug screenshot ship.png
retrodebug close
```

Run `python3 tools/perf/frame_budget.py --benchmarks ship --target md`
to measure the same input as on the other machines. The tool measures
68000 cycles between frame waits, including bus stalls, and uses the NTSC
video clock to count frames. The build report marks the main wait so
extra blanks spent loading patterns do not count as game steps.
The benchmark requires at least 57 steps in every 60 frames, no return
to the reset vector and no unsafe writes. With the display on, a write
to VRAM, CRAM or VSRAM or a change to a picture register on lines 0–223
counts as unsafe, even at startup.

Multiple scenes, animated tiles, independent tile edits, horizontal
scrolling, sprite effects and saves
are unavailable.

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
that could not stay in registers. A value live across a call or primitive
that can overwrite registers goes in work RAM. The linker resolves local
68000 branches and rejects a displacement that cannot fit its encoding.
