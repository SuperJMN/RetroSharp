# Master System Target

Status: in development. The target descriptor, runtime memory layout, runtime
ABI projection, and a ROM compiler with static drawing, sprites (flips
included), portable input, Sega mapper program and data banking, the camera over
`Scene.Map` scenes and raw-route `Scene.Load` Tiled scenes with AABB collision
over their flags (large scenes split across banks), scene activation over
`SceneAsset` scenes, and music and sound effects on the PSG (with 2A03 and DMG
logs transcoded) exist. The CLI builds the target with `--target sms` and
writes a `.sms` ROM. The same backend builds the Game Gear with `--target gg`
(see Game Gear). The descriptor states the target contract those slices deliver. Until a slice
lands, the target compiler must reject the operations it cannot lower yet with
a diagnostic instead of accepting them silently.

The shared language and SDK surfaces live in `RetroSharp.Language.md` and
`Portable2DSdk.md`. This document contains only Master System capabilities
and target-visible differences. Code generation follows
`adr/0004-shared-z80-family-codegen.md`: the target reuses the Z80-family
builder and language core and owns only its hardware lowering, the Sega mapper
banking model, and the Z80 dialect. ADR 0016 extends that sharing to SDK
operations: a migrated operation family runs the Z80-family emitter that Game
Boy runs too, and the target supplies only its VDP, VBlank and memory
primitives.

## Capabilities

`MasterSystemTarget` in `src/RetroSharp.MasterSystem` is the executable
authority for these values. The target starts from the portable surface that
Game Boy and NES share; a slice widens a capability when its runtime lands and
updates this table.

| Capability | Current value |
| --- | --- |
| Target id | `sms` |
| Screen | 256x192 px; 32x24 visible 8x8 cells |
| Background buffer | 32x28 name table |
| Camera | Word X/Y positions and fine scroll on both axes |
| Runtime background writes | 64 tiles per frame; no separate attribute writes |
| Sprites | 64 total, 8 per scanline; 8x8 and 8x16 hardware modes |
| Palettes | Four logical background and four logical sprite slots on two 16-color hardware palettes |
| Colors | 16 RGB 2-2-2 entries per palette, 4bpp tiles; sprites share a palette with the background; a sprite asset may span four palette slots |
| Sprite transforms | None |
| Collision | Scene AABB plus camera-relative AABB/hit-top queries |
| HUD | `Hud.Print` in the screen's last background rows under a camera that does not scroll the map, and with sprites, 8 a row, under one that does (see HUD) |
| BGM and SFX | VGM logs for the SN76489 PSG |

Color capabilities follow ADR 0005: palettes are derived from the art, and
palette declarations stay four logical tones.

Hardware constraints behind these values:

- **Horizontal streaming.** The name table is exactly as wide as the screen,
  so it has no spare column. Horizontal streaming writes the leading column
  into the column the camera has just left and relies on the VDP option that
  blanks the leftmost 8 pixels. While that option is on, 248 pixels are
  visible. Vertical streaming uses the four spare rows of the 28-row table.
- **Background write budget.** Both edges of a diagonal camera step are written
  in the same VBlank, after the sprite table upload: the shared validator counts
  a 25-row column and a 33-tile row (58 writes), and the camera writes 57, its
  row covering the 32 name table columns. VBlank has room for both, so unlike
  Game Boy the second axis is not staggered to a later frame, and the budget is
  64 tiles per frame. An animated Tiled tile's upload (at most 128 pattern
  bytes) follows the camera's commit in the same VBlank; a commit that wrote both edges
  leaves it for the next frame (see Scene.Load Scenes). Camera moves stream background tiles
  (`ScrollEdgeWrites.Together`, the default).
- **Attributes.** Each name-table entry is two bytes that carry the tile, its
  palette, flips, and priority. Attributes travel with their tile, so the
  separate attribute budget is zero.
- **Palettes.** The VDP has two 16-color palettes. Background tiles may use
  either one; sprites always use the second. Portable four-tone logical slots
  are projected onto them: background slots into palette 0 and sprite slots
  into palette 1, whose entry 0 is transparent. The neutral palette plan owns
  the exact projection. A scene's tiles may also show in palette 1, in the
  entries the sprites leave free (see Scene.Load Scenes).
- **Sprite transforms.** The VDP cannot flip sprites; only background entries
  carry flip bits. FlipX and FlipY are supported through mirrored copies of the
  frames and tiles of the assets a draw may flip (see Sprite Drawing).
- **Sprites.** 8x16 is a global VDP mode, as on NES. A line shows the first 8
  sprites in SAT order whose rows cover it, whatever their X, and the earlier
  one is in front where they overlap; on the Game Gear, sprites outside the LCD
  window count too. Frame budgets reject more than eight on a line where they
  know the positions. The draws take the SAT's entries in the order they run
  in each frame (see Sprite Drawing). `ActorSlots.Draw` rotates its slots
  through its passes, so a full line drops a different actor on each frame, and
  overlapping actors of a pool swap which one is in front on each frame
  (Portable2D, "Sprites on a full line").

Requests outside these capabilities fail with a diagnostic that names target
`sms`: scene tile-flag queries, sprite
size modes, sprite and scanline counts, palette slots, background write budget,
and intrinsics missing from the `sms` catalog.

## Game Gear

The Game Gear is a profile of this target (`adr/0013-game-gear-is-a-profile-of-the-master-system-target.md`).
`--target gg`, or `gg` in a project's targets, writes a `.gg` ROM.

| Difference | Game Gear |
| --- | --- |
| Target id | `gg`, with its own `[target("gg")]` functions; `[target("sms")]` ones do not apply |
| Screen | 160x144 (20x18 tiles): the LCD window of the VDP's 256x192 image from (48, 24). `Viewport.Width` and `Viewport.Height` are 160 and 144 |
| Sprites | A draw's position moves into the window; pieces outside it land off the LCD or are hidden as on the Master System |
| Background | Without a camera, name table cell (0, 0) is the window's corner (scroll registers 48 and 200) |
| Camera | Register 8 is 48 - X and register 9 the camera's line minus 24, mod 224. Streaming plans for 20x18 tiles: the columns and rows a step brings into view are written in the name table beside the window, so no column is blanked. The camera reaches width - 160 and height - 144; `Camera.VerticalScrollMax` uses 160x144. `Camera.Apply()` takes the step, and the next frame wait writes the registers and the edge it brought into view with the sprites drawn for that camera, as on the Master System (#1566, #1571) |
| Color | RGB444: art quantizes to 4 bits per channel, and CRAM holds `%0000BBBBGGGGRRRR` words, low byte first. `Palette.Set` values and the logical tones stay RGB222 colors, each level spread to 4 bits |
| Start | Port `$00` bit 7, active low, held like the other buttons (no Pause NMI) |
| Audio | The same PSG; boot puts every channel on both speakers (port `$06` = `$FF`) |
| Art variants | `.gg.png` first, then `.sms.png` (before the unsuffixed file), then the unsuffixed file, then NES and Game Boy variants |
| Header | `TMR SEGA`, region `$7` (international Game Gear) |

The rest of this document applies to both machines, with the window's
geometry in place of the Master System's 256x192 screen.

`benchmarks/runner`, `benchmarks/runner-lift`, `benchmarks/frost-arena` and `games/push-box`
build for `gg` from the same projects.
The gameplay perception and frozen benchmark tests play the frozen copies of
runner and runner-lift there, and the frost-arena tests check its scene,
music and video writes there.

## Runtime Memory

`MasterSystemRuntimeMemoryLayout` is the single owner of compiler-reserved RAM.
System RAM is 8 KiB at `$C000-$DFFF`, mirrored at `$E000-$FFFF`.

| Range | Addresses | Purpose |
| --- | --- | --- |
| User locals | `$C000-$C0FF` | Whole-program game scalars, shared-body parameter slots, and scoped/inlined temporaries (256 bytes) |
| Sprite attribute shadow | `$C100-$C1BF` | Page-aligned, compacted VDP sprite table: 64 Y bytes, then 64 X/pattern pairs |
| Interrupt state | `$C1C0-$C1C1` | Frame-pending flag (IM 1 at `$0038`) and Pause press count (NMI at `$0066`) |
| Pause seen | `$C1C2` | The Pause press count the last `Input.Poll` consumed |
| Runtime scratch | `$C1C3-$C1C4` | Word scratch for generated code |
| Program bank state | `$C1C5` | The switchable bank the program flow runs in |
| VBlank scroll shadow | `$C1C6-$C1C7` | The register 8 and 9 values of the last `vblank_scroll_set` (`Tilemap.SetScroll`), or of the last `Camera.Apply` in a program that waits for frames, which each frame wait writes |
| VBlank state | `$C1C8` | With `Scene.Collect`, `Scene.SetTile` or animated tiles: the jobs the frame wait's vertical blank has spent of its budget (#1514) |
| Tilemap write state | `$C200-$C236` | With runtime `Tilemap.Set`: up to 18 queued writes (VDP command word and tile), then their count |
| User storage pool | `$C237-$DEFF` | Library RAM blocks first, the sprites' among them, then `UserStorage`: whole-program arrays, `ActorSlots` pools, source-declared library state, and spilled scalars (up to 7,369 bytes; #1434) |
| Stack | `$DF00-$DFFB` | Grows down from `$DFFC` |
| Mapper register mirror | `$DFFC-$DFFF` | RAM copies of the Sega mapper registers |
| RAM mirror | `$E000-$FFFF` | Hardware mirror of system RAM |

