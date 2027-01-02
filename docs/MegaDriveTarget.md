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

## Fixed screens

[Push Box](../games/push-box/README.md) and
[Falling Blocks](../games/falling-blocks/README.md) use a 32×32 tile
plane with 32×28 cells visible. `Tilemap.Fill` and constant setup calls to
`Tilemap.Set` draw the initial board with the display off. Later writes
use the same 64-cell queue as hardware writes. A full queue waits for
a blank to drain it. On a plain board, text and tile writes to the same
cell take effect in source order.

`Tilemap.SetScroll(x, y)` moves the view in pixels on both axes,
wrapping at 256. The next frame boundary publishes both coordinates.
A program without a frame wait publishes in the next blank. Use
`Camera` and `Scene.SetTile` for a Tiled scene.

Tiles 1–5 are the built-in patterns. From 6, numbers follow sprite
declarations, then frames, then the VDP's column order in each rectangle.
The compiler maps these numbers to the resident patterns and their palette,
so text can use the same video memory without changing tile numbers.

`Palette.Background` and `Palette.Sprite` project four logical shades from
white to black. Slots 0–3 select groups of four entries in CRAM banks
zero and one respectively. Sprite entry zero stays transparent. Imported
art keeps its planned colors. Background slot zero supplies the backdrop
and the built-in tile shades. Raw `Palette.Set` is unavailable.

Build the games and examples from the repository root.

```sh
python3 tools/roms/build_all.py --target md push-box falling-blocks ship text-print static-drawing managed-audio
```

Open the cartridges under `out/roms/games/` and `out/roms/samples/`.
In Push Box press Left, then Down to solve level one and A to advance.
In Falling Blocks press Up to drop a piece and Start after game over.

## Music and effects

Build a cartridge from the repository root and press Start to change songs.
The sample plays with a blank screen.

```sh
dotnet run --project src/RetroSharp.Cli -c Release -- --target md --out music-switch.gen samples/music-switch/music-switch.rcs
```

The [effects sample](../samples/audio-sfx-priority/README.md) uses A and B
to play effects over music. Both samples use the SN76489 PSG. Startup
silences all four channels. The 68000 writes to $C00011 directly and
leaves the Z80 and FM chip unused in PSG-only cartridges.

For FM music, place a native YM2612 log beside the existing music.
For example, `Music.Asset("theme.vgz")` prefers `theme.md.vgz` on Mega Drive.
The 68000 updates both FM banks once per frame and leaves the PSG to effects.
Supply the instrument setup and stereo positions in the log and make its end
state match the loop point. Each frame holds up to 254 FM writes. Combined
FM and PSG logs are unsupported.

Channel six can play unsigned mono PCM from direct DAC writes or an
uncompressed VGM type 0 bank with seeks and DAC waits. The compiler samples
the stream at 16 kHz and shares identical pages in ROM. At 60 updates per
second the 68000 passes 267, 267 and 266 samples to the Z80 in each group
of three frames. The Z80 alternates between two buffers in sound RAM.
The exact sample timing depends on how long FM writes hold the sound bus.
Starting another track or stopping music disables the DAC and releases all
six FM channels. Check the mix in a second emulator such as Genesis Plus GX.
`retrodebug` plays the PSG louder against FM than other emulators do.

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

`Sprite.Asset` accepts an Aseprite file, or a PNG for one still picture. A sibling
`.md.aseprite` or `.md.png` takes precedence. Each sheet uses one of four palettes, with transparent
entry zero and 15 opaque colors from the machine's 512. `Sprite.Width`
reports the logical width. `Sprite.Draw` and `Sprite.DrawTransformed` use
hardware flips around the logical box. A 24×24 frame uses one sprite.
Larger frames split into rectangles up to 32×32. Every frame stores its own
patterns, and all of a sheet's frames share their rectangles' positions, so a
drawing that only moves between frames is stored again. The 64 table entries
are shared across mutually exclusive draws. The compiler reports a
known excess over 16 sprites on a scanline. The VDP drops excess sprites
on each full line (Portable2D, "Sprites on a full line"). Use
`effect: Effect.Blink` to show a sprite for four frames and hide it for
four. It uses the SDK frame clock and the same pattern and palette.
`Flash` turns the sprite white. `Glow` cycles through four steps of
brightness. Both use a copy of the sprite patterns with separate entries
in one palette, shared across rooms. The frame wait uploads those
entries from four precomputed rows of colors. If no bank has room or the patterns exceed VRAM, the
compiler warns at the draw and uses `Blink`.