A library reserves its own RAM through the target's allocator
(`IZ80FamilyRamAllocator`, ADR 0019) only when the program uses what needs it:
its blocks come out of the start of the user storage pool, in the order the
library asks for them, and `UserStorage` is what remains. Portable2D reserves
the sprites' blocks before every other family's (#4919): a program that draws
sprites, or draws its HUD with them, takes the pass table (`sprite_passes`,
64-aligned, so at `$C240`: per first reserved sprite of a pass the mark of the
period in which the pass last took entries, 0 for none, and, a page on, the
first entry it took, which share their low address byte; 320 bytes with the 192
between them, #4516); one with paged sprite assets the paged sprites
(`paged_sprites`, at the start of a page: the 64-entry upload queue, its head,
tail and count, the draw tile base, the uploaded flag, the resumable upload
cursor, the budget and visit counters and the selection scratch, then, on the
next page, 8 bytes for each of the program's paged instances, #4587); a drawing
program then the table's state (`sprite_table`: `PublishedEnd`, the cursor, the
next shadow entry a draw takes, and the period's mark, 1 to 255, #4823) and the
draw's (`sprite_draw`: the position of the metasprite being drawn and the X of
its current piece); and one whose `Effect.Flash` or `Effect.Glow` shows in the
free palette the effects' state (`sprite_effect`: what they ask of the next
frame wait, #4636, and whether the draw being made shows its sprite's copy in
their colors, #4637). Portable2D keeps
there the run-time text cells (`text_cells`, with a run-time `Text.Print` or
`Hud.Print`: the first kept cell that changed and the one past the last that
changed, among the playfield's cells and among the HUD's, #4730, the cell the
next feed starts at, then two bytes a kept cell, its tile and whether it
changed, #3233, and, where `Scene.Cover` saves the scene's prints, the cells
outside the HUD again, #4788) and the state of a HUD drawn with sprites
(`hud_sprites`: the column each HUD row's walk starts at, #3241, and whether it
is drawn, 0 once a print to its cells may have changed them, #4515, #4517).
`Scene.Collect` and `Scene.SetTile` keep there, each block only in a program
whose paths read it: the change list (`tile_changes`, with `Scene.SetTile`: the
count, up to 25 changes and the pixel bounds of the changed cells, the changes
in one 256-byte page), the redraw queue (`redraw_queue`: up to 8 writes of a VDP
command word and a tile, their count and the name-table places a camera route
drops from them), a bit per collectible of the active scene with the scratch of
its routines (`collectibles`), the scratch of the shared cell routines
(`tile_change_scratch`, which `Scene.TileKindAt` and `Scene.TouchTiles` share),
the edge list of the column a camera that streams columns queued
(`column_list`), and, where a camera may stage the scene's rows, the row list
and its scratch (`collectible_rows`, #4868). The camera keeps there, each
block only in a program whose paths read it (#4869): its position (`camera`:
the shown and asked-for positions, the top edge's source and name-table rows
and the vertical scroll, the bytes a reset clears), only with a camera that
resets: one the program places, or one that starts left of a narrow scene or
above a short one (elsewhere `Camera.X`, `Camera.Y`, the camera's boxes and
the redraws of collected and changed cells read the scene's origin, where such
a camera stays); its edges (`camera_edges`: the edge tile
cursors, the end of the column being written, the column and the row a step
left for the frame wait, #1571, whether it moved, and the pixels its walk may
still move, #1790), with a camera the program places; the band of rows written
again (`scene_rows`: the band's next row and the rows it has left, the source
and name-table rows of the row the stage holds, whether it waits for the
vertical blank, #3975, the first row a box writes blank, #4012, and whether it
writes the HUD's rows blank too, #4282), where the camera stages the scene's
rows; the staged row (`camera_staged_row`, 32-aligned: one tile for each
name-table column, #2232), with a camera that streams rows or stages the
scene's; and the staged column (`camera_staged_column`, at the start of a page:
one tile for each of the name table's 28 rows, #4715), with `Scene.Collect` or
`Scene.SetTile` under a camera that streams columns. The extension passes the RAM flags of
pending transfers to the VDP budget through `EmitOpenVBlankBudget`. `Scene.Cover` keeps there (`scene_page`,
#4874) the state its last call set, what the name table shows (the scene, the
page, a page to blank for its next use, or a box's rows being written) and,
where a frame wait publishes the page, whether that holds the display off for
the frame wait's vertical blank (#3746); with `Scene.Cover(rows)`, the first
screen row the last call gave and the first screen row from which the name
table holds a box's rows (#4012); and, with `Scene.Cover(rows, hud: true)`,
whether the name table's rows at the HUD's are a page's, or about to be, which
hides the HUD's sprites (#4282) or, where the HUD is those rows, holds its kept
cells (#4290). In a program that covers the scene and keeps cells outside the
HUD, a byte (`scene_prints`) is nonzero once an uncovered playfield `Text.Print`
wrote a kept cell, cleared at boot and when a scene activation discards the
previous scene's prints (#4788).
A program that activates scenes keeps there (`world_activation`, #4872) the
active and the pending scene, the data banks of the active scene's tile columns
and flag rows, the pending scene's transfer cursor and the slot-2 bounds of the
active scene's tables (18 bytes, #4577), and after them only what it uses: the
scene's width, height and band rows, with scenes of different sizes; its start
column (#3524, #3604) and its start row (#3635), signed bytes, where one of
those scenes is narrower than the screen or shorter than the playfield; and
whether it repeats horizontally, with scenes that mix both kinds (#4016). Each
activation copies them from the scene's descriptor. A byte (`display_hold`) says
whether a follow or the boot holds the display off, in a program where one can.
A program with box queries or reads of a cell's kind keeps where the box starts,
the scene column of its first tile and how many columns it covers (`collision`,
5 bytes, 2 more for an X that reaches the query in RAM and 1 for the last row a
query that answers a row counts from), and one with `Scene.TouchTiles` the
answer its walk builds (`tile_touch`, 3 bytes). The target uses the extension's
`TransferHoldAddress` to defer pattern transfers during a scene change.
A program that requests pattern transfers reserves 271 bytes for the target's
`tile uploads` queue, its control bytes and scratch. The source timers take
three bytes per animated tile of the largest active set plus two flags.
A program that plays audio keeps there, last, the PSG player's state (`audio`,
16-aligned, 24 bytes, #4827): the music's shadow of the PSG registers (the last
latch byte of each of the eight, then the data byte of each tone, on one page),
the music's and the effect's stream positions and waits, the channels the
effect owns, the data banks both streams are read from and the data bank of
the music's loop event (#3411).
Every block is reported under the reserving library in the capacity report
(`libraryRam`), the build report (`libraryRam`), `.sym`, and the runtime ABI's
ranges; the boot clears it with the rest of RAM below the stack.

Writes to the mapper registers at `$FFFC-$FFFF` also land in RAM through the
mirror, so `$DFFC-$DFFF` always reads back the last value written to each
register and is never allocated. The VDP sprite table keeps a 64-byte gap
before its X/pattern pairs at offset `$80`, so the compacted shadow is uploaded
in two parts; in 192-line mode a Y value of `$D0` ends the sprite list. VDP and PSG ports and the write-only mapper
registers are hardware, not runtime allocations. Later slices add their own
ranges to the layout; it rejects overlaps, ranges outside system RAM, and
named addresses that belong to no range.

## ROM and Boot

A program that calls the cartridge RAM's hardware work (`battery_ram_out`,
`battery_ram_in`, `battery_ram_read`, `battery_ram_write`;
`docs/ArchitectureOverview.md`, "Target Intrinsics"), as Portable2D's `Save`
does, gets the Sega mapper whatever its size, as a 64 KiB ROM or larger: the
mapper's control register (`$FFFC`) reaches the cartridge's RAM, of which it
uses the first 8 KiB, and the header has no field for it. Any other program
keeps the cartridge its size selects, a 32 KiB one included, byte for byte.
The build report's `batteryRam` section names the cartridge (`sega-mapper+ram`),
why the build selected it, and each storage the program copies to or from the
RAM; the capacity report's `cartridge RAM` resource counts the bytes those
copies take of the 8 KiB.

Writing `$08` to `$FFFC` maps the RAM over slot 2 (`$8000-$9FFF`), which hides
the ROM bank there, and writing `$00` maps that bank back, as `$FFFF` (mirrored
at `$DFFF`) selected it. So a call loads its operands and calls one of three
routines (`Z80FamilyBatteryRam`, shared with the Game Boy) that open the RAM,
copy and close it; they lie in the fixed region, slots 0 and 1, like the work
RAM they copy, and never write `$FFFF`. The frame and pause interrupts touch
only work RAM and the VDP's port, so they run while the RAM is open. A console
switched off while the game runs finds the RAM closed. `MasterSystemTestMachine`
starts a machine with a cartridge RAM's bytes and records the writes to it,
which is how `MasterSystemSaveTests` and `GameGearSaveTests` switch the console
off and on.

`MasterSystemRomCompiler` runs the shared frontend preparation and compiles
`Main` with the Z80-family language core (`Z80FamilyLanguageCompiler`, Z80
dialect). `MasterSystemRuntimeCompiler` is the target lowering port, and the
core keeps its locals and word scratch in the user-local and runtime scratch
ranges of the memory layout. The functions the compiler's one decision shares
(`RetroSharp.Language.md`, "One body or a copy at each call") are emitted once
after `Main`, by the same core as on the Game Boy, with their parameters in
fixed slots; the build report lists the choices in `sharedBodies`. In a banked
ROM the bodies follow `Main` in the code banks, and a call gives the body's
bank and address to one helper in the fixed region, which maps the bank,
enters the body and maps the caller's bank again (#3761). Allocations past user RAM fail the build with the
same error as on Game Boy and NES, naming `user-locals` or `user-storage`, the
occupancy and free bytes of both regions, and what was allocated before it; a
Game Gear build names Game Gear.
`--capacity-report` prints `MasterSystemCapacityReportProjection`'s
`retrosharp.sms-capacity/v1` JSON for both machines (see `README.md`): both
user RAM regions — `locals` (`user-locals`, 256 bytes) and `userStorage`
(`user-storage`, the pool the libraries' blocks leave), each with its breakdown
by `ActorSlots` pool, Tiled spawn state, variables and temporaries — the
`user-locals` and `user-storage` resources, and `libraryRam`, the blocks the
libraries reserved. ROM banks are not
in it yet.

A program that fits before the header is a 32 KiB ROM without banking. One that
does not is banked through the Sega mapper (`MasterSystemSegaMapperBanking`, a
Z80-family windowed banking model): slots 0 and 1 keep banks 0 and 1 as the
fixed region (`$0000-$7FEF`, the header after it), and switchable banks appear
in slot 2 at `$8000` when written to `$FFFF`. When the fixed region leaves no room for
the 6-byte continuation stub, the build fails with `CapacityExceededException` on resource
`fixed-bank`, naming the machine (Master System or Game Gear), its capacity and what to write
instead: fewer activatable scenes or animated tiles, or less read-only data that a
runtime index reads in place.

Its read-only data then moves to data banks from bank 2
(`MasterSystemDataPlacement`): the boot name table, the sprite tiles, the
camera's scene, and each music and sound effect stream, packed largest first.
Data larger than one 16 KiB bank stays in the fixed region, which therefore
bounds it, except for a stream, named ROM tables and a scene's tile columns and flag rows. A
stream larger than a bank splits between its events across consecutive data
banks, each part but the last ending with a marker the player follows to the
start of the next bank (#3411). A scene takes
`2W + W×H` bytes of tiles (about 546 columns of 28 rows fit a bank), and past
one bank its columns, and likewise its flag rows, split across consecutive
data banks (`MasterSystemLineTable`, ADR 0007). Each of those banks starts with
the same table of 3-byte entries (the line's pointer and its bank) and then
holds whole lines; those banks come first, and a program that splits a table
or a stream is always banked. A stream takes its event bytes. `Main` continues into
code banks after the data banks; with its data out of the way, a program's code
may fit the fixed region, and its first code bank is then empty. Bank
continuation stubs and far jumps through veneers keep every jump that crosses banks
correct, and a loop whose jump back would cross banks starts the next bank when
it fits in one (`GameBoyBankingRoadmap.md`, loops kept in one bank); the vectors, boot, the VDP copy routine, the runtime routines, the
small tables (built-in tiles, colors, sprite frames, generated tables), and the
two bank helpers stay in the fixed region, so every call Main makes targets
fixed code and no call crosses banks.

Code reads banked data only from fixed-region routines, which map the data's
bank into slot 2 and then map `ProgramBank.Current`, the bank the program flow
runs in, back before returning:
- boot uploads the name table and sprite tiles that way, then maps the first
  code bank;
- the camera's column and row writers enter through a wrapper that maps the
  scene's bank; over a split scene they map each column's bank from its table
  entry;
- `Audio.Update` maps the bank of the music and of the effect stream, which
  `Music.Play` and `Sfx.Play` record, the next one when a stream goes on in the
  next bank, and the bank of the music's loop event, which `Music.Play` records
  too, when the music loops.

A program that fits in 32 KiB keeps all data in the fixed region, unchanged. The
ROM is rounded up to 64, 128, 256, or 512 KiB and the header states that size. The
banking tests build the `executable-banking` sample this way under a smaller test
capacity, and it ends with the state its source records.

The layout:

- `$0000`: `DI`, `IM 1`, the stack pointer from the layout, and a jump to boot.
- `$0038`: the frame interrupt handler reads the VDP status, which acknowledges
  the interrupt, and sets the frame-pending flag.
- `$0066`: the Pause NMI handler increments the Pause press count and returns;
  it touches no other state, so it cannot corrupt the frame in progress.
- Boot (banked ROMs first map banks 0, 1, and 2 into the three slots) reads the
  VDP status to reset the control port latch, writes the VDP registers for mode
  4 with the display off (name table at `$3800`, sprite attribute table at
  `$3F00`, sprite patterns at `$2000`), clears VRAM, fills CRAM with white
  (the empty scene's backdrop), ends the sprite list, clears RAM below the stack, uploads the static drawing and sprite assets
  the program has, and resets the camera's scroll registers; it also sets the
  RAM state of the sprite table (its first period) and empties the pattern
  transfer queue. Then it turns the display on with the frame interrupt enabled. Every
  VDP write happens there, with the display off. A program that starts with an
  activated scene leaves the display off until that scene's activation turns
  it on.
- After `Main` returns, the program idles in a `HALT` loop with the display on.
- `$7FF0`: the `TMR SEGA` header with the checksum of the ROM outside the
  header, region export Master System, and the ROM size.

Boot also writes volume 15 (off) to the four PSG channels, which power up with
arbitrary tones, so every program starts silent.

`Video.Init()` and `Video.Present()` emit no code: the display is configured at
boot. `Video.WaitVBlank()` clears the frame-pending flag and waits for the next
frame interrupt with `EI; HALT`, so an interrupt that arrives just before the
`HALT` is not lost; a frame whose work overruns still waits for the next one.
Operations beyond the video lifecycle, the frame wait, static drawing, sprites,
animation clips, actors, portable input, the camera, and audio still fail with a
capability diagnostic.

The `vblank_scroll_set(x, y)` hardware intrinsic (exposed to Portable2D games
as `Tilemap.SetScroll(x, y)`), as on Game Boy, shows the background from pixel
`(x, y)` with no scene behind it (with the window's offset on the Game Gear),
wrapping vertically at 224 lines. It keeps the values of scroll registers 8 and
9 in RAM, and every frame wait writes them first thing in its VBlank, the one
that uploads the sprites the loop drew: the background and the sprites move on
the same frame, and the registers never change on a displayed line (#1183,
#4818). A program may call it anywhere in its loop; the last call before a
frame wait wins, and it holds until another call, because every frame wait
writes it again. The camera keeps its scroll in the same shadow (#1566, #1571),
so the last of `vblank_scroll_set` / `Tilemap.SetScroll` and `Camera.Apply()`
before a frame wait wins. A program that never waits for a frame writes the
registers under `DI`/`EI` at once. Combining `vblank_scroll_set` with a
dialogue box (`Scene.Cover(rows)`) is rejected at compile time (`RS3100`)
because the VDP draws the box in the scrolled background name table.

The `vblank_palette_write(entry, color)` hardware intrinsic (#3346, #4825)
writes one CRAM byte: on the Master System one of the 32 entries
(`%00BBGGRR`), on the Game Gear one of the 64 bytes, two to an entry
(`GGGGRRRR`, then `----BBBB`); the entry wraps at the CRAM's bytes. The call
stores the byte in a RAM shadow of CRAM and marks it, in RAM the build report
names under `RetroSharp.MasterSystem` and reserves only in a program that
calls the intrinsic. The next frame wait writes the whole shadow to CRAM in
its VBlank, in order, so the Game Gear's latch of an entry's two bytes holds,
when a call marked it. Boot loads the shadow with what CRAM holds, and every
scene activation with the colors it loads, so a write lasts until a later
write or an activation that loads that entry. A program that never waits for a
frame waits for the next frame interrupt and writes the shadow there.

The `vblank_palette_read(entry) -> u8` hardware intrinsic (#4952) answers the
shadow's byte of that entry, the one that shows from the next frame boundary,
and wraps the entry as the write does. CRAM itself cannot be read, so a program
that only reads keeps the shadow too. Portable2D's screen effect is SDK source
over both intrinsics (#4955): `__rs_screen` keeps the CRAM bytes the scene
loaded, taken after each activation, and writes them darkened by its level at
the frame wait, so a faded screen stays black across a scene change.

The `bank_read(string table, u16 offset) -> u8` hardware intrinsic (#3346,
#4821) reads one byte from a compile-time-named read-only ROM data table
(`DeclareBankedData` up to 64 KiB, `DeclareRomTable`, or project `immutableData`). In an
unbanked 32 KiB ROM, referenced tables live inline and lower to a direct
indexed load. In a banked Sega mapper ROM, single-bank tables (`<= 16 KiB`)
pack into slot 2 (`$8000..$BFFF`) data banks and call a fixed-region helper
(`bank_read_byte`) that writes the target bank to `$FFFF`, reads `(HL)`, and
restores `ProgramBank.Current` into `$FFFF` before returning. Tables larger
than 16 KiB split into consecutive `BankAligned` 16 KiB chunks and dispatch
through `bank_read_paged` (`bank = firstBank + (offset >> 14)`,
`HL = $8000 | (offset & $3FFF)`).

## Sprite Assets

`SpriteAsset Name = Sprite.Asset("file.png")` reads the PNG (a `.sms.png` variant wins;
without one or the unsuffixed file, the `.nes.png` and then the `.gb.png`
variant is read, ADR 0010), cuts it into frames of its declared size, and each
frame into 8x8 pieces; empty cells are dropped and identical tiles are stored
once per asset. The explicit layout form (`Sprite.Asset(path, sourceWidth,
sourceHeight, slots, width, height, originX, originY)`) cuts each source frame
the same way but places its pieces from the logical origin, and mirrors them
inside the logical box, as Game Boy and NES do. Pieces above or left of the
origin draw there: such an asset's pieces take signed byte offsets and a draw of
their own that adds them as such, while other assets keep the unsigned draw, so
the form costs nothing elsewhere. A piece lies at most 255 pixels from the
origin on each axis, -128 to 127 once a piece lies above or left of it, the
mirrored copies included, whose pieces can lie there when the authored ones do
not; a piece out of that range fails with a diagnostic naming the asset. Pieces are always 8x8: the VDP's 8x16 mode applies to every sprite
at once, so the target keeps the size that wastes no tile. Tiles are 4bpp in
the sprite pattern table at `$2000`, which holds 192 tiles before the name
table, placed by `SpriteTilePlan` (#4568, #4570) with exact cross-asset 8x8
deduplication across all drawn sprite assets and their mirrored copies (using
`SpriteDrawPlan.DrawnFlippedFrames` so constant-frame flipped draws mirror only
those frames; undrawn declarations take 0 sprite tiles); a frame that needs
more than the 64 hardware sprites fails with a diagnostic. In multi-scene programs with scene-scoped sprite assets, resident sprite tiles (`0..R-1`) and
any sprite-HUD glyphs (`R..R+H-1`, with fixed CRAM 17–31 entries) upload once
at boot, while each scene's sprite set (`R+H..R+H+S-1`, stored as its own
content-deduplicated `MasterSystemDataBlob` so whole-game sprite art can span
multiple 16 KiB ROM banks) and per-scene CRAM 16–31 sprite palette upload
during display-off `Scene.Activate`. When the peak concurrent deduplicated
tiles (resident plus busiest scene, mirrored copies included) together with any
sprite-HUD font glyphs still exceed 192 tiles, `SpriteTilePlan` promotes the
largest eligible multi-frame assets (single-owner assets first, then bounded
multi-instance assets such as `ActorSlots<T, K>` up to the 64-slot runtime
table) to `paged` residency (`DoubleBufferedSlot`, placing their `2 × maxFrameTiles × instanceCount`
VRAM double buffers above the static/scene region) instead of failing or
streaming every sprite in the program (see Paged Sprite Assets, #4587,
superseding ADR 0011). Paged frame data packs into whole-frame 16 KiB
`MasterSystemDataBlob` chunks across multiple ROM banks, lifting ADR 0011's
512-tile single-bank cap. If static sprites and paged double buffers still
exceed 192 tiles (for example because an overflowing asset is drawn inside an
uncounted loop), the build fails with `RS3302` naming the asset and why paging
was refused.

The sprite palette comes from the neutral palette plan (ADR 0005) with the
Master System color capabilities: every sprite asset is a sprite color set, and
the plan places them in the second palette (CRAM 16-31), whose entry 0 is
transparent. The planned colors take only the opaque entries no sprite palette
declaration fixes: the plan packs them into that many entries, which then
spread over the free entries in order, so a declared tone keeps its color and
no art pixel shows it by accident. Assets that need more colors than the free
entries fail with a diagnostic instead of being quantized. An explicit
`Palette.Set` on a CRAM entry wins over the planned color of the pixels that
use it. Boot uploads the tiles and the palette with the
display off.

## Sprite Drawing

`Sprite.Draw(asset, x, y, frame, flipX)` and `Sprite.DrawTransformed` draw
through the sprite attribute table: Portable2D's Master System lowering
(`Portable2DMasterSystemSprites` in `RetroSharp.Sdk.Portable2D.MasterSystem`,
#4839) lowers them, `Sprite.Width`, the animation clips and the sprite table's
period over the target's SAT upload primitives. Frame layout,
bands, signed-offset clipping, sprite table reservation (`Z80FamilySpriteTable`,
#4516) and the spare-hiding tail are the Z80 family's (`Z80FamilySpritePieces`,
ADR 0016 D3.2, in `RetroSharp.Sdk.Portable2D.Z80Family`, #4917): the Master System answers its port
`IZ80FamilySpritePiecePrimitives` with what its SAT does with each axis (X as
is, shown from 0 to 255; Y less one, shown from 8 lines above the screen to line
190 as a SAT value; the Game Gear adds its LCD window's offset to both), the
bytes a piece carries (its tile index, which for paged assets is buffer-relative
and adds the selected buffer's `DrawTileBase` at draw time) and the store of one
SAT entry. For unsigned-offset draws (`sprite_draw`) and the on-screen piece
loop shared with `sprite_draw_signed`, `Portable2DMasterSystemSprites` supplies a
Z80 register-resident implementation (#4787) that uses the alternate register
set (`EXX`, `EX AF,AF'`), `LDI` for static tiles and the split page-aligned SAT
shadow (`$C100` Y, `$C140` X/pattern) — safe across the `$0038` IM 1 and
`$0066` Pause NMI handlers, which save and restore only `AF`. Each draw site
reserves, at compile time, as many hardware sprites as the widest frame it
may show has pieces, only the named frame's for a constant frame, as on every
target (`SpriteDrawPlan`); an if/else keeps the larger reservation of its arms. At
run time the site stores its position, points at the frame's pieces (a runtime
frame index goes through a frame pointer table), and calls one routine in the
fixed region. The reserved sprites name the pass and bound the budgets; the
SAT entries the pass writes are taken as it runs (`Z80FamilySpriteTable`,
#4516): the routine takes as many entries as the pass reserves from a cursor,
which each frame wait moves back to the table's start, so the shadow at
`$C100` holds, packed from its start and in the order they ran, only the
draws that ran since the last frame wait. A pass that runs again before the
frame wait writes the entries it took, so it shows only its last run: each
pass keeps the mark of the period in which it last took entries and the first
entry it took. Draws that share reserved sprites (the arms of an if/else) are
one pass where they start at the same sprite, and reserve as many there: a
draw of fewer pieces takes the stride of the one that starts there and hides
its spare, and one of more starts at a sprite of its own
(`SpritePlacementPlan`). When such arms all run in one frame, a draw may
find fewer entries left than it reserves, and then draws nothing. The routine then adds each piece's offset to the position as signed
words and writes the piece's SAT Y (line minus one), X and tile into the
entries. It writes every entry it took: a piece
off the screen, the spare sprites a smaller frame leaves and every sprite of a
frame past the last are written hidden. A piece up to 7 lines above the screen shows its
lower rows (its SAT Y wraps to the top); a piece below the 192 visible lines,
higher above them, or with x outside 0-255 stays hidden, since the VDP has no
negative X. A runtime frame index past the last frame shows no piece. A 16-bit
screen coordinate, an `i8` variable, field or element (read as its `(i8)`
cast) and a constant from -32768 to 32767 are signed, as on NES, so a sprite crossing a
screen edge loses the pieces past it and never shows them on the other side; a
byte coordinate is 0-255, and an explicit `(u8)` or `(i8)` cast keeps its
extension, so `(u8)-6` places the sprite at x 250 and `(i8)250` at x -6. The
reservation belongs to the draw site, except in a counted loop (Portable2D
"Logical sprites and animation"): there it holds one band per pass, and the
draw passes the band's first sprite to the routine. Hardware sprite slots
always share across mutually exclusive `if/else` arms (`SpritePlacementPlan`),
whether or not any asset is paged. For a bounded multi-instance paged asset
(such as `ActorSlots<T, K>.Draw`), each concurrent draw claims one of that
asset's runtime paging slots (`paged_sprite_claim_slot`) keyed by the loop
band's `Owner` index (so `ActorSlots` rotating draw order every frame never
thrashes VRAM buffers), falling back to the first unclaimed slot when an owner
is out of range or repeats in the same frame; per-frame claim flags reset at
`sprite_period_end`.

Each frame with pieces carries, after its piece count, four bytes that bound
its pieces' offsets. The routine first tests the position against them: when
every piece lands on screen, it writes each piece with 8-bit sums of the
position, the offset and the axis's bias and no
clipping (about 180 T-states a piece instead of about 250). Any other draw,
a sprite parked below the screen among them, clips piece by piece as above, so
what shows is the same either way.

The VDP cannot flip sprites, so flips are mirrored copies. For every asset some
draw may flip (a flip argument other than the constant `false`), the compiler
mirrors each frame's pixels inside the frame's own box, in X, in Y or in both as
the draws need, and cuts them into pieces like the authored frame. A flipped
sprite therefore keeps its logical position, as on Game Boy and NES, even when
the frame is not a multiple of 8 pixels. The mirrored tiles follow the asset's
own in the sprite pattern table and share any tile that already matches; their
frames get frame tables of their own. A draw whose flips are only known at run
time tests each flip argument and points at the frame (or the frame table) of
the flip it chose before calling the same draw routine; a constant flip picks
its copy at compile time, and assets nothing flips get no copies.

The `sprite_entry_set(index, x, y, tile, attrs)` hardware intrinsic
(`MasterSystemSpriteEntries`, #4823) writes raw SAT bytes `y` to `$C100 + index`
and `(x, tile)` to `$C140 + index * 2` (dropping `index >= 64` and evaluating
`attrs` for side effects only, since the VDP SAT has no attributes byte). In
programs that call `sprite_entry_set`, boot initializes `$C100..$C13F` to `$E0`
(`HiddenY`, hiding unused entries without terminating higher indices with
`$D0`), uploads `MasterSystemBuiltinTiles` to `$2000` if no sprite asset data
was uploaded, and VBlank uploads all 64 Y bytes (`$3F00`) and all 128 X/pattern
bytes (`$3F80`) via `OUTI` runs without writing `$D0` at `Cursor`. When
`Sprite.Draw` coexists, `Z80FamilySpriteTable` uses `PublishedEnd` (in `sprite_table`)
and runs `sprite_period_end` before the full upload so undrawn logical sprites
are hidden to `$E0` while raw entries persist; `Scene.Activate` resets
non-HUD shadow entries (`$C100 + reserved .. $C13F`) to `$E0` (keeping a HUD
drawn with sprites in its reserved leading slots) and writes `$D0` to `$3F00`.

Every `Video.WaitVBlank()` then publishes the frame: right after the frame
interrupt, in VBlank, the Y bytes of the entries the draws took since the last
frame wait and the end of the list (`$D0`) after them go to `$3F00`, and their
X/tile pairs to `$3F80` (the VDP reads no sprite past the end), then the
sprites' period ends: the cursor moves back to the first entry the draws take
and the mark steps (`sprite_period_end`). A sprite so shows only on frames
that draw it (#1684), and a frame end costs the sprites drawn, not those
reserved (#4516): nothing is hidden, since an entry past the cursor is never
uploaded. A HUD drawn with sprites keeps the table's first entries, before
the cursor's start, which it draws and hides itself
(see HUD, #4515). Programs that draw no sprite keep their
frame wait unchanged. Each copy is
a loop of eight unrolled steps, which a `JR` enters part way through to do the
remainder first (#1165): `OUTI`, 16 T-states a byte where `OTIR` takes 21, and
`LD (HL),A; INC L`, 11 T-states a hidden sprite where a `DJNZ` loop takes 26.
On `frost-arena`, with 58 reserved sprites, that saves about 800 T-states a
step.

### Sprite effects

The VDP's sprites share one palette, CRAM 17-31, so `Effect.Flash` and
`Effect.Glow` (#4637) show in entries of it that no other sprite, HUD glyph,
palette declaration or scene tile shows: the highest entries left once the
sprite colors of the resident art, the HUD and every scene are planned, one
for each hardware color of the sprites a draw may show with an effect, which
start with those colors in every sprite palette the program loads. Each such
sprite gets a copy of its tiles in those entries, in the orientations it is
drawn in and with its residency, which the build report lists as
`<sprite> (Flash and Glow)`; a draw that asks shows the copy's frames, and any
other draw, of the same sprite too, its own tiles. Scene tiles that show in the
sprite palette (#4157) leave those entries alone. Glow lightens every color
component by 0, 1 and 2 thirds of its range, Flash makes them white (the
levels of SDK source's step). SDK source writes the entries' colors, those
the scene loaded lightened by the level and darkened by the screen effect's,
through `vblank_palette_write` in the frames whose level changes (#4955); the
compiler names the entries (`portable2d_sprite_effect_entries`), and the frame
wait uploads them with the rest of CRAM. A frame that asks for neither writes
nothing (#4636). With fewer spare entries than the colors need, no
room for the copies in the sprite pattern table, or a paged sprite, the draws
blink and the build warns (RS2003) saying which. The effects show in colors of
their own for all the sprites drawn with them or for none, as on the other
targets, so the warning at each draw names the sprites that keep them from
showing.

The library's Master System assembly lowers the effects
(`Portable2DMasterSystemSpriteEffects` in `RetroSharp.Sdk.Portable2D.MasterSystem`,
#4918): what the draws ask, which copy a draw shows and the entries' bits; the
target keeps the copies and the colors it plans, and the effects' RAM.

### Paged Sprite Assets

When the deduplicated sprite tiles (mirrored copies included) together with any
sprite-HUD glyphs exceed the 192 tiles of the sprite pattern table,
`SpriteTilePlan` promotes only the largest eligible multi-frame assets to
`SpriteResidency.Paged` (`DoubleBufferedSlot`, #4587, superseding ADR 0011).
Static `resident` and `scene` sprites keep their VRAM tiles intact and incur
zero VBlank tile uploads; programs that fit without paging emit identical code
with zero runtime overhead and no warnings.

Each promoted paged asset reserves `2 × maxFrameTiles × instanceCount` VRAM
tiles above the resident, HUD, and scene-sprite region (one front/back double
buffer per concurrent instance, up to 64 runtime slots total across all paged
assets). Single-owner assets (such as the hero) are promoted ahead of bounded
multi-instance assets (such as `ActorSlots<Enemy, 2>`). Raw 4bpp frame slices
(each `(orientation, frame)` pair) pack whole into 16 KiB read-only chunks,
which the extension adds as its ROM data, across as many Sega mapper ROM banks
as the art needs, addressed by fixed-region 4-byte slot descriptors and 6-byte
`(bank, srcLo, srcHi, tileCount, piecePtrLo, piecePtrHi)` frame tables.

At run time, `Portable2DMasterSystemPagedSprites` in
`RetroSharp.Sdk.Portable2D.MasterSystem` (#4917) keeps the following state in
Portable2D's `paged_sprites` block.
- **Selection (`paged_sprite_select`):** Each runtime slot tracks its
  `ShownFrame`, `OtherFrame`, `LoadingFrame`, `ShownBufferBit`, and per-period
  `ClaimFlag`.
  - If `ShownFrame` already matches the requested `(orientation, frame)`, the
    draw sets `DrawTileBase` to the shown buffer's first tile and emits pieces
    immediately.
  - If the requested frame has zero pieces (transparent/empty) or is out of
    range, the draw hides the sprite without disturbing buffers or an in-flight
    load.
  - If `OtherFrame` matches, the buffers swap immediately with zero VRAM writes
    (instant ping-pong reuse).
  - If a load is already in flight on the slot, it finishes first; otherwise the
    slot records `LoadingFrame`, clears `OtherFrame`, and pushes its slot index
    onto the block's 64-byte FIFO ring queue, continuing to display its
    previous coherent frame (or hidden before its first frame loads) so a sprite
    never tears across frames.
- **VBlank upload (`paged_sprite_upload`):** Runs at the start of
  `sprite_frame_end` in VBlank before SAT publication, copying contiguous runs
  of 32-byte tiles with 32 unrolled `OUTI` instructions (`sprite_stream_tile`),
  switching slot 2 only when reading banked chunks and restoring
  `ProgramBank.Current` afterwards:
  - `>= 2` pending camera/scene-row edges (diagonal scroll): **0 tiles**
    (yields completely to the edges and SAT so every video write stays outside
    the active display).
  - `1` pending edge: **4 tiles** when no other VBlank writer shares the blank
    (completes a 16×16 hero frame in 1 VBlank; `MasterSystemVBlankBudget`
    defers after-camera jobs on that VBlank), or **2 tiles** when runtime
    `Tilemap.Set`, tile animation, or `Scene.Collect`/`Scene.SetTile` shares
    the blank (leaving room for 64-sprite SAT, a full column edge, and
    collectible/tile-change edge redraws inside VBlank).
  - `0` pending edges: **6 tiles** when no other VBlank writer shares the
    blank, else **4 tiles**.
  - Visits at most 3 queued slots per VBlank. Once a slot's remaining tile count
    hits zero, its `LoadingFrame` promotes atomically to `ShownFrame`, the old
    `ShownFrame` moves to `OtherFrame`, and `ShownBufferBit` flips; the next
    frame's draw selects the new buffer. A single-owner 16×16 hero frame change
    therefore appears within `<= 2` displayed frames (stationary or scrolling on
    one axis) and in `1` displayed frame with 0 VRAM writes on ping-pong reuse.

The frame budget is checked at compile time: more than 64 hardware sprites in a
frame or more than 8 on one line fail with a diagnostic, counting every frame
and flip a draw may show. `Sprite.DrawWorld` projects through the camera (see
Camera and Scrolling). The `sprite-draw` sample
draws three faces and answers its functional scenario like Game Boy and NES.

## Actors and Animation Clips

`Animation.Clip(firstFrame, durations...)` is compile-time data: the clip's
frames run from `firstFrame`, each for its duration in ticks, and its frame
indices and total length must fit in a byte. `Animation.Frame(clip, tick)` is a
constant for a constant tick; otherwise the shared Z80-family lookup
(`Z80FamilySpriteAnimation`, ADR 0004) wraps the tick in A by subtracting the
clip's length until it is shorter, then compares it against each frame's start,
so a clip of n frames costs n - 1 compares after the wrap; Game Boy emits the
same code.

`ActorSlots` pools are ordinary source over portable calls: their actors draw
with `Sprite.Draw` and `Sprite.DrawTransformed`, whose sprites count against the
64 hardware sprites in the pool's bands like any other draw in a counted loop.

The target declares `ClipsSpritesAtLeftEdge`: a sprite draw takes a signed X
and hides the pieces left of the screen. So a pool's `Place` keeps a position
left of the scene's start on the page before it (`xHi` 255), instead of wrapping
it to the right end of the first page, and its `Draw` passes a signed X. It
still draws an actor that starts up to 64 pixels left of the camera, and shows
the pieces of it that reach the screen, where a byte X would have shown it at
the right edge (#1167). `DrawAndTouchPlayerTop` and `DrawAndCapturePlayerTop`
draw in the same way, and test the player's top contact with the same signed
X, so an actor partly shown at the left edge is stomped as it is seen (#1178).
On the Game Gear the draw moves that X into the LCD window; the VDP image has
48 pixels left of the window, so a piece can start there and the columns of an
actor at window X -1 to -15 that cross into the window show. The other pool operations, such as `TouchPlayer`,
`TouchTiles` and `LandOnTiles`, keep the byte X, so they skip an actor that
starts left of the camera: it neither touches nor lands. Game Boy and NES draw
a byte X, so their pools do not change.

## Static Drawing

Portable2D.MasterSystem's `Portable2DMasterSystemBackgroundSetup`, which the
target runs through its `CreateBackgroundImage` extension hook, turns the
program's static setup into a `MasterSystemBackgroundImage` that boot uploads
after clearing VRAM and filling CRAM, still with the display off; a program
built without the library boots the blank background, the built-in tiles in
their default colors:

- `Palette.Set(index, color)` writes CRAM entry `index` (0-15 background,
  16-31 sprites) with an RGB222 color `%00BBGGRR` (0-63).
- `Palette.Background(slot, t0, t1, t2, t3)` and `Palette.Sprite(...)`, as
  typed declarations or setup statements, keep four logical tones (ADR 0005),
  lightest first, projected onto RGB222 grays as NES projects them onto its
  grays: tone 0 `$3F`, 1 `$2A`, 2 `$15`, 3 `$00`. Background slot `s` (0-3)
  writes CRAM entries `4s` to `4s + 3`; sprite slot `s` (0-3) writes entries
  `16 + 4s + 1` to `16 + 4s + 3`, leaving its tone 0 to the transparent entry
  16. Declared entries win over planned colors, as `Palette.Set` does: a
  background declaration replaces a `Scene.Load` scene's planned colors in its
  four entries, and art-derived sprite colors keep off declared sprite entries.
- `Tilemap.Set` and `Tilemap.Fill` write the name table at `$3800`, 32x28 cells
  of which 32x24 are visible; each cell uses palette 0, no flip, no priority,
  except a cell showing a sprite asset's tile (below).
- In a scene with a tileset, `Tilemap.Set` and `Tilemap.Fill` take the number of
  a tile of the scene's tilesets (#2368). Each scene loads the tiles the
  program's calls may place after its map's, and a table in ROM per scene turns
  the number into the scene's tiles, one plane per subtile: the run-time call
  queues one write for each subtile at the scene's grid (x and y count tiles of
  the tileset, so a 16x16 tileset has 16 columns); static setup looks the number
  up at build time (#2373). As on the Game Boy and the NES, the map is drawn at
  the setup step that loads the scene: setup cells set after that step show
  over the map; cells set before it, and every cell under a scene the program
  activates, are covered where the map has cells (#2375).
- **`Tilemap.Set` with runtime arguments** is queued in RAM. The next frame
  wait writes the queue to the name table in VBlank, before the sprites, so a
  write never lands in the picture. The Game Boy and the NES follow the same
  rule (#1806); both targets share the hardware queue (`Z80FamilyCellWriteQueue`)
  and Portable2D's Z80-family emitters (`Z80FamilyTilemapSetEmitter` and
  `Z80FamilyTextCells` in `RetroSharp.Sdk.Portable2D.Z80Family`). A program that never waits for a frame writes
  each cell in the next VBlank.
  - **Arguments:** x 0-31, y 0-27, tile 0-255. A constant out of range fails
    with a diagnostic. At run time x wraps within its row and a row past 27 is
    dropped, since its address would reach the sprite table or a VDP register.
  - **Capacity:** 18 writes, about 10 to 14 lines of the VBlank, so the camera's edges,
    the sprite table and paged sprite tile uploads keep their room after it. A scene
    activation drops the queued writes, which were meant for the scene it
    replaces.
  - **Overflow:** a write that finds the queue full waits for the next frame
    interrupt and empties the queue in its VBlank, so a loop that writes more in
    one frame (drawing a whole board) takes extra frames instead. During that
    wait the frame's other VBlank work does not run: the sprites keep their last
    table and the music skips a tick.
  - **Built-in tiles:** a program that writes the tilemap at run time gets them
    and its colors uploaded at boot, even with nothing drawn statically.
- Tiles 0-5 are built in, in 4bpp: 0 empty, 1-3 solid in colors 1-3, 4 a
  checkerboard of colors 1 and 2, and 5 a frame in color 3.
- **Tiles from 6 show the sprite assets' tiles** when the program has sprite
  assets and no scene, in NES's numbering (ADR 0012). This applies when the
  setup draws such a cell or the program writes the tilemap at run time.
  - **Numbering:** assets come in declaration order, frame after frame, and each
    frame contributes every 8x8 cell of its source frame row by row, empty ones
    included.
  - **Upload:** boot copies them after the built-in tiles; the copy may live in
    a ROM bank.
  - **Palette:** their cells take the sprite palette (attribute bit 3), at boot
    and in every run-time write; glyph cells, numbered after them, keep the
    background palette.
  - **Limit:** more than 250 such tiles fail with a diagnostic.

Background colors 0-3 start as white, orange, red, and black (`$3F`, `$0B`,
`$03`, `$00`), the colors the NES target starts its background with, so the
built-in tiles show without a palette; `Palette.Set` replaces any of them, and
the glyphs of a setup `Text.Print` take the background entries no `Palette.Set`
or declaration fixed, from entry 1 on, for the font's colors. In a program
whose scenes number their own tiles (a `SceneAsset`, `Scene.Load` or
`Scene.Strip`), the glyphs instead take the last entries those writes leave,
one for each font color no written entry shows, from entry 2 on, and each
scene's art plans its colors into the entries before them, so every activation
keeps the glyphs' colors; the program's palette writes are applied before its
scenes are planned, so they bound both.
White is the backdrop of the empty scene a program without one has: boot fills
CRAM with it, so a program that uploads no video image shows it too.

The upload copies the tiles, the name table rows that hold drawn cells (boot
already cleared the rest), and the 32 CRAM entries with one shared VDP copy
routine. A `Scene.Load` scene's background patterns follow the built-in tiles
in the same copy (see Scene.Load Scenes), after the glyphs of a setup
`Text.Print`, which take tiles 6 on in a program with such scenes. Assets other than sprites, music and
sound effects, and `Tilemap.Fill` with runtime arguments still fail
with a capability diagnostic. The `static-drawing`
sample builds for the target; its functional scenario `static-drawing.sms.json`
compares the visible name table with the authored scene and checks that no VRAM
write happens with the display on.

## HUD

`Hud.Print` writes the HUD's kept cells as `Text.Print` does (Portable2D, "The
HUD"). Under a camera that does not scroll the map the HUD is the screen's
last background rows. Under one that does, the VDP scrolls the background
whole, one vertical scroll a frame, so no background row stays still, and the
HUD is drawn with sprites (`Portable2DMasterSystemHudSprites` in `RetroSharp.Sdk.Portable2D.MasterSystem`, #3241); the build report's
`hud` entry says so, with the RAM its cells, cursors and drawn byte take:

- **Sprites.** The HUD takes the first 8 hardware sprites of each of its rows,
  before any draw site's, so they come first in the sprite table. A line shows
  the first 8 sprites whose rows cover it, so a full line drops an actor, by
  the pool's rotation ("Sprites on a full line"), never a glyph. The frame
  budgets count the rest; 8 rows at most.
- **Drawing.** A frame wait after a print, before the vertical blank publishes
  the table, walks each HUD row's kept cells and writes a sprite for each glyph
  at its cell, the blank background drawing none, and hides the row's slots
  past its last glyph; the Game Gear adds its window's offset. The sprites stay
  as drawn until the next print to the HUD, which may have changed the cells:
  the shared hide spares them, and a frame wait with no such print since walks
  nothing (a byte, which a print to the HUD clears, #4515). A print
  to the HUD gives the frame wait's feed of the playfield's prints nothing to
  walk, and a print to the playfield does not draw the HUD again (#4517).
  Nothing is written to the name table for them, and the lines behind the HUD
  show the map. A row draws at most 8, from the column its cursor holds: a
  walk that meets a ninth glyph leaves the cursor there and the HUD to draw
  again, so a row of more glyphs rotates which 8 it shows, walked on every
  frame, and none stays unseen; it flickers.
  The build warns at such a row, and the program reads `Hud.UsesSprites`,
  true here, to write a shorter one (#3375).
  Under a camera that scrolls vertically the 8 is the VDP's own: a line shows 8
  sprites, and its vertical scroll is latched once a frame, so no line
  interrupt keeps a background row still. On the Master System a camera that
  scrolls blanks the left column, sprites included, so a glyph in column 0 does
  not show: the build warns at such a print (RS2011, #3713).
- **Tiles and colors.** The glyphs load twice: as background tiles for
  `Text.Print`, and as sprite tiles, the same fonts in the same order, so a
  glyph's sprite tile is its background tile plus one constant. They always
  follow the resident sprite assets' tiles (at `ResidentTileCount`, with
  `SpriteTilePlan` reserving `SceneGapTiles` before any scene sprite window or
  paged double buffers), and boot copies them to the sprite pattern table. When
  the sprite assets plus HUD glyphs exceed 192 tiles, `SpriteTilePlan` promotes
  eligible large sprite assets to paged residency first; if resident tiles,
  scene or paged buffers, and HUD glyphs still exceed 192, the build fails with
  `RS3302` instead of overlapping them. Their colors take the sprite palette's
  entries that the sprite assets and the program's palette writes leave,
  through the shared palette rule; entry 0 stays transparent.

## Camera and Scrolling

`Scene.Column`, `Scene.Flags`, and `Scene.Map(width, streamY, height)` declare a
scene of `width` columns of `height` tiles, as on Game Boy and NES; undeclared
columns are empty, and so are the flags of columns without `Scene.Flags`. The scene
is stored column by column in the fixed region with a pointer per column, and
boot draws it into the name table around camera (0, 0). A scene without camera
calls is drawn once, as its band.

A program that names no `Camera.Init` has the camera over the whole scene, as
`Camera.Init` with the scene's width, stream row and height would set it up
(#1717). `Camera.Init(width, streamY, height)` must repeat the scene's width and stream
row as constants, and names a height: the scene's, or fewer rows from its top,
as Game Boy allows, which `Camera.VerticalScrollMax()` answers within (the
camera still streams the whole scene). It resets the camera to (0, 0), so a
move before it moves the camera from (0, 0). The first `Camera.Init` leaves the
name table as boot drew it and the scroll registers follow at the next
`Camera.Apply`, which the frame wait writes in VBlank. A later one, in a program
that streams and activates no scene, draws the screen again (#2125): in a
vertical blank it turns the display off, uploads the rows boot drew, resets the
camera and both scroll registers to the screen's corner, paints again the cells
`Scene.Collect` took and `Scene.SetTile` changed, and turns the display on in
the next vertical blank, so it never writes video during the picture. A program that never places or applies the camera
emits no camera code, so its `Camera.Init` only checks those arguments, and its
camera queries read the scene where boot drew it.
`Camera.VerticalScrollMax()` answers the largest
camera Y inside that height, `(height - 24) * 8` or zero, and fails with a
diagnostic when that does not fit its byte result. `Camera.SetPosition(x, y)` stores the
requested position as words. `Camera.Apply()` does the frame's background work
(`Portable2DMasterSystemCamera`):

- it moves the shown camera toward the request by at most 8 pixels per axis, so
  a far request is reached over several frames while every frame stays correct;
  the walk is the one the Game Boy emits (`Portable2DZ80FamilyCameraStep`, #1790), which
  moves to the tile's edge and crosses it, and goes by the sign of the target
  minus the position read as signed words;
- it writes the one column and the one row of tiles that step brings into view:
  the row staged in RAM outside the vertical blank, which copies it (#2232),
  and so the column in a program that collects or changes tiles (#4715);
- it sets the scroll registers: register 8 to `-X` and register 9 to `Y`
  modulo 224.

In a program that waits for frames the application has two phases (#1566,
#1571). `Camera.Apply()` only takes the step: it moves the camera and its
cursors, keeps the registers' values in the VBlank scroll shadow, and marks the
column and the row the step brought into view (`camera_edges`). It writes no
video, so the loop may call it anywhere, before or after its update. The next
frame wait writes the registers first thing in its vertical blank, then the
sprite table drawn after that `Camera.Apply()`, then the marked column and row
(the camera's commit, `camera_commit`), followed by the work that follows the
camera: `Scene.Collect`'s drain and the animated tiles. The background, its new
edges and the sprites thus change in the same vertical blank, so a sprite at a
scene place stays on it while the view moves, and the column a step brings in
never shows before the scroll that shows it. The Master System needs this: its
name table is as wide as the screen, and the column a step writes lies under the
blanked strip only once the step's scroll shows; written ahead of that scroll,
it would show for a frame, at x 8 to 7 + step going right (#1571). The
background reaches the screen a frame after the step, as on the Game Boy and
the NES.

On both Sega profiles the target owns the physical `vblank_wait`. Even
without a library it waits for a fresh interrupt and publishes the enabled
hardware queues. It writes the scroll and palette and releases the display
before enabling interrupts. It then drains cell writes, publishes the SAT
and drains the tile upload queue.

`Portable2DMasterSystemExtension` plans its work after the build has prepared
the cell queues, sprite reservations and transfers (#5036). Before the target
clears `FramePending`, the extension publishes the selected page, feeds cells,
draws the HUD and stages rows. It drains changed cells before the SAT on a
stationary background. With a camera it commits the edges and drains changed
cells after the SAT and before tile uploads. A band alone publishes its row
after uploads. The source library owns animation and the sprite clock.

That vertical blank has a budget (`MasterSystemVBlankBudget`, #1514). Beside
the registers, the queued `Tilemap.Set` writes and the sprite table it holds two
jobs of at most about 20 lines each: a job the frame end ran in that blank (the
paged sprites' VBlank upload when `PagedSprites.Uploaded` is non-zero), a camera
edge, the row of the scene a dialogue box writes blank or again
(`Scene.Cover(rows)`), the drain of the `Scene.Collect` and `Scene.SetTile`
queue, and the animated tiles' upload. An edge's collected and changed cells
cost the blank nothing: they are in the staged column or row it copies (#4715).
Portable2D opens the budget with the edges the commit is about to write,
about 80 T-states, and, in a program with paged sprite assets, counts a job
when `paged_sprite_upload` actually uploaded tiles in that blank (`Uploaded` in `paged_sprites`); the
sprites' upload and the edges run first and spend a job each when they run,
since they must show with the sprites and the scroll the frame wait took, while
the drain and then the upload each take a job when one is left, about 40
T-states, and otherwise wait for the next vertical blank. A queued write or an
animation frame can thus show a frame late, and a camera that brings in a
column and a row every frame holds both back until it slows; the 2-pixel follow
camera brings in a column at most every fourth frame. The budget takes one byte
of RAM (`$C1C8`) and is emitted only with `Scene.Collect`, `Scene.SetTile` or
animated tiles; a program without a camera drains and uploads in every frame
wait. With 64 sprites, a full-height column, a full queue and an upload due,
whose drain and upload the frame wait used to write together, its last write
ran past the blank into the picture, and so did a column of taken coins
alongside 64 sprites and paged tile uploads when the budget did not count the
upload; with the budget, the worst frame wait the tests load ends a few lines
before it.

The camera takes one step between two commits: a `Camera.Apply()` after one
that moved the camera since the last commit does nothing, so a loop that
applies the camera twice a frame still walks it at most 8 pixels a frame, and
each frame wait has at most one column and one row to write. A
`Camera.Apply()` before the first frame wait takes its step, which that frame
wait writes. A camera reset (boot, `Camera.Init`, a scene's commit) drops the
marked edges; boot and a scene's commit also write the registers and the
shadow, and `WorldShow` writes the shadow and the marked edges before it turns
the display on. A scene activation's first call, which turns the display off,
drops the marked edges, so the old scene's column never lands in the new
scene's name table, however many calls a frame makes. A program that
never waits for a frame applies the camera, edges and registers, where it calls
`Camera.Apply()`: the application waits for the next frame interrupt, as a
frame wait does, and writes them in that vertical blank with the same commit
and budget as a frame wait, so the `Scene.Collect` and `Scene.SetTile` queue's
drain and the animated tiles take a job only when the edges leave one, and a
loop that applies its camera does so at most once a frame (#1807).

Which column and row each step writes comes from the shared camera plan
(`SdkCameraStreamPlan`, see `SdkArchitecture.md`) with a 31x24 streaming
viewport in the 32x28 name table: the name table holds the scene columns from
the camera's left tile + 1 to its leading column (left tile + 32), and the rows
from its top tile to the bottom edge (top tile + 24). The plan also gives the
ring the cursors wrap in (32 columns, 28 rows) and the scene size their source
cells wrap at. The target keeps the physical part: the VDP writes and the
scroll registers.

A scene shows once: left of its first
column and past its last the camera shows the blank tile, at boot, after each
activation and in every column and row it streams, counted from its X, a signed
word, and not from its column cursors (#3330), whatever the scene's width
(#3900). A scene that declares `Scene.RepeatHorizontally(scene)` (or
`Scene.RepeatHorizontally()` for a single unnamed scene) repeats every `width`
columns instead: the column cursors count round at the width and no column is
tested against the scene (#4016). A program whose scenes all repeat or all show
once keeps only that path; one that activates scenes of both kinds keeps a
1-byte flag in `WorldActivation` RAM (`RepeatsHorizontally`), copied from each
scene's descriptor on activation, and tests it in the camera and collision
routines. The camera starts left of a scene narrower than the screen's columns
(32, or 20 in the Game Gear's window), by half the columns it leaves free, rounded down to a tile, so that it
shows centred (#3524): the boot's name table, the reset at `Camera.Init` and
each activation's commit start the camera there, which a program of scenes of
both kinds reads from the active scene's descriptor (`StartColumn`). A camera
that a call moves horizontally shows the start through the scroll register, with
the column cursors from it. A camera that no call moves horizontally, one that
only moves vertically included, or a program with no camera call, keeps the
scroll register at the screen's corner, where the background HUD, the cells
`Text.Print` and `Tilemap.Set` write and the screen effects' scrolls stay at
their screen columns, and draws the scene into the name table from the start
instead: name table column `c` shows scene column `start + c`, in the boot's and
each activation's image and in every row the camera streams (#3604, #3631), as
the camera's description says (`SdkCameraStreamingFeatures.ImageHoldsStartOn`).
Camera X holds the start either way. A collected or changed cell is
redrawn in the one name table column that shows it, and camera queries find
nothing outside the scene. Above its first row and past its last the camera
shows the blank tile (built-in tile 0), unless the scene repeats vertically;
with a sprite HUD the rows
past its last are those behind the HUD at the camera's lowest position (#3374).
The camera starts above a scene shorter than the playfield (24 rows, 18 in the
Game Gear's window, less a HUD's) that does not repeat and starts at row 0, by
half the rows it leaves free, rounded down, so that it shows centred (#3635),
read from the active scene's descriptor (`StartRow`) where the scenes differ in
size. A camera that a call moves vertically shows the start through register 9,
with the row cursors from it, over the name table's last rows, blank. One that
no call moves vertically, or none, keeps register 9 at the screen's corner,
where the HUD and the cells `Text.Print` and `Tilemap.Set` write keep their
rows, and draws the scene's first row at name table row `-start` instead, where
the camera's columns, collected and changed cells find it too. Camera Y holds
the start either way, which the follow's bounds read.
Horizontally the name table has no spare column, so boot turns on the VDP's
blank left column whenever the camera scrolls: the screen shows the 248 pixels
from camera X + 8, and the column under the blanked one is the one rewritten. A camera that only scrolls
horizontally keeps the scene as its band of rows from `streamY`; rows outside
the band keep their static drawing. A camera that scrolls vertically wraps the
28-row name table at 224 lines and streams rows into its four spare rows; it
needs the scene to start at row 0 (`streamY` 0) and at most 255 rows tall, and
fails with a diagnostic otherwise. A column write covers the 25 rows a screen
can show and a row write the 32 resident columns, so a diagonal step writes 57
entries.

The camera without a scene, and a `Camera.Init` that differs from it, fail
with a diagnostic.

`Scene.RepeatVertically()` (see the
[Portable2D reference](Portable2DSdk.md#repeating-scenes)) declares that the
scene repeats vertically: the camera streams its first rows again past its
last, boot draws all 28 name table rows with the scene's rows in turn even
before the camera moves, the camera shows the whole height whatever rows a
`Camera.Init` names, and
`Camera.VerticalScrollMax()` fails since the camera Y has no end. The walk
already goes the shorter way round, by the sign of the target minus the
position. Camera queries over the declared scene count their row
from the camera's top source row instead of dividing the world pixel row (see
Collision), so they stay right below camera Y 0 and past a wrap of the camera
word. Activating scenes and repeating one fail with a diagnostic.

`Scene.Strip` (see the [Portable2D reference](Portable2DSdk.md#scene-strips))
composes a scene 32 columns wide from its image and lowers it like a
`Scene.Load` map that repeats vertically. The camera scrolls, so the VDP blanks
column 0: the strip lays its borders and fill over the 31 columns from column 1,
column 0 repeats the left border's outer column, and `Viewport.Left` is 8. On
the Game Gear the strip is the window's 20 columns wide and `Viewport.Left` is
0. The mirrored end border becomes tiles of its own rather than name-table
entries with the flip bit, at the cost of the border's tiles once more.

`Camera.Follow`, its follow policies and `Sprite.DrawWorld` take the neutral
Portable2D frame contract, as on Game Boy and NES: the plugin rewrites the frame
loop, `Camera.X/Y/ScreenX/ScreenY` and the world-space draws in source, and the
target only answers the camera words (via Portable2D's `CameraX` and `CameraY` machine-extension operations)
from the camera the screen shows, `Camera.XLow/YLow`. A follow step moves
the camera at most two pixels per axis, which `Camera.Apply` reaches in the same
frame. Over a scene taller than the playfield a follow frame publishes a
variable camera Y, so the camera streams rows and the followed scene must start
at row 0, as every vertical camera needs; over scenes no taller it streams none
(#3654).
`managed-world` builds for the target (tracked as
`bin/managed-world.sms`); its emulator test walks the hero right and down and
checks every frame that the camera moves at most two pixels per axis inside the
room, the screen shows the room, no VRAM write lands on a visible line, and the
hero stays on screen. `deadzone-follow`, whose dead zone is written in its own
source, answers `deadzone-follow.sms.json` like the scroll samples.

The `source-free-scroll` and
`source-vscroll` samples answer their functional scenarios
(`source-free-scroll.sms.json`, `source-vscroll.sms.json`): every visible scene
tile is checked through the scroll registers on every frame, all VRAM writes
happen outside the active display, and the camera advances one tick per frame.
`cross-target-camera`, whose marker draw takes a runtime flip, answers
`cross-target-camera.sms.json` the same way under its RIGHT and LEFT inputs.

## Scene.Load Scenes

`Scene.Load("map.tmj")` (or `.tmx`) takes a Tiled map through the raw route
(Portable2D.MasterSystem's `MasterSystemTiledWorldImporter`). The neutral importer
(`LogicalTiledMapImporter`) owns the parsing, the tilesets, the geometry, the
scene slice and its collision flags; the library's importer cuts each placed tile's art (a
`.sms.png` tileset variant wins, with the same fallback as sprites) into 8x8
cells, plans one 16-color background palette for them with the neutral palette
plan (ADR 0005), and encodes 4bpp patterns with the planned entries, each
distinct one once, from tile 6 after the built-in tiles. The background layer
shows through the scene's empty cells, as on Game Boy and NES. The result is a
scene like a `Scene.Map` one, so the camera, its streaming plan and the
collision queries read it unchanged.

- The background uses palette 0, and the sprite palette's entries when palette
  0 alone would show the art with a loss (#4157): quantized colors or tones of
  a tile merged into one color. The scene is then planned over both palettes,
  sharing entry 0: palette 0's entries the scene takes, and in palette 1 the
  sprites' colors as they are and the entries no sprite, palette write or HUD
  glyph drawn with sprites takes (that HUD's glyphs keep the lowest of those),
  and that plan wins when it merges fewer tones or shows the art closer. Sprites
  and glyphs keep their entries and colors. A tile whose art palette 1 shows
  takes a tile number from 255 down, below which every scene's palette-0 tiles
  stay (the build fails, naming both scenes, when they do not), so one tile
  number tells every write of a cell its palette: the boot and activation name
  tables, the camera's columns and rows, `Scene.SetTile`, collected cells and
  `Tilemap.Set`. The frames of an animated tile show in one palette. Those
  tiles' patterns upload after the scene's own, and an activated scene's color
  transfer runs on to the last sprite entry it fills. The build report's
  `spritePaletteTiles` lists each such scene, its tiles by tileset and id, and
  the CRAM entries it fills. `Palette.Set(16, …)` keeps the scene in palette 0.
- Palette 0's
  entry 0 is the map's background color when it declares one, the most used
  color otherwise; transparent pixels show it. In a program whose run-time
  prints share the palette with its scenes, a derived entry 0 is the most used
  color that is not the one color of a font drawn in a single color, so its
  text shows over the scene; when the map declares that color as its
  background color, or its art has no other color, the build warns, naming the
  scene and the font. A font of several colors shows over any entry 0. The
  border, and the left column a scrolling camera blanks, show sprite entry 0 (register 7), which sprites never
  show: it copies entry 0 when the map declares its background color or the
  scene's tiles show in the sprite palette, whose entry 0 their art shows as
  the scene's, and the
  entry the scene's tiles show most otherwise, so a sky drawn with solid tiles
  reaches the edge instead of a black strip. A color set
  on that entry, by `Palette.Set` or a palette declaration, reaches the border
  too. Without a `Scene.Load` scene it copies entry 0. Each activated scene
  brings its own (its color transfer runs on to that entry), and a
  `Palette.Set(16, …)` wins. Art with more colors than both palettes leave is
  quantized with a warning. Only the tiles the scene slice can show, its rows
  and the background rows under them, take tiles and colors.
- Tiled animations use the shared Portable2D timers in `background_animation.rcs`.
  Each root owns one stable background pattern per 8x8 cell. All placements
  show those patterns, so streaming and the name table stay unchanged. Boot
  and scene activation copy the first frame into these tiles. Before each
  frame wait the active scene takes a 60 Hz tick unless activation is pending.
  The VDP continues to deliver frame interrupts while the display is off.
  `BackgroundAnimation.SetEnabled(false)` freezes both the timers and any
  pending transfers. Passing `true` resumes them. Each activation restarts
  the new scene and discards the old transfers at commit.
- `vblank_tile_upload(string table, u16 offset)` requests an aligned 8-byte
  row in a named ROM table. The first bytes give the destination tile (0–255),
  count (1–4), and little-endian byte offset of the patterns in that same table.
  Four bytes are reserved. The extension writes rows in animation order and
  frame order within each animation, then the patterns. Each transfer fits one
  16 KiB mapper window. A scene can have 32 animated tiles of 256 frames each,
  subject to the 64 KiB table limit including padding. Invalid rows are ignored.
  The queue holds 32 distinct destinations. A new request for one already
  waiting replaces it in place. A further distinct destination when full is
  ignored. `vblank_tile_upload_hold(bool paused)` suspends or resumes the queue.
- Each vertical blank writes whole entries from ROM with `OTIR` up to
  128 bytes (four cells), restoring the program bank after transfers. They
  follow the sprite table or, with a camera, the edges and cell drain when
  [the budget](#camera-and-scrolling) leaves a job. Entries that do not fit
  keep their turn for the next blank. `SdkTileAnimationPlan` warns when an
  animation may skip a frame, conservatively charging an extra cell per
  subsequent transfer when the roots do not all fit together.
- A scene addresses at most 250 generated tiles, below the sprite patterns at
  tile 256; past that the build fails with a diagnostic. The glyphs of a setup
  `Text.Print` take the first G of them in every scene, the scene's own tiles
  following from tile 6 + G, and a scene with no room left beside them fails
  naming the font, its glyphs and the scene. Its tile columns and
  flag rows are stored uncompressed and split across data banks when they do
  not fit one (ADR 0007), so the bound is that a bank holds a table entry per
  column and one column, and likewise for rows (about 5,400 lines).

The `tiled-hscroll` (full, offset, short, and the diagonal speed sweep),
`tiled-vertical-scroll`, `tiled-cross-target-2d-scroll` and `tiled-tall`
samples, and `tiled-animation`, build for the target and answer their functional scenarios
(`*.sms.json`) like the scroll samples: every visible scene tile through the
scroll registers on every frame, VRAM written only outside the active display,
one camera tick per frame, and slot 2 back on the
program's bank after every frame. Their checkpoints follow the Master System's
timing and its 24 visible rows, so the bottom-aligned start of `tiled-hscroll`
is camera Y 48, and `tiled-tall` stops its camera at Y 128 (`MaxCameraY()`
has an `sms` variant). Animated tiles keep their frames' durations and freeze
with `BackgroundAnimation.SetEnabled` as on the Game Boy and the NES, on the
screen of the shared `TileAnimationScenario` (`MasterSystemTileAnimationTests`);
`tiled-animation`'s Select toggle reads as never held
(ADR 0008). The `tiled-gb-*` samples stay Game Boy samples: their camera
limits are the Game Boy's.

## Scene Activation

A program that declares `SceneAsset` scenes (`SceneAsset Stage1 =
Scene.Load("stage1.tmj");`) and switches between them with
`Scene.BeginActivate`, `Scene.AdvanceActivation`, `Scene.IsActivating` and
`Scene.IsActive` lowers them over the neutral scene catalog in
`RetroSharp.Sdk.Portable2D.MasterSystem` through `MasterSystemMachineExtension`
(`Portable2DMasterSystemWorldActivationEmitter`). A scene's id is its place in the catalog, and
such a program is always banked. `Scene.Cover()`, the page a pause screen
shows over the active scene, activates nothing: see "Covering the Scene".

- Every scene goes through the raw route and must start at the first scene's
  stream row; a scene that starts at another row fails with a diagnostic that
  names both scenes.
- Scenes may differ in size. The camera and collision code is built once, for
  the largest width and height, and when the sizes differ the activation
  copies the active scene's size into the scene size state, so the camera's
  source cursors, the column and row wraps and the box queries' bounds count
  in the active scene. A program whose scenes share one size keeps the
  constants. `Camera.Follow` takes the active scene's vertical limit as a
  16-bit word, so scenes of any height up to 255 rows follow; the game's own
  `Camera.VerticalScrollMax()` keeps its 8-bit result and refuses a scene
  taller than 55 rows on the Master System and 49 on the Game Gear.
- When the camera reads the scene or a collision query reads its flags,
  single-bank tile-column and flag-row tables pack into shared 16 KiB data
  banks, while only multi-bank split tables take consecutive bank-aligned
  banks (#4577). Each activation copies the active scene's banks and slot-2
  table addresses into RAM; boot copies the first scene's.
- Each scene also keeps its patterns, the name table it shows at camera (0, 0)
  (the static drawing's cells with the scene over them), and its background
  colors. A program with one scene starts with it active, as on Game Boy and
  NES; with several, boot draws none until one is activated.
- `Scene.BeginActivate` records the pending scene; the active one stays on
  screen. The first `Scene.AdvanceActivation` turns the display off, keeping
  the frame interrupt, and each call copies at most 1 KiB of the pending scene
  into the VDP with interrupts off (patterns, name table, the tiles shown in
  the sprite palette, then colors; a part the scene lacks takes no call; about
  21,500 cycles of `OTIR`) and answers 0. Under a HUD in the background the
  name table's copy stops above the HUD's top row, so the HUD's rows keep what
  they showed and the HUD shows whole, with what was last printed, from the new
  scene's first picture (#4121); a HUD print made as the activation begins
  shows once it ends. The rows below the screen, which only `Tilemap.SetScroll`'s raw
  scroll shows, keep what they held. The call that finds everything copied
  makes the scene active, maps its banks, resets the camera to (0, 0) when the
  program uses one, ends the sprite list at its first entry and ends the
  sprites' period, which drops the draws made so far, when the program draws sprites, turns the display
  back on and answers 1. So no frame shows a sprite of the previous scene,
  however long the game's first step takes before its next frame wait, and that
  wait uploads no draw made before the commit. Once automatic camera follow is
  registered the commit leaves the display off: the follow places the camera on
  its target unseen, on both axes, writing the name table the camera holds there
  with interrupts off (the rows a camera that streams rows holds, each over its
  32 columns, 3 to 4 frames; else its 32 columns, 21 on the Game Gear,
  one at a time, about 2.4 frames), instead of walking there 8 pixels a frame
  (#1509, #3331), and then turns the display on at the next frame interrupt
  (#1507). A far entry into runner-lift's level
  shows about 15 frames after the request instead of 280. Without a pending
  activation, it answers whether a scene is active. A program that keeps
  calling `Audio.Update` between calls keeps its music, since no call takes a
  whole frame.
- `Camera.Apply` does nothing while an activation is pending, so the camera
  never writes the old scene over the name table being copied, and
  `Scene.SetTile` and `Scene.Collect` are refused, as on every target (#1694).
  The first `Scene.AdvanceActivation` also drops what the old scene left for
  the next frame wait: the camera's last edges and the queued redraws of
  collected and changed cells, so a program that advances twice before that
  wait does not have them written into the new scene's name table (#1571,
  #1694).
- `Scene.AdvanceActivation();` as a statement still advances: the Z80-family
  core evaluates a call that an inlined function returns even when its value is
  dropped.
- Advancing or asking about an activation without `SceneAsset` scenes fails
  with a diagnostic.

Activation resets no actor state itself. An `ActorSlots` pool filled
from Tiled is emptied by the document Portable2D's game analyzer generates
(`Portable2DSdk.md`, "Spawning from Tiled"): the `world-activation` sample
runs Stage1, Stage2 and Stage1 again with its crawler in such a pool, Stage2
shows no actor, and Stage1 spawns its crawler afresh.

## Covering the Scene

`Scene.Cover()` and `Scene.Uncover()` (Portable2D, "Covering the scene") lower
over Portable2D's operation `RetroSharp.Portable2D.ScenePage(state, row)`, in
the library's Master System assembly (`Portable2DMasterSystemScenePage`, #3746,
#4874). The target offers it the hardware work: the display off and on, the
name table cleared from a row (`EmitClearNameTable`), the scroll a frame wait
writes in place of the shadow's (`EmitFrameScrollOverride`), the start of a
frame wait (`EmitFrameWaitPreparation`) and the vertical blank's jobs. The VDP has one
name table, and a second one switched by register 2 would take 48 to 56 of the 192
sprite tiles from every program that covers, so the page takes the name table
itself, shown from its first cell:

- **The page shows.** The frame wait that finds the page asked for waits for
  the frame interrupt, turns the display off in that vertical blank, writes
  the column and the row the camera's last step left and the queued redraws of
  collected and changed cells, so nothing of the scene is left to land on the
  page, and clears the name table. It then goes on as any frame wait: its
  vertical blank writes the scroll, the screen's corner (the Game Gear's
  window), drains the page's prints, publishes the sprites the game drew for
  the page and turns the display on.
- **While it shows**, the scroll registers hold the corner and the camera's
  scroll stays in the VBlank scroll shadow. What writes the scene's name table
  is held: `Camera.Apply` takes no step, from the call that sends the writes
  to the page (under `Game.Run`, a frame before the page shows), so the
  camera's position, cursors and edge lists stay as they were, and a `Camera.Init` that would draw the screen
  again only resets the camera. `Scene.SetTile` and `Scene.Collect` are
  refused by the library. Tile animation goes on: it writes patterns. The HUD,
  sprites under a camera that streams, shows as on any frame. A run-time
  `Tilemap.Set` lands on the page and goes with it. The Master System keeps
  its left column blanked, as while the camera scrolls, so a print at the
  page's column 0 does not show there.
- **The scene comes back.** The frame wait that finds the scene asked for
  turns the display off the same way, clears the name table and calls
  `scene_write`, the one routine that writes the scene's cells again as the
  scene holds them now (#3971, #3996): looping the band's one-row stager
  (`scene_row_stage`) and `WriteRowLabel` over the scene's rows, so each row
  brings back the scene's own cells, its collected and changed cells from
  `Z80FamilyRowLists`, and the cells the scene printed (`text_patch_row`).
  Uncover, placing a held camera (`camera_place`, #1509), and a camera restart
  (`camera_restart_screen`) all call `scene_write`. The display comes on in the
  vertical blank that frame wait goes on to, with the camera's scroll and the
  scene's sprites.
- **Prints.** A run-time `Text.Print` keeps its cells in RAM as always; the
  feed moves them into the queue only while the name table shows the screen
  they were printed for, so a print made with the cover under `Game.Run`,
  a frame before the page shows, waits for the page instead of landing on the
  scene. An uncover and a cover in the same step leave the page on screen, to
  be cleared by the next frame wait as a page that opens.
- **The scene's prints** (#3950, #3971). A `Text.Print` the scene showed
  outside the HUD before the cover comes back with it, and the page's text
  over the same cells does not. The page's prints write the kept cells the
  scene's use, so the call that sends the writes to the page copies the kept
  cells outside the HUD away, two bytes a cell after the kept cells
  themselves, and starts the page with none printed; the call that sends them
  back copies them home. A kept cell's second byte says in its bit 1 that a
  print wrote it, and `scene_row_stage` ends by patching each such cell of the
  row into `CameraStage.Row` (`text_patch_row`, reading the saved copy when
  writing under an uncover-then-cover). A print belongs to the name-table cells
  it wrote, and what writes a cell after it forgets it, so it does not come back
  over the later write: a run-time `Tilemap.Set`, the redraw of a cell
  `Scene.SetTile` changed or `Scene.Collect` took as it joins the redraw queue
  (`text_drop`), and a column or a row the camera brings in, on the step that
  queues the edge (`text_forget_column`, for the rows that keep a cell above the
  HUD, and `text_forget_row`, from the row's entry of the kept rows' table). The
  camera takes no step from the call that sends the writes to the page, so
  the cells it finds are the scene's; and a `Camera.Init` that draws the screen
  again calls `scene_write`, which preserves the scene's prints, collected, and
  changed cells together. A one-byte RAM flag (`scene prints.Printed`) stays
  `0` until a run-time print writes a playfield kept cell while writes target
  the scene (not on the page and not on the HUD) and is cleared again when a
  scene activation discards the previous scene's prints (#4788); while it is
  `0`, `text_forget_column`, `text_forget_row`, `text_patch_row`, and
  `text_keep_scene` return at once, and `text_drop_page` clears only the page's
  prints without restoring `Saved`. A program that prints outside the HUD over
  the uncovered scene and whose prints keep more cells than leave room for the
  copy (the kept cells and those outside the HUD together over 768, as a print
  at a column and a row that are not constants makes them on the Master System)
  gets a build warning and no copy: its scene's prints do not come back
  (#4059).
- **A scene activation** closes the page with its first transfer, which
  turns the display off and replaces the name table.
- **A scene no camera streams** (#3942, #3996): one that fits the screen, or a
  program without a camera. Its HUD is the background's last rows, so the page
  is the rows above them: the publication clears those rows only, both ways,
  and the HUD's rows keep showing and taking `Hud.Print` on every frame. The
  scene comes back through the same `scene_write` loop over the rows above the
  HUD, staging each row from the boot name table or the active scene's name
  table, applying `Z80FamilyRowLists` for collected and changed cells, and
  patching scene prints through `text_patch_row`. A run-time `Tilemap.Set` made
  before the cover is kept nowhere the uncover reads, so it does not come back:
  `Scene.SetTile` is the change the scene keeps.
- **Cost.** Three bytes of RAM (`scene_page`), the shared `scene_write` /
  `scene_row_stage` / `WriteRowLabel` routines in the fixed region, and a
  compare in each frame wait and each `Camera.Apply`. A program that also
  prints outside the HUD pays for the scene's prints: two bytes of RAM a kept
  cell outside the HUD (32 in `samples/pause-screen`), one byte for `scene
  prints.Printed`, and `text_keep_scene`, `text_drop_page`, `text_patch_row`,
  and the forget helpers in the fixed region. While no uncovered playfield
  print has been made since boot or the last scene activation (`Printed` is 0),
  a column or row scroll pays only the flag check (~32 T-states per column
  scroll; measured on `emberwick-ai-fixture`, `text_cell` drops from 297.6 to 0
  and `text_forget_column` from 158.1 to 3.3 T-states/step), and cover/uncover
  skips copying `Saved` (#4788). Once an uncovered playfield print runs, the
  full scan applies (1,031 cycles on a column step and 94–369 on a row step in
  `samples/pause-screen`) until the next scene activation clears the flag
  (scrolling over a print does not reset `Printed` to `0`). A program with no
  `Scene.Cover(rows)` pays nothing for the box below. The screen has no picture
  for the frames the clear and the repaint take: 1 as the page opens and 4 as
  it closes in `samples/pause-screen`, 1 and 2 over the hall, bounded by tests
  at 4 and 10. The game's loop waits those frames, so its music does too.

### A dialogue box

`Scene.Cover(rows)` (Portable2D, "A dialogue box") is the same operation with a
first screen row that is not 0 (#4012, #3996), working over every kind of scene
(row-streaming camera, column-only camera, and scenes no camera streams). The
VDP takes its vertical scroll once a frame, so a second picture cannot start at
a line of the screen as the Game Boy's does: the box's cells are the scene's
own name-table cells under the camera (or fixed screen), written blank, printed
on, and written again with the scene's cells. The display stays on and the
scroll registers keep the scene's scroll.

- **The rows.** The box takes the name-table rows the screen shows at its
  rows, from the row asked for to the playfield's last. A camera that stands a
  part of a cell down a row shows them that many lines above the screen rows,
  so the box sits on the scene's cell grid, up to 7 lines up, and as many
  lines of the scene's next row show under it.
- **One job writes them.** `page_publish`, at each frame wait, compares what
  is asked for (the scene, or a box from a row) with what the name table
  holds, and starts a job of the band's routine below when they differ: the
  rows from the smaller of the row the name table's box starts at and the row
  asked for, to the playfield's last, blank from the row asked for and the
  scene's above it. That one job opens a box (all blank), closes it (all the
  scene's), blanks it for a new use after `Scene.Uncover(); Scene.Cover(rows)`
  in one step, and moves its first row either way; a box that shrinks gets
  the rows it leaves back with the lines the scene printed in them, which
  `text_patch_row` then reads from the copy the page keeps of them. The job
  writes one row in each vertical blank, the camera's budgeted row. It
  starts once no redraw of a collected or changed cell is still queued, so
  none lands on the box. A box of `rows` rows is blank `rows` frames after
  the frame wait that finds it asked for, and the scene is back `rows`
  frames after the one that finds it gone.
- **The prints.** The feed holds the page's prints until the job has written
  its last row, as it holds them until the whole page shows. It then places
  each at the name-table cell the screen shows at its screen cell
  (`page_place`): under a scrolling camera, the camera's left column more in
  the place's five bits of column and, under a camera that streams rows, the
  camera's top row more around the name table's 28 rows; over a fixed scene,
  its screen cell directly. A print above the box's first row is dropped: those
  cells are the scene's.
- **While it shows**, what holds the scene's name table under the whole page
  holds it under the box: `Camera.Apply` takes no step, from the call that
  sends the writes to the page until the scene's last row is back. The game's
  update goes on from `Scene.Uncover()`, a few frames before the camera does.
  A run-time `Tilemap.Set` writes the name table's cell, as with no cover; no
  clear comes for it.
- **The whole page and a box.** The whole page asked for over a box takes the
  whole page's path, which clears the name table; a box asked for over the
  whole page gets the scene back that way first, and opens at the next frame
  wait.
- **A scene activation** replaces the name table, box included; the frame
  waits after its commit write the rows the box had again from the new
  scene, before the game's first update in it. A
  `Camera.Init` under a box draws the scene again, whole, as with no page;
  the frame waits that follow open the box again and place its prints again
  (`Z80FamilyTextCells.EmitPrintPageAgain`, in a program that keeps the
  scene's prints apart).
- **Cost.** Three bytes of RAM (the page's row and the box's, and the job's
  first blank row), the band's routine and RAM below, about 190 bytes of
  fixed region for the publication's part and `page_place`, and, a kept cell
  the feed moves, a call and about 130 cycles.

### A page over the HUD's rows

The state's bit 2 (`Scene.Cover(rows, hud: true)`, #4281, #4282,
#4290) asks for a page that covers the HUD's rows too. Under a camera that
scrolls the map the HUD is sprites over the name table's rows at its screen
rows, which the page so takes; the HUD's sprites hide while they are the
page's. Over a scene no camera streams the HUD is the name table's last rows,
which the page takes; they are written again from the HUD's kept cells when it
leaves them. One byte, `scene page.Hud`, says for both whether those rows are a
page's.

- **The whole page** under a HUD of sprites clears the whole name table anyway;
  its publication, with the display off, records whether the page it shows
  covers the HUD. Asked for again, while it shows, with the HUD's rows or
  without them, it only records that, and the HUD hides or shows.
- **The whole page over a HUD in the name table** clears the playfield's rows
  and then, with bit 2, the HUD's; without it, it writes the HUD's rows from
  the kept cells (`scene_write_hud`), since a page that a new use blanks may
  have had them. The scene's way back, `scene_write`, goes on to the screen's
  last row in such a program, the HUD's rows staged from the kept cells
  (`text_hud_row`), so it leaves the scene and the HUD; a camera restart uses
  it too. Asked for again, while it shows, with the HUD's rows or without
  them, the page takes or gives back those rows alone, with the display off
  for that frame, and keeps its text.
- **The HUD's kept cells** wait while the name table's rows are a page's: the
  feed moves none of them, and `Hud.Print` goes on changing them. What gives
  the rows back writes them whole from those cells; a box does so a row a
  frame, and the feed's walks go on meanwhile, as while any band is being
  written, so a cell printed after its row was written moves once the last
  row is back.
- **A scene activation**, which leaves the rows of a HUD in the name table as
  they are, writes them from the kept cells at its first transfer, with the
  display off, when they were a page's.
- **A box** reaches the screen's last row: the job writes the rows past the
  playfield's blank when the box asked for covers the HUD, and with the scene's
  cells, or the HUD's kept cells where the HUD is those rows, when the name
  table's box did and the one asked for does not; any other box ends at the
  playfield's last row, as before. The same rows asked for over the HUD's or
  not are another box, which starts a job, and is blank again.
- **The HUD's sprites** draw nothing from the start of a job that writes the
  HUD's rows blank, or from the whole page's frame, until the job that gives
  them back to the scene has written its last row, or the scene's frame: the
  HUD hides its slots itself. They come back whole, from the HUD's kept
  cells, which `Hud.Print` writes meanwhile.
- **The prints.** A `Text.Print` at a HUD row writes the page's copy of the
  HUD's cells (`Z80FamilyTextCells`, #4281), cells outside the HUD that the
  feed places on the page, under a box through `page_place`. Under a HUD of
  sprites, a `Text.Print` the build proves runs only under a box that covers
  the HUD's rows (Portable2D's cover walk, at the game's call when a library
  makes the print) takes no sprite tile for its glyphs and counts in no HUD
  row's sprites (`SdkStaticSetupPlan.HudPrints`, #4284); any other one may
  write the HUD, so its glyphs and cells count.
- **Cost**, in a program none of whose covers may pass `hud: true`, nothing.
  Otherwise two bytes of RAM, `scene_rows`'s HUD blank and `scene page.Hud`, 32
  cells of kept text a HUD row (64 bytes), and a box over the HUD a frame more
  to open and to close a HUD row. A HUD in the name table adds no RAM: its part
  is `text_hud_row`, `scene_write_hud`, the publication's HUD rows and one test
  a changed cell in the feed. Over runner's stage1 under a HUD of one row, a
  box of 2 rows with `hud: true` and a `Text.Print` at the HUD's row builds 429
  bytes more of runtime routines than the same box without it, the text cells'
  copy of the HUD's (#4281) included.

### A band of rows written again

A band of rows is the job that writes a dialogue box's rows: it gives a band of
the scene's screen rows back over whatever was written on them, with the
display on and no frame lost (#3975, #3996), or writes them blank. It uses the
same `scene_row_stage` and `WriteRowLabel` routines as `scene_write`, one row
per vertical blank: the scene's own cells, the cells `Scene.Collect` took and
`Scene.SetTile` changed, and the cells the scene printed.

- **Under a camera that streams rows**, the band's row is one more row the
  camera stages and commits. The frame wait's stage (`camera_stage`), outside
  the vertical blank, finds the row from the camera's top row, fills its edge
  list and stages it through `scene_row_stage`, blank where it lies outside the
  scene, when the camera's own step left no row staged, and patches the cells
  the scene printed in that name-table row (`text_patch_row`); the commit
  (`camera_commit`) copies the staged row to the name table in the vertical
  blank, after the camera's own column. The band lies inside the screen's rows:
  nothing checks a row or a count past them.
- **Under a camera that streams only columns** (#3984), the name table's
  rows are the screen's, so the band's row is its own name-table row, and
  its scene row is that row less the row the scene's first shows at.
  `scene_row_stage` stages it from the left column cursor with `Z80FamilyRowLists`,
  blank above or below the scene's rows and in columns beside a narrow scene,
  then patches the scene's prints; the commit copies it after the column the
  camera brought in.
- **Over a scene no camera streams** (#3996: fixed boot scene or activated
  scenes), the name table's rows are the screen's. `scene_row_stage` copies the
  row's 32 tile bytes from the boot name table (blank outside its drawn rows)
  or the active scene's name table descriptor (blank before any scene is
  active), applies `Z80FamilyRowLists` over the fixed column span when the
  program collects or changes tiles, and patches the scene's prints.
  `WriteRowLabel` sets attribute bit 3 for the tiles that show the sprite
  palette, as every name-table write does: the sprite assets' tiles shown as
  background, or a scene's tiles in the sprite palette.
- **One row fits a vertical blank.** The stage holds one row, and the row's
  copy is a job of the vertical blank's budget (`MasterSystemVBlankBudget`), as
  a row the camera brings in: measured in a zone scrolled on both axes, its 64
  bytes take 1,627 cycles, lines 223 to 231, and the frame wait is over by line
  245, whatever the row holds: its collected and changed cells and the scene's
  prints are in the staged row before the vertical blank. A band of two rows
  takes two frames and a box of four rows four; the game's loop runs on every
  one of them. The queue's drain and the animated tiles' upload wait for a job,
  as on a frame that brings a row in.
- **The camera stands** until the stage has taken the band's last row:
  `Camera.Apply` takes no step, since a step would move the rows
  the band names. It steps again in the loop after the vertical blank that
  writes the last row.
- **A scene activation or a camera reset drops the band**: the scene written
  then is whole. While an activation is pending no row of the band is written.
- **What a band costs for each kind of scene.** Every kind uses 5 bytes of
  `scene_rows` RAM (five bytes; a sixth for a box) and copies one 64-byte row
  (~1,627 cycles) per vertical blank (`rows` frame waits):

  | Kind of scene | Extra RAM | Fixed-region routines |
  | --- | --- | --- |
  | Camera that streams rows | None (reuses the camera's 32-byte `camera_staged_row` and row lists) | Band dispatch in `camera_stage` / `camera_commit` and `scene_row_stage` |
  | Camera that streams only columns | 32-byte `camera_staged_row` and `Z80FamilyRowLists` when collecting or changing tiles | `camera_stage`, `scene_row_stage`, `WriteRowLabel`, and row-list routines when collecting or changing tiles |
  | Scene no camera streams (fixed / activated) | 32-byte `camera_staged_row` and `Z80FamilyRowLists` when collecting or changing tiles | `camera_stage`, `scene_row_stage` (boot or active name-table row reader), `WriteRowLabel`, a band commit in the frame wait, and row-list routines when collecting or changing tiles |

  A program that never covers, never places a held camera, and never restarts a
  camera pays none of it and keeps its ROM byte for byte.

## Collision

`Scene.AabbTiles`, `Scene.AabbHitTop`, `Camera.AabbOverlaps` and `Camera.AabbHitTop`
query the `Scene.Flags`
of a `Scene.Map` scene (`MasterSystemCollision`). A query sets where its box
starts in the `collision` block and calls the fixed-region query routine of its
kind with its box's size and flags. The routine reads the tiles the points of the
shared `SdkAabbProbePlan` fall in, each once, row by row, top to bottom and left
to right; the first tile with one of the asked flags answers. Tile
queries answer `true` or `false` (the transitional `Camera.AabbTiles` form
answers `1` or `0`); scene and camera hit tops answer the world pixel top
of the matching tile row as a word, or `-1`. A query whose box is empty
or whose scene has none of its flags compiles to its no-hit answer.
`Scene.TileKindAt` reads one tile as a one-pixel scene query over the kind bits,
through a routine of its own (`collision_probe_kind`) that answers the bits it
found, which the shared read (`touch_cell`) shifts down to the game-defined
kind; a scene whose tiles carry kinds keeps its flag rows even when no tile has
a collision flag. The walk of `Scene.TouchTiles` asks which rows of its box
hold a tile with a kind through a third form of that routine
(`collision_probe_kind_rows`), which takes the box as counts of tiles, reads
each of its first eight rows up to its first tile with a kind and answers one
bit a row, and the first column of those tiles (#4773); a
walk over 16 tiles without a kind costs about 3,700 T-states.

`Scene.Collect` (see the [Portable2D reference](Portable2DSdk.md#collectibles))
probes its box through `collision_probe_kind` and finds a collectible from the
column and the origin the probe leaves. A taken collectible's cells the name
table holds, the columns from the left camera cursor to the right one, or every
column from the left one at the scene's right end, where the right cursor has
wrapped to the scene's first columns, join a queue of 8 writes that the frame
wait writes in the VBlank, after the queued `Tilemap.Set` writes, or under a
camera after the camera's commit as the VBlank's budget allows. A camera step
that brings a column or a row into view and a restart write name-table places
again, each cell's current tile included, so each first drops the queued writes
of the places it writes (#3389; a held camera's place finds the queue drained
by the frame before it): which place shows a
cell is answered once, from the camera's position, when a write is queued, and
the drain writes every write it finds. Under a camera that streams
columns, in a program that collects or changes tiles, the column a camera step
brings into view is staged (#4715): the step
(`camera_apply`, outside the VBlank) reads its tiles into the 28-byte staged
column in RAM (`camera_staged_column`, at the start of a page), one byte for each name-table row
(`camera_stage_column`), and the column takes the shared Z80-family edge list
(ADR 0016 D3.2), whose fill writes the replacement tiles of the column's
collected cells and the tiles of its changed ones into the staged column; a
write to that column goes there too instead of the queue, until the frame wait.
The camera's commit only copies the staged column to the name table
(`camera_write_column`), whatever cells it holds. The list keeps its header
alone, the column it names: 11 bytes of RAM in Portable2D's `column_list`
block with the scratch of its routines. A column past a scene narrower than the screen is staged as blank
tiles. Staging costs a step that crosses a column about 90 T-states a row
outside the VBlank, about 2,500 for a full column, so a program that neither
collects nor changes tiles stages none: its commit writes the column from the
scene, as before. A scene with collectibles that repeats
vertically fails with a diagnostic. The capacity report shows the bits as its
`collectibles` resource.

A scene of any height, under a camera that also scrolls
vertically, keeps its collected cells when a row or a column streams in. A
column is staged when the step takes it, as above. A row is staged
before the frame wait (`camera_stage`, outside the VBlank): the 32 tiles
of the row the step brought into view are read into the 32-byte staged row in
RAM, the camera queues its list when the step brings the row into view, and the
list's collected and changed cells (a `Scene.Collect` or `Scene.SetTile` for a
cell of that row joins the list until the row is staged) are patched into the
staged row. The VBlank only copies the staged row to the name table, 32 tiles
whatever the list holds, so a row's cost no longer depends on it. A row holds up
to 32 tiles, a whole row of collected and changed cells, because its list holds a
name-table address once (Portable2D's `collectible_rows` block): no
limit on the cells of a row, and nothing to check at build or run time. A column
holds a tile for each of its rows, so it has no limit either. The tests load a
diagonal pan that commits a column with 4
coins and 3 changed cells and a row beside 64 sprites and a full queue of 8
writes: every write lands before the picture. The row lists take 120 bytes of RAM in Portable2D's `collectible_rows`
block, the staged row 32 more (`camera_staged_row`) and the staged column 28 (`camera_staged_column`). Rows
above a scene or past its last show the blank tile and take no list, on a step
and on a restart alike. Every camera that streams rows stages its rows,
collecting or not, for one row path.

`Scene.SetTile` (see the [Portable2D reference](Portable2DSdk.md#changing-tiles))
keeps its 25 changes in Portable2D's `tile_changes` block and redraws a changed cell's tiles through
`Scene.Collect`'s queue; under a camera that streams columns, the queued
column's fill writes its changed cells into the staged column after its
collected ones, and a change to that column goes there too, the last one
standing when a cell changes twice. A frame whose queue stays full, because
the VBlank's budget left its drain for later, refuses the changes that do not
fit it. One authored column holds any number of the 25 changes, under a
streaming camera or without one (#4715). A change that would put
more than the queue's 8 writes in a frame answers `false` too. The tests load
a busy column into one VBlank on both profiles: a full-height column with
four collected 16x16 coins and three changed 16x16 cells beside 64 hardware
sprites, an animated tile due that frame, a full queue of eight writes, or
both; every write lands before the picture. Each box query of such a program tests the change count first, about
30 T-states, and while a change is kept tests the rows the changes cover, under
150 T-states more (#3933); only a box whose rows hold a change looks for one
under it, about 900 T-states, then answers a box over a change from its parts (#4127): each authored
row it covers, cut by that row's changes, its runs of columns through the world query routine
`collision_probe`, which the program keeps for it, and each changed cell from its tile, about 4,100 T-states
more for a 16x16 box over one changed cell, and the walk of `Scene.TouchTiles` reads such a box's rows so, the
runs through `collision_probe` asking for the kind bits; `Scene.TileKindAt` and `Scene.Collect`'s probes read a changed cell as its
tile. A scene that repeats vertically fails
with a diagnostic. The capacity report's `tile-changes` resource counts the
tiles the program names.

- Scene queries take world pixel words and find nothing outside the scene.
- Camera queries take a screen X and a world Y. The box starts at
  the camera's X plus the screen X, a world pixel, and finds nothing outside the
  scene, as a scene query does (#3330, #3900). Over a scene that declares
  `Scene.RepeatHorizontally` (#4016) the camera repeats the scene
  every `width` columns, so their column counts from the camera's own left
  column cursor and wraps, which stays right however far the camera X went,
  below zero included. A world Y outside the scene finds nothing.
- Over a scene declared with `Scene.RepeatVertically()`, camera queries take the signed tile rows from the camera's top tile to the pixel and
  add the camera's top source row, reduced modulo the height by a mask or the
  same long division: rows match the screen wherever the camera went.

The routine finds the box's first tile column and how many columns it covers
once, then its first row and how many rows, so a tile costs one read and test of
about 37 cycles and a row about 125 more. A pixel becomes a tile with three
shifts; a wrap is a binary long division by the scene's width or height, so a
query takes the same time wherever the camera is. A camera query's first column
is the wrapped column left of the camera plus at most 32, so its division needs
only the steps that range takes: one in a scene at least 32 tiles wide. Scene
queries clamp the columns and rows to the scene. The flags are stored as rows of
scene columns after a table of row pointers, only when a query can hit; where
the scenes repeat horizontally each row
repeats its first columns as far as the widest camera query's box can reach past
its end (`(box width + 6) / 8` columns), so a camera query reads its columns on from
the first without wrapping each. In a banked program they may live in a data
bank, which the routine maps while it reads them, and past one bank the rows
split across banks like the scene's columns, each row mapping its bank from its
table entry. Boxes are at most 256 pixels wide and tall. Every
query needs a `Scene.Map` scene. A scene hit top stored in a byte fails with a diagnostic when
the scene is taller than 32 rows, since its tops would not fit.

Shots kept by the game in an `ActorSlots` pool draw through its banded draw
like any other actor. `shots-simple` and `shots-bouncy` are the evidence: the
two-slot pool drops a press while full, reuses its slots, shows each accepted
shot within two frames, and the bouncing shots turn on the visible floor, which
`Scene.AabbTiles` finds under them. `runner-projectile` adds input-driven
throws from two call sites and a pool of muzzle flashes to the same evidence.
The three run their functional scenarios in the acceptance tests Game Boy and
NES share (`MasterSystemActorProjectileFunctionalAcceptanceTests`), which compare
the SAT uploaded at each VBlank with the sprites the published draw placed.

`platformer-landing` and `oneway-platform` are the platformer evidence
(`MasterSystemPlatformerSampleTests`): the player walks into the wall with the
camera crossing X 256, jumps and lands, passes up through a one-way
platform, lands on it and walks off it, and falls through the authored hole into
a single gameplay reset, with the screen showing the scene and the player's art
on every frame.

## Audio

`Music.Asset` and `Sfx.Asset` play SN76489 VGM or VGZ logs; a `.sms.vgm` or
`.sms.vgz` variant wins, and a `retrosharp.music.v1` envelope names its `sms`
platform variant. The shared `VgmImporter` reads PSG writes (command `0x50`) in
order and ignores Game Gear stereo panning (`0x4F`); logs for a dual PSG or the
T6W28, or for an SN76489 whose noise feedback or shift register differs from
the Sega VDP's (`$0009`, 16 bits), fail with a diagnostic.

Without an SN76489 log, the asset's NES 2A03 log, then its Game Boy DMG log, is
converted to the PSG on the fly when the program is compiled by `SoulConverter`
through the shared `VgmImporter.Load` path (ADR 0006):
- the source chip is replayed with its envelopes, length counters, sweeps and
  frame counter mode (NR50 scales Game Boy volumes);
- its channels map one to one onto the three tones and the noise;
- frequencies become PSG periods (notes under 109 Hz rise by octaves) and
  volumes become 2 dB attenuations.

DPCM, duty cycles other than 50%, the triangle and wave channel waveforms,
noise pitch beyond the PSG's three rates and stereo panning are dropped or
approximated, and each loss is a compile warning that the CLI prints. Only
channels that sound are written. A log with nothing the PSG can play gives way to the next one.

`MasterSystemPsgTraceCompiler` replays each log through a model of the eight
PSG registers (three tones, three volumes, the noise control and its volume)
and keeps, per frame, only the registers that frame changed, in canonical form:
a tone as its latch and data bytes, a volume or the noise control as one latch
byte. Every noise control write is kept, since it restarts the noise generator.
The result is a list of events, each `[byte count][PSG bytes][frames until the
next event]`; waits over 255 frames continue through empty events.
`Portable2DMasterSystemAudio` (Portable2D's Master System assembly) lays them out as a stream ended by `$FF`; a stream larger
than a bank splits between events into parts on consecutive data banks, each
part but the last ending with `$FE`, which the player follows to the start of
the next bank. Music starts on a silent PSG and always loops, from the VGM loop point
or its start, and writes every register again at its loop frame. A sound
effect owns the channels its log writes, plus channel 2 when its noise is
clocked by tone 2 (noise rate 3); it starts at its first write, and that first
event writes every register of its channels, so an effect that only sets a
volume starts its tone at 0. Streams live in the fixed region, or in data
banks once the program is banked (see banking above).

`Portable2DMasterSystemAudio` is the player. `Audio.Init()` stops music and effect and
silences the PSG; boot also does this when the program uses audio.
`Audio.Update()` advances the music and then the effect by one frame, writing
the due event's bytes to port `$7F`. The music keeps a shadow of the PSG
registers it last wrote. While an effect owns a channel, the music still
advances and updates its shadow but does not write that channel; when the
effect ends, `Sfx.Stop()` runs, or a new effect no longer uses the channel, the
channel gets the music's shadow back (silence when no music plays).
`Music.Play` starts a stream on its first event and `Music.Stop` ends it, both
writing silence to the channels no effect owns.

`audio-sfx-priority`, `managed-audio` and `music-switch` build for `sms` and
pass their functional scenarios (`MasterSystemAudioSampleTests`): every frame
is served, the PSG keeps changing within each song's longest note, every data
byte follows a tone latch and a frame writes at most 33 bytes, an effect's end
gives its channels back to the music, and the effects and song switches happen
as the inputs ask.

Functional acceptance observes the player without a runtime counter, so it
costs no RAM or cycles: `Audio.Update()` reads the music flag (`audio.MusicActive`) exactly
once per call, and only boot's RAM clear reads it otherwise (one read, inside the
warm-up), `Music.Play`/`Music.Stop` write it nonzero and zero, and an
effect's start and end write its channel mask (`audio.SfxMask`) nonzero and zero.
`MasterSystemFunctionalRomMachine` counts those reads and writes, with the PSG
writes, as audio service and progress (`FunctionalRomAcceptance.md`); a change
to these accesses changes that evidence.

## Input

`Input` is Portable2D source over the target's `pad_read` (`MasterSystemInput`),
which reads the two-button pad of player 1: port `$DC`, inverted (the pad is
active low), its bits moved into the portable order, Start from the Pause count
(or port `$00` on the Game Gear).

| Portable button | Master System |
| --- | --- |
| `Up`, `Down`, `Left`, `Right` | D-pad |
| `A` | Button 2 |
| `B` | Button 1 |
| `Start` | Pause |
| `Select` | None: it reads as never held, with a warning (ADR 0008) |

A and B follow their places on the pad, as on the NES. Pause is not readable:
it raises an NMI. A poll that finds new presses since the previous poll reports
`Start` held for that poll only. So `HoldTicks(Start)` never exceeds 1, several
presses between two polls count as one, and presses on consecutive polls read as
one longer hold; at human press rates each press shows up once. After boot only
the NMI writes the count and only the poll writes the count it consumed, so no
press is lost between the two. The `input-response` sample answers its functional scenario with the same
counters as on Game Boy and NES.

The pad has no Select. `pad_read` never holds it, so every read of
`Button.Select` (`IsDown`, `WasPressed`, `WasReleased`, `HoldTicks`) answers 0,
and Portable2D's analyzer warns (RS2001) at each call that passes a constant
Select to a read, directly or through a helper's parameter, that what the read
triggers cannot happen on this target (ADR 0008):
the target gives the buttons its pad has as the constant `__rs_pad_buttons`. `managed-audio`, whose Select restarts the music, builds this
way.

## Array Element Access

The optimizing path evaluates the index once and keeps the selected value
through calls. It uses HL for the address and can recompute it from the saved
index before a store. DE is preserved when a live operand needs it. The
address reuse and cost figures below describe functions still using direct
emission during #211.

This applies to the Master System and the Game Gear alike. The Z80-family core
computes the address of an element selected at run time as on Game Boy: it
adds the index scaled by the element size to the array's base in HL. For byte
elements, `LD A,(nn)`, `LD HL,nn`, `LD E,A`, `LD D,0` and `ADD HL,DE` cost 45
T-states and 10 bytes. Two-byte elements take a second `ADD HL,DE` (11 T-states
and 1 byte) to keep all nine bits of the offset. Larger elements multiply the
index in A first with `LD B,A` and one `ADD A,A` or `ADD A,B` per step, 4 T-states
and a byte each (24 T-states and 6 bytes for a 14-byte element).

On the Z80 the core then follows which element address HL holds (#1166). An
access through the same index and element size, to any field of the element or
to the same field of another array, moves HL there instead of computing it
again:

| Distance from the byte HL holds | Code | Cost |
| --- | --- | --- |
| 0 | nothing | 0 |
| 1 to 3 bytes | `INC HL` or `DEC HL` per byte | 6 T-states and 1 byte each |
| further | `LD DE,d; ADD HL,DE` | 21 T-states, 4 bytes |

This is cheaper than computing the address in every case, so no access costs
more than before, in T-states or bytes. An access HL does not hold is emitted
exactly as before. The Game Boy follows the address the same way since #1272
(`GameBoyTarget.md`, Array Element Access).

Where paths meet, after an `if`, a `||` or an `&&`, HL keeps the address only
if every path left it on the same byte. Since #1284 a path that left it on
another field of the same element, at most three bytes away, moves HL with
`INC HL` or `DEC HL` (6 T-states and a byte each, flags untouched) before it
jumps or falls into the meeting point, and a condition that leaves for code in
another bank keeps HL, since the transfer restores it. On `frost-arena` this
saved about 700 T-states of game code per step.

Since #1374 the address survives more of a body that touches many fields:

- A right side that needs HL runs between `PUSH HL` and `POP HL`, and the
  address HL held at the push holds again after the pop, unless something in
  between may have written the index: a store to it, a call, bytes the core does
  not follow, or a store through an HL it does not follow.
- The return label of an inline call that no `return` jumps to keeps what the
  code falling into it holds.
- A `while` head keeps the address HL holds on entry when its condition reads
  through it. Each jump back then holds it again: as it is, by a move from
  another field of the element, or by computing it where the head would have.
  When the condition does not read through it, the head assumes nothing, as
  before, so a loop never pays for an address it does not use.
- A byte variable or field combined into a 16-bit element or field, such as
  `x += velocityX` with an `i8` speed, is widened in B and C rather than through
  the word scratch, and every sign extension of an `i8` to a word is
  `ADD A,A; SBC A,A`, 8 T-states and 2 bytes, instead of a test and two jumps.
- A word sum or difference of constants, fixed storage and a runtime-indexed
  element or field (`x - 32`, `a + b - c`, `walkers[i].y + 16`) is evaluated in
  DE through A, with the carry kept across the two bytes, and is the operand of
  a comparison or of an add or subtract without the word scratch (#1476).

Stepping `frost-arena`'s two shots in a loop instead of naming each slot cost
about 612 T-states more per step, and costs about 360 more since; a shot body
like it costs about 222 T-states more per shot in a loop than with a named slot,
down from 585 (`LoopedElementFieldCostTests`). What remains is computing the
element's address once per pass, the loop's own counting, reads through HL
where a named slot reads a fixed address, and computing the address again after
a call.

A method called on an element selects it once per call
(`RetroSharp.Language.md`), so the address HL holds carries through the body's
accesses. A 16-bit element or field read as a word operand goes from HL into DE
(`LD E,(HL)`, `INC HL`, `LD D,(HL)`, 20 T-states) instead of through the word
scratch, and two bytes of fixed storage compared are loaded right
first, so neither waits on the stack. Since #1277 an SDK argument read from an
element field follows HL as well, a word comparison between an element and a
computed operand computes the other operand first and reads the element into
DE without the stack, and each byte of a word comparison loads its right byte
into B before the left one into A.

Since #1285 the core leaves out a load of what A already holds, when no label
lies between them: `LD A,(nn)` right after `LD (nn),A` to the same work RAM
address, as a `for` loop's step and the test after it do, and `LD A,n` when the
previous instruction loaded the same constant or stored A after loading it, as
consecutive stores of one value do. Work RAM reads back what was stored, unlike
a hardware register, and `LD` changes no flag, so only the time and the bytes
change: 13 T-states and 3 bytes, or 7 T-states and 2 bytes, each time. On
`frost-arena` this saved about 1,000 T-states per step.

HL keeps the address only while the code the builder emits leaves HL alone.
Each builder helper declares whether it does; bytes it does not know count as
writing HL. The address is forgotten after:

- a store to the index, and any call;
- code that writes HL, such as another element's address, a 16-bit operation
  or the code of an SDK operation;
- a loop head, and a join of paths that do not all hold the same address.

An index that is itself an array element is never followed, because a store
into that array could change it unseen. The frame and pause interrupt handlers
save only AF and leave HL alone.

The frozen `frost-arena` benchmark (`benchmarks/`, run by `FrozenBenchmarkTests`)
holds the CPU work of a game step, from the frame interrupt that ends the frame
wait to the next wait, to its baseline on the Master System and the Game Gear.
When this reuse landed, a scripted scenario of 150 steps measured a mean of
about 62,700 T-states and a heaviest step of about 76,900 on the Master System,
against 67,400 and 81,900 before; on the Game Gear 65,400 and 77,400, against
70,100 and 82,300.

## Games

The frozen `benchmarks/runner` builds with `RetroSharp.Kinematics` declaring `sms`. It draws the
`.nes.png` art (ADR 0010) and plays its music and effects through the PSG
(ADR 0006). The benchmark and gameplay perception tests check that
the camera follows Pilot and that video writes stay outside the active display.
`MasterSystemRunnerTests` check that its animated tiles refresh from their
authored frames whatever the animation state holds at power-on.
`MasterSystemRunnerScenarioTests` play the same frozen copy
`benchmarks/runner` through the functional scenario
(`runner-joint-load.sms.json`), which also checks Pilot's and the crawlers'
exact art on every frame.
The game's frame loop ends around line 60 of the next picture on light frames and
as late as line 177 when Pilot runs and jumps while the camera streams, so these
tests observe each frame at line 200, once the loop is back waiting for the next
frame.

The frozen benchmark and gameplay perception tests play `benchmarks/runner-lift`, which rides, lifts, carries and
throws a crawler, and `MasterSystemTileAnimationTests` upload Part2's animated
tiles one per frame from a data bank. Its effects play from the logs that
sound on the PSG: the pull effect's NES trace is silent there, so it plays from
its Game Boy trace. Walking right, every other loop ends as late as line 216,
close to the frame interrupt; no frame is dropped, but the margin is thin. The game chooses its follow window by the viewport height:
outside NES's 240 lines it takes the Game Boy one, so on the 256-pixel-wide
screen Pilot follows from the left part of it.

`games/push-box` builds for the target from the same source (tracked as
`bin/push-box.sms`); its board origin and camera follow from `Viewport` and the
board size, so the 12x10 board sits centered at tile 4,2 with a fixed camera,
and only its stage-art cell offsets and the empty NES backdrop setup keep
`[target("sms")]` functions. It draws `hero.png` and `stage.png`, which have no
`.sms` variant (ADR 0010). The board's runtime `Tilemap.Set` writes name the
stage art's tiles from 6, which show as background in the sprite palette
(ADR 0012), and its theme, step effect and clear fanfare play from their NES
traces.

On the Game Gear (`bin/push-box.gg`), the same `Viewport` constants give the
Game Boy layout: the board starts at tile 0,0 and `Tilemap.SetScroll(x, y)`,
called only where the board overflows the screen,
moves the 160x144 window over its 32x16-pixel overflow as the hero walks, with
the Master System's tile numbering. `Tilemap.SetScroll` lowers over the
`vblank_scroll_set` hardware intrinsic, as on Game Boy: the next frame wait
writes the scroll it set, with the window's offset on the Game Gear, together
with the sprites the loop drew, so the hero and the boxes stay on their cells
while the window pans. The same tests play it there, the camera and the window
included.

The frozen `benchmarks/frost-arena` project builds for the target. Its art exceeds the 192-tile sprite pattern table with
its flipped draws' mirrored copies, so `SpriteTilePlan` promotes `HeroSprite`
(1 instance, 16 buffer tiles) and `EnemySprite` (2 instances, 48 buffer tiles)
to double-buffered VBlank paging (`Portable2DMasterSystemPagedSprites`, #4587) while
keeping `SnowballSprite`, `SnowShotSprite`, and `StatusSprite` static resident
in VRAM at zero VBlank upload cost, and its theme plays from its NES
trace. `MasterSystemFrostArenaTests` exercise it idle, walking, jumping and shooting: every displayed
frame shows the stage under the applied camera, the camera moves a few pixels at
most, the music is served on every game step, and every video write stays
outside the active display. On the Master System the game steps on every frame,
as on the other targets (#1162): a step that ran past a frame interrupt would
show as two interrupts with no frame wait between them, and the tests allow
none. The benchmark script holds the mean and heaviest work to the recorded
baseline on both models. Game Gear gameplay tests separately allow two
frames per step.

## What the build publishes about the screen

For a tool that places an emulator's frame in the scene, such as the AI host's `look`
([AIMcpServer.md](AIMcpServer.md#the-consoles-frame)), the build publishes where its runtime keeps
what the frame does not say (`Portable2DMasterSystemExtension.PublishStorage`),
on the Master System and the Game Gear, which an SDK plugin writes into its
sidecar (the AI plugin, as the manifest's `screen`). It adds nothing to the
ROM.

- `Screen.Camera`: `x` and `y`, the scene's pixel the screen's top-left pixel shows, the camera's
  words (constants 0 in a program whose camera never leaves the origin), and, in a program whose
  camera scrolls on the Master System, the constant `hiddenLeft`, the 8 columns the VDP blanks at the
  screen's left, which an emulator may leave out of its frame. The Game Gear blanks none.
- `Screen.PageBand`, in a program that covers its scene (`Scene.Cover`): `shown`, not zero while the
  name table holds a page's rows in place of the scene's (1 a page, 3 a page left to blank for its
  next use) or the rows of a band are being written, with the page's or with the scene's again (2),
  and, in a program whose page shows over a band of rows, `row`, the first screen row of those rows
  (0 for the whole screen). `row` is set on the frame a band starts to be written, to the first row
  that write may touch, and cleared when the scene's rows are all back, so above `row` the name
  table holds the scene's rows at every frame.

## Runtime ABI

`MasterSystemRuntimeAbiProjection` writes the cross-target runtime ABI sidecar
(contract `retrosharp.sms.runtime-abi`, version 1) with the same property order
as the Game Boy and NES projections: ranges, named addresses, the RAM mirror
alias, constants, user variables, an ABI fingerprint over the layout and user
variables, and the SHA-256 of the exact ROM. Address aliases and runtime regions
are present and empty. User variables must lie inside the user-local range.
The CLI writes debugger symbol files for Master System and Game Gear via
`--symbols-out` (`MasterSystemSymbolFileProjection`, matching the `AAAA name`
and `BB:AAAA name` format consumed by `sms_debug`'s `load_symbols` /
`read_symbol`; where `Main` and each copy of a function begin, `Name()`,
`Name()~2`... as `README.md` says, with the bank slot 2 must hold for code in a
bank), and still
rejects `--runtime-abi-out` for `--target sms` and `--target gg`.
`--build-report-out` is accepted; its report carries the ROM size and SHA-256,
every code label of the program with the bank slot 2 must hold for it (none in
the fixed region), the owner of every run of code (`Main`, or a routine entered from outside (a call, or a jump the
compiler makes into a helper; the interrupt and pause handlers at 0x38 and 0x66 belong to the runtime), named by its label, or by the prefix a generated label was made from, so
two routines made from one prefix share a name; a label only a branch reaches, and a data table, open
none: the target inlines user functions into their callers), which `tools/perf/frame_budget.py` profiles with, and the
runtime multiply, divide and shift loops of each function priced in T-states
(`RetroSharp.Language.md` §5), the locals the compiler declares
(`compilerStorage`), what each function emitted costs, its copies and
their bytes (`functions`), and each code-bank cut's banks, address, function, crossing jump counts and unused padding (`bankCuts`), until the backend reports its segments and frame
cost.

## Testing

`MasterSystemTestMachine` in `RetroSharp.MasterSystem.Testing` runs ROMs
headlessly for target tests and functional acceptance; see
`FunctionalRomAcceptance.md`. The emulator numbers lines from the top border
(27 border lines, then the 192 active lines, the frame interrupt at line 220)
and counts frames at line 0, inside the vertical blank; the test machine ends
each frame at the first active line instead, so an observation sees the VBlank
work of the frame done. The loop runs on into the picture, so the game tests and
the actor and platformer sample tests observe each frame at a quiet line near
the bottom of the picture (line 200, `MasterSystemManagedGame.QuietLine`), where
the loop has gone back to wait: what they read does not depend on how far the
loop has run, and a loop still running there is a few lines from missing a
frame. `IsActiveDisplayLine` classifies the line of a VRAM
write. `MasterSystemCompileResult` carries the program's user variables
internally, so runtime oracles in the tests read state by name. Descriptor,
layout, ABI, and capability diagnostic tests live in
`RetroSharp.MasterSystem.Tests`, together with `MasterSystemRomCompilerTests`,
which run compiled programs on the test machine.