`Screen.Play` supports fades and white flashes. The SDK chooses the level
and the VDP uploads a 128-byte CRAM row in vertical blank. ROM holds the
original colors, seven darker rows down to black and a white row for each
picture. Where sprites can glow or flash, their four tints use the same
screen levels. Activation switches rows with the display off.

The first wait uploads all drawn sheets in slices of up to 1 KiB per
vertical blank. The palette and complete sprite table appear together
once the last slice fits. All frames stay in VRAM (1,535 tiles plus
blank tile zero), so changing frame needs only a table update. The
build report includes the pending sprite table.

A character whose animations play one over another, or that changes a variant of
a part while the game runs (`Animation.Over` and `Sprite.Variant`, Portable2D
"Animations by parts" and "Variants of a part"), is drawn in parts: each distinct drawing of
a part is stored once, cut to its pixels and into rectangles up to 32×32, and a
table in ROM gives each frame number its list of pieces, 12 bytes each, with
the place of each under both flips of each axis. A draw walks the list of its
frame and writes one table entry per piece that shows, the piece in front
first; it reserves as many entries as the frame with the most pieces and hides
the rest. `samples/character-parts` takes 129 tiles and 8,672 bytes of ROM this
way, tables included, against 1,392 tiles and 44,544 bytes whole, and its
heaviest step costs 5,602 cycles against 4,956, of the frame's 128,006. A
character goes whole when a draw in parts would pass 64 sprites, 16 on a line
or 256 sprite pixels on a line, when the program's draws in parts pass the 64
entries or 16 sprites on a line the build can add up, when its lists pass
32,767 bytes, when a translucent pixel of one part lies over another, or when the
program shows sprite tiles as background cells; when neither form fits, the
build fails and names what each takes. The build report's `spriteForms`
section gives both forms (Portable2D "What a character costs"). Sprites
without either call are stored whole and generate the same code as before.

## Background color

The backdrop (CRAM entry zero) defaults to white ($0EEE). A Tiled
map uses its `backgroundcolor` or, when omitted, its most used opaque
color weighted by tile placements. When tiles use that color, the
backdrop uses its most frequent planned shade. An empty map without
`backgroundcolor` keeps white. The backdrop shows through transparent pixels, empty cells and beyond
the map edges.

## Tiled rooms

Load a Tiled map with `SceneAsset Stage = Scene.Load("stage.tmx");`
or call `Scene.Load("stage.tmj")` at setup. Set `retrosharpStreamY` to
zero. Read dimensions in pixels with `Scene.Width()` and `Scene.Height()`.
Tiled uses a 64×32 plane A at $C000–$CFFF. Bigger maps stay in the
cartridge. The camera streams the entering column and row together
and wraps the plane address on each axis.

Declare several maps and request one with `Scene.Activate(Stage)` in
`Game.Run`, as in [world-activation](../samples/world-activation/).
A manual loop calls `Scene.BeginActivate(Stage)` and
`Scene.AdvanceActivation()` until complete. `Scene.IsActivating()`
reports a pending request and `Scene.IsActive(Stage)` the last commit.
A single map starts active. With several, request the first in Start.

Each activation blanks the display, replaces the room patterns after
the resident fonts and sprites, loads the room palette and backdrop,
and refills plane A. The camera centres shorter or narrower rooms on
the 8-pixel grid. Their margins show the backdrop. The HUD survives.
Each room shares the four palettes with the resident art independently.

Call `Camera.SetPosition(x, y)`, `Camera.SetX(x)` or `Camera.SetY(y)`,
then `Camera.Apply()`. Manual coordinates outside the map reveal the
backdrop. To follow an actor, register `Camera.Follow` in Start and
choose a profile or set a window with `Camera.SetFollowWindow(left,
right, top, bottom)`. Follow stays within the scene. The first picture
shows the followed sprite at the requested start. Manual coordinates,
or `Camera.StopFollow()`, pause it until `Camera.ResumeFollow()`. Use `Camera.ScreenX`
and `Camera.ScreenY` for drawing, or pass world pixels directly to
`Sprite.DrawWorld`. `Camera.AabbOverlaps` and
`Camera.AabbHitTop` take a screen X and a world Y. The latter returns
the highest matching tile's world Y or −1. `Scene.TileKindAt` reads
the kind at a world pixel. `Scene.TouchTiles` walks the cells in a box,
checking up to eight rows for kinds at once.

Sprites, map and window share four palettes and 1,535 patterns.
Equal static map patterns share a slot even across palette banks.
A Tiled animation reserves its own slots, including any parts that
start transparent. A 16×16 tile uses four 8×8 slots, the maximum per
animation, however many frames it has. All frames share one palette.
Every placement shows the same frame. Use
`BackgroundAnimation.SetEnabled(false)` to pause, then pass `true`
to resume. The compiler looks for a `.md.png` variant first, then the
portable PNG, then NES and Game Boy variants.

### Layers at another speed

A map's [layers](Portable2DScenes.md#tiled-layers) move at their own parallax
factor in two ways. A layer on rows of its own is a band of plane A, where the
scene is, and one that shares rows with the scene takes the 64×32 plane B at
$E000–$EFFF, behind it. The ones that fit neither are drawn with the scene, and
the build warns of them.

A band moves across through the VDP's horizontal scroll table. There is no fixed
number of them: `samples/parallax/landscape.rcs` shows five around its scene. A
band must move down as the scene does (factor 1), because a plane scrolls down
as a whole, and across at most twice as fast, in either direction. The
boundaries follow the camera, also between two cells. Each strip of rows streams
its own columns. A page of `Scene.Cover` hides the bands as it does the scene,
and `Text.Print` over a band starts at the band's first whole cell.

The build picks the coarsest entries of the table that hold every boundary:

| Program | Entries a frame | Clocks for six strips |
| --- | --- | ---: |
| No scene with bands | 1, the whole plane | 20 |
| Bands, and a camera that never moves down | 28, one for each row of cells | 602 |
| Bands, and a camera that moves down | 224, one for each line | 2,170 |
| Bands and plane B | 224 for each plane | 3,090 |

In a program with several scenes, one without bands still writes one entry. The
blank fills the entries of a strip from a register, so the table takes no copy
in RAM and no DMA. The 16-pixel vertical scroll of the VDP is not used.

The bands that fit depend on the fullest blank a program could ask for, with 64
sprites, the animation and 16 edits. Without plane B that is 16 strips or more.
Over plane B it is 9, or 4 to 8 when one of them is faster than the scene, by its
rows. Every stretch of rows that moves alike is a strip. The first one has the rows
above the map too, and the rows below the last band count as one. The build
merges and names a layer that would pass the limit. Bands also leave the HUD fewer cells a
frame, so a change of a whole row can take one frame more.

Plane B shows the first group from the back that it can hold, on both axes. It refuses:

- a second group;
- a layer faster than the scene that does not fit its 64×32 cells, because
  each plane takes one entering column and one row a frame;
- every layer in a program with `Scene.Cover`, whose blank cells would show it.

A layer whose whole visible art fits plane B is drawn once. Moving the camera
with `Camera.SetPosition`, `SetX` or `SetY` can leave the map, so then a layer
fits only if it stands still on that axis. `Camera.Follow` stays in the map.
Any other layer streams its edges as plane A does. Both planes publish their
edges and scroll in the same blank. A jump or an activation redraws both with
the display off. A scene without such a layer clears plane B.

Neither plane uses priority. Transparent pixels and empty cells of the scene
show plane B, then the backdrop. Sprites appear over both planes, and the HUD
over everything. `Scene.SetTile` and `Scene.Collect` change the scene only, so
a cell they leave transparent shows the layer behind. An animated tile shows
the same frame on both planes. Layers share the scene's patterns and palettes.

### Collectibles

`Scene.Collect(x, y, width, height, TileKind.Coin)` takes the coins in
a world-pixel box and returns their count. Follow the [Tiled setup](Portable2DScenes.md#collectibles).
The replacement keeps its own pattern and palette. `Scene.TileKindAt`
reads the new kind immediately. One bit per collectible remembers the
change when either axis scrolls or a jump rebuilds the plane.

The next blank can redraw 16 cells of 8×8, for example four 16×16
coins. A coin that does not fit stays available for a later call.
Only the final view receives writes. Incoming edges already contain
the replacements, even for coins taken on the step that brings them in.

### Changing tiles and returning to a room

`Scene.SetTile(x, y, "grass")` changes the authored tile under a world
pixel. Each scene packs the tiles it can use, including named tiles that
never appear in the initial map. Up to 25 changes occupy a sorted list.
The picture, kind and collision flags follow the latest successful edit,
including when a camera move brings that tile back on screen.

Edits and pickups share the 16 cells above. A 16×16 tile takes four
cells. A request that cannot fit leaves the tile untouched and
`Scene.SetTile` returns false. Retry after the frame wait. During a
scene change the SDK restores only the edits and pickups whose original
tiles Tiled marks `remembered`. `Scene.Forget()` clears that memory for
the next visit and leaves the current picture alone.

### Dialogue and inventory

Use `Scene.Cover(rows: 2)` and `Text.Print` on the last two playfield rows,
as in [dialogue-box](../samples/dialogue-box/). Omit the row count for a full
page. `Scene.IsCovered()` lets the game pause movement or keep playing.
The VDP window at $D000 expands above the HUD at a frame boundary. The
window stays fixed while the map scrolls. Its blank cells show the backdrop.
Game sprites appear in front of the page and behind the HUD. With
`hud: true`, the page can use the HUD rows too. `Hud.Print` continues
updating the underlying HUD.

`Scene.Uncover()` reveals the map at the current camera position. Previous
edits and pickups are intact. As on the other targets, while covered,
`Scene.SetTile` returns false and `Scene.Collect` returns zero. Activating
a scene closes the page. See [Portable2D](Portable2DText.md#covering-the-scene).

### Vertical blank

The 68000 prepares map cells, animation requests and HUD changes before
the wait. It budgets 18,000 clocks in 37 full NTSC blank lines.
Boot copies up to 1 KiB of patterns per blank (11,364 clocks including
setup). If the final slice and the pending picture cannot fit together,
the picture waits for a fresh blank.

| Order | Maximum | Clock allowance |
| --- | --- | ---: |
| Palette | 128 bytes at boot or when the program writes colors | 1,500 |
| Sprite table | 64 entries | 5,732 |
| Plane A edges | 33 cells across and 29 down | 1,066 |
| Plane B edges | The same, when its layer streams | 1,066 |
| Collected and edited cells | Up to 16 more cells in plane A's transfer | 1,184 |
| Scroll | Both axes of each plane | 200 or 250 |
| Bands | The scroll table and one or two columns of each strip, over plane A's edges | See below |
| Animated patterns | Four 8×8 patterns | 2,000 |
| Text and HUD | 48 cells with pickups or edits, 64 otherwise | 2,940 or 3,900 |
| Polling and margin | | 850 |

A program with collectibles or edits reserves 16 of the 64 writes for
the map. Moving the window split costs another 16 clocks in programs with a page.
Selecting the window table costs 12 more when a page can exceed the queue.
The maximum including margin is 16,588 clocks with both planes and no bands.
With bands the scroll table takes the clocks listed in
[Layers at another speed](#layers-at-another-speed), each strip 62 more for its
column, and a band faster than the scene up to 410 for its second one.
The HUD then takes only the cells that are left: at least eight, or down to one
when a fade, a sprite effect or the bands of another scene take that room too.
An edge goes out as runs of cells, up to two for a column or a row, because
the plane wraps. A run sets the address and the step between cells once (62
clocks) and then takes 12 clocks a cell. That is why both planes fit without DMA.
A strip takes 1,300 clocks in place of map edges and scroll. The raw
plane queue runs last, up to 64 cells (3,900 clocks). If its queued
cells exceed the remaining allowance, they take a fresh blank.
The HUD resumes at the next cell on the following frame. Animated tiles
take turns when their patterns cannot all fit. Each turn uploads a
whole tile using its current frame. The program resolves the active
room and the frame addresses before waiting. The sprite upload copies
four words per iteration, keeping the last writes inside blank even
when a full table, animated tile and the edges of both planes coincide. The build warns when a frame may
be skipped.

The camera guarantees 4 pixels per frame on each axis together.
Crossing one tile boundary on each axis of both planes still fits a single blank.
A larger jump across a streamed map refills the view with display off.

### Playing the benchmarks

Build the [frozen runner](../benchmarks/runner/) from the repository root.
Move with Left and Right, hold B to run and press A to jump. The pad has
no Select button, so the game's animation toggle stays on.

```sh
retrosharp --target md --out runner.gen --symbols-out runner.sym benchmarks/runner/runner.retrosharp.json
python3 tools/perf/frame_budget.py --benchmarks runner --target md
```

In [runner-hud](../benchmarks/runner-hud/), jump through the coins above
the stairs. The bottom row tracks the count while both axes scroll.
In [runner-lift](../benchmarks/runner-lift/), land on a crawler, press B
to lift it and press B again to throw it.

```sh
retrosharp --target md --out runner-hud.gen --symbols-out runner-hud.sym benchmarks/runner-hud/runner-hud.retrosharp.json
retrosharp --target md --out runner-lift.gen --symbols-out runner-lift.sym benchmarks/runner-lift/runner-lift.retrosharp.json
python3 tools/perf/frame_budget.py --benchmarks runner-hud runner-lift --target md
```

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

## Text and fixed HUD

`Text.Print(Ui, 2, 4, "ITEMS")` writes to the background at column 2,
row 4, counting from the first whole tile of the current view,
including the margins of a centred room. The text moves with the background and streaming can
replace it. The next scene drops that text. Prints after a request
belong to the incoming scene. Text on a HUD row uses the fixed window.
The HUD masks sprites with opaque paper. Elsewhere labels, numbers and
icons use transparent margins showing the backdrop, even on a page that
borrows HUD rows. Programs using both reserve two sets of font patterns.
A line of 20 cells costs up to 1,200 clocks plus 60 for the whole queue.

Declare a font with `Font.Asset`. Use `Hud.Print(Ui, 0, 0, $"SC{score,5:D4}")`
to show a label and a number. The highest row used plus one determines
`Hud.Rows`. Two rows leave `Viewport.Height` at 208 pixels. The window
replaces plane A below the playfield, with its own table at $D000.
Every HUD cell has priority and uses
opaque paper behind the ink, so sprites disappear even under spaces.
The fonts share a palette with up to 14 ink colors plus the paper.
The paper is white when the darkest ink has luminance below 64 out of
255 and the lightest is below 192. Otherwise it is black.

On a fixed board using `Tilemap.Set` or `Tilemap.Fill` without pages, text
and HUD writes go straight into the tile queue. There is no copy of
the screen in RAM to scan. The HUD still occupies the fixed window.

For other programs the compiler reserves two bytes per background cell from the
first through the last used column of each row. A dynamic position
can cost up to 1,792 bytes and the compiler warns at the print.
Each fixed HUD cell uses four bytes for the pending and displayed words.
Programs that cover the scene also keep a displayed word per text cell.

A print updates the cells it covers. Print spaces to erase any remaining
letters of a longer label. Programs that keep cells in RAM compare
the pending and displayed cells before each frame wait. Up to 64 changes (48 in a scene
with pickups or edits) go to VRAM in the same vertical blank as the sprite
table, scroll and entering edges.
The next scan resumes where the queue filled. On a page change, any
extra full batches take separate blanks before the window split moves,
so a shorter page does not reveal the longer page's old lines. While
turning a visible page, those blanks use the spare H32 window table at
$D800 with the HUD unless the page borrows its rows. Without frame waits each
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

## Play and measure emberwick

Build the [frozen adventure](../benchmarks/emberwick/) with its original
maps and art. The Tiled triggers use the SDK's generated object tables.
Entering a door places the hero at its destination in the next room.

```sh
retrosharp --target md --out emberwick.gen --symbols-out emberwick.sym \
  --build-report-out emberwick.json benchmarks/emberwick/emberwick.retrosharp.json
python3 tools/perf/frame_budget.py --benchmarks emberwick --target md
```

Walk with the directional pad. A swings the sword, talks and closes a
message. Start opens the bag. Select an item with Up or Down, confirm
with Start and use it with B. Walk east and then north to open the
chest. Its wand stays in the bag and the chest stays open when you
return. The cave entrance is at the north end of the central path.
The compiler warns that background text can scroll with a moving map.
The game pauses movement for dialogue and opens a separate bag scene.

## Play emberwick-regions

From the repository root, build the [frozen game](../benchmarks/emberwick-regions/)
and run the [sign and cave walkthrough](emberwick-regions.rdbg) with fresh
screenshot paths.

```sh
retrosharp --target md --out emberwick-regions.gen --symbols-out emberwick-regions.sym \
  benchmarks/emberwick-regions/emberwick-regions.retrosharp.json
retrodebug script docs/emberwick-regions.rdbg --json
python3 tools/perf/frame_budget.py --benchmarks emberwick-regions --target md
```

Walk northeast to the sign and press A while moving. The game stops
walking during the message. Close it with A, walk north and enter the
cave. The door automatically saves. Reset to resume at the entrance
with the same health. Start opens and closes the bag. Holding A in the
bag erases the save and starts a new game.

The nine rooms share 649 resident patterns including both font sets and all
sprite frames. Each room uses two of the four palette banks. The count
below excludes the reserved blank pattern.

| Room | Map patterns | Total of 1,535 | Opaque colors per bank |
| --- | ---: | ---: | --- |
| World | 54 | 703 | 15 + 7 |
| Grove | 32 | 681 | 14 + 7 |
| Entry | 76 | 725 | 15 + 13 |
| WestHall | 72 | 721 | 15 + 13 |
| Vault | 70 | 719 | 15 + 12 |
| Crypt | 64 | 713 | 15 + 12 |
| Hall | 75 | 724 | 15 + 13 |
| Chasm | 79 | 728 | 15 + 13 |
| Lair | 60 | 709 | 15 + 12 |

## Saved progress

In the [save sample](../samples/save/README.md), A adds a coin, Start
saves and B erases. Reopen the cartridge to continue from the last save.
`Save.Store`, `Save.Load` and `Save.Erase` use the
[shared two-copy format](Portable2DInput.md#saved-progress).

Programs that access cartridge RAM declare 8 KiB of battery-backed
SRAM in the header and report its use in `batteryRam`. The 68000
accesses one byte per odd address from `$200001` through `$203FFF`.
The flat ROM fits below it in 2 MiB. Programs without cartridge RAM
keep the full 4 MiB ROM space and the plain header.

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
`Animation.Frame`, `Animation.Pose` and `Animation.Advance` work without a display. Constant ticks fold at compile time. For a byte
counter, `Advance` compares and increments or resets the tick. `Frame` and
`Pose` each use a 256-byte table for each clip queried at run time, and a second
one for the high byte when the clip shows a frame past 255.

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
