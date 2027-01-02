# Game Boy Target

Status: experimental, current target contract.

The Game Boy backend compiles the supported RetroSharp language and portable
SDK directly to a DMG cartridge. Programs use a 32 KiB ROM-only image when they
fit and transparently select MBC1 when code, read-only data, scenes, or music
need banking. Source does not select banks or cartridge profiles.

The shared language and SDK surfaces live in `RetroSharp.Language.md` and
`Portable2DSdk.md`. This document contains only Game Boy capabilities and
target-visible differences. Banking internals are owned by
`GameBoyBankingRoadmap.md`; packed scenes are specified by
`WorldPackFormatV1.md`.

## Capabilities

| Capability | Current value |
| --- | --- |
| Target id | `gb` |
| Screen | 160x144 px; 20x18 visible 8x8 cells |
| Background buffer | 32x32 hardware cells |
| Camera | Word X/Y positions, fine scroll on both axes; a call walks up to 16 px per axis (8 px for a packed scene's camera), and an unpacked camera commits as many queued edges per VBlank as provably fit (two full-height columns of a map in the fixed bank, up to two rows) |
| Runtime background writes | Up to 21 tiles for one admitted edge; packed diagonal work is staged across frames |
| Sprites | 40 total, 10 per scanline; 8x8 and 8x16 hardware modes |
| Palettes | One logical background slot and two logical sprite slots |
| Colors | Four gray levels per palette, 2bpp tiles; a sprite asset may span two palette slots |
| Sprite transforms | Horizontal and vertical |
| Collision | Scene flags/AABB plus camera-relative AABB/hit-top queries |
| HUD | `Hud.Print` in the window layer, under any camera (see [HUD](#hud)) |
| BGM | VGM/VGZ DMG logs, or `.nes`/`.sms`/unsuffixed logs converted on the fly by `SoulConverter` (ADR 0006) |
| SFX | VGM/VGZ one-shot traces (native DMG or converted from `.nes`/`.sms` by `SoulConverter`); over BGM an effect owns the channels it starts |
| Cartridge | ROM-only when possible; transparent MBC1 up to 512 KiB; MBC1 with 8 KiB of battery-backed RAM for a program that saves (see [Battery RAM](#battery-ram)) |

A line shows the first 10 sprites in OAM order whose rows cover it. X does not
choose them, so a sprite at X 0 or past the right edge counts too; X only
decides which of the chosen sprites is in front where they overlap, the smaller
X first and then the earlier in OAM. The target builds DMG ROMs, which a Game
Boy Color runs in its DMG mode with the same rule. The draws take the OAM's
entries in the order they run in each frame (see Portable SDK Projection).
`ActorSlots.Draw` rotates its
slots through its passes, so a full line drops a different actor on each frame
(Portable2D, "Sprites on a full line").

Background and sprite patterns are separate target-private working sets when a
single 256-index layout would overflow. The backend chooses VRAM regions and ROM
banks; gameplay source sees only logical assets.

VRAM holds only the tiles a program declares (#1398). Tile 0 is the blank tile
that every cleared cell shows, and a scene's generated background patterns
follow it from tile 1. Sprite asset art starts at tile 6, the number NES and the
Master System give it (ADR 0012), so a program without a scene draws sprite art
as background by the same numbers on every target; tiles 1-5 then stay blank.
After a scene whose patterns reach tile 6, sprite art starts on the next even
tile. Once sprites and background pass 256 tiles together they split (see
"The tiles of each scene") and sprite art ends at tile 128, or starts at tile 0
when it takes more. Unlike NES and the Master System, the Game Boy has no
built-in tiles 1-5 for Portable2D programs: a program that draws its own background art declares it,
for example as a sprite asset (`samples/static-drawing`). Exception (#4823): a
program that calls the `sprite_entry_set` hardware intrinsic and has no
generated background tiles receives the shared built-in tiles 1-5
(`BuiltinTilePatterns`) at `$8010-$805F` so a source library without asset
declarations draws visible sprites; in those programs tiles 1-5 are also
non-blank if referenced on the background map.

## Read-Only Data Planning

After target preparation, the backend freezes one target-private read-only data
plan before ROM layout. The plan owns each logical label, canonical content
identity, byte slice, startup or authored-activation transfer, and final
physical range. ROM-only labels and MBC1 placements, emitted bytes, transfer
lengths and sources, and build-report capacity entries all consume that plan.

The current planner preserves blob order and, for banked read-only data only,
may resolve an exact byte match or strict in-bank byte subrange to one physical
ROM blob. Logical labels, owners, transfer schedules, and reader addresses stay
distinct; reporting charges the physical blob once. The compiler requires valid
non-empty slices, supported alignment, identical target/transfer/cost semantics,
and a byte-for-byte proof after hash indexing. Zero-length or invalid slices,
hash collisions, non-contained overlap, incompatible semantics, unresolved
placement, unsupported alignment, and any cross-bank range remain deterministic
distinct blobs. ROM-only inline aliases retain their established compatibility
behavior. For split video regions it keeps two consecutive immutable ROM
entries, without the gap between them in video memory: the sprite tiles with the
background's tiles from 128 on, copied from the first sprite tile at `$8000` on,
and the background's tiles below 128, copied to `$9000`. It does not repack, compress, or change target policy. Planning exists only in the host compiler: it adds no
cartridge RAM, runtime identity, dispatch, lifecycle, per-frame work, or hidden
transfer.

For declared-world activation tilemaps, a stricter placement rule applies before
the generic banked-data path. Only resolved primary full 32x32 entries with one
matching activation transfer may form a contiguous next-fit MBC1 run. The run
starts on a fresh bank, retains frozen plan/runtime-id order, and rolls only on
the 16 KiB window boundary. All other scene tilemaps remain exclusively placed.
Activation continues to select the entry's recorded bank and restore the prior
visible/program bank state; the packing adds no steady-state work.

## Frame And CPU-Work Policy

A raw `vblank_wait` waits for a fresh blank and publishes the enabled hardware
queues, even without any library. After each layout chooses its transfers,
the Game Boy extension supplies the scroll and map publication, pending edge
commits, changed cells and packed step observation through `PrepareFrame` and
the map and transfer hooks. The target publishes OAM when a library declares
`UsesSpriteTable` or source writes raw entries. The report charges the same
640 T-cycles of DMA on either path when the program waits.
The same plan serves RAM planning, emission and the CPU-work report.
`GameBoyFramePlan` prices the hardware transfers and projects the library's
work into the physical windows. The build report exposes incomplete bounded
`frame` and `video-safe` windows without pretending to price arbitrary user
loops or publishing a source-level cycle API. Current contributor names and
budget algebra live in `GeneratedCodeCpuWorkContract.md`.

Gameplay acceptance remains perceptual and safety-based. Exact ROM bytes,
cycle totals, and historical cadence measurements are diagnostics kept under
`docs/history/`, not target support criteria.

## Array Element Access

Game Boy shares the [Z80-family array lowering](MasterSystemTarget.md#array-element-access).
For `array[i] += Next()`, it preserves both the index and the old element
value across the call, including a call to another bank. The store uses
the captured index even if `Next` changed `i`.

On Game Boy the address calculation for a byte element takes 48 T-cycles
and 10 bytes when the index must first be loaded from a fixed work RAM
address. A second `ADD HL,DE` for word elements costs 8 T-cycles and one
byte. The totals change when the index is already in a register or the
calculation has to preserve a live value in DE.

## Runtime Memory Map

`GameBoyRuntimeMemoryLayout` declares the target-owned hardware and compiler
ranges; library-owned lowering families (such as Portable2D's camera,
WorldPack, world activation, collectibles, tile changes, collision, text
cells, sprites, and audio) reserve their WRAM and HRAM blocks on demand through
`IZ80FamilyRamAllocator` (#4863), so a program that does not use a family pays
zero bytes for it. User RAM spans two WRAM regions: `UserLocals`
(`$C000-$C0DF`, 224 bytes) for whole-program game scalars, shared-body
parameter slots, and scoped/inlined temporaries, and the dynamic WRAM pool
(`$C337-$DEFF`, up to 7,113 bytes before the stack, #1434), from which
library WRAM blocks reserve first and the remainder serves `UserStorage`
(whole-program arrays, `ActorSlots` pools, source-declared library state, and
spilled scalars). High RAM (`$FF80-$FFFE`, never `$FFFF`, the interrupt-enable
register) holds target-owned hardware/banking/effect scratch at the
bottom (`$FF80-$FF93`, including the OAM DMA routine at `$FF80-$FF89`, word
scratch, bank shadow and far-call scratch), and the
dynamic HRAM pool (`$FF94-$FFFE`, up to 107 bytes), from
which library HRAM blocks reserve first and the remainder serves
`UserFastLocals` (#4505): a scoped local, which the generated code reuses most
(an inlined call's temporaries, a function's locals), takes the lowest free
span there that fits and `UserLocals` otherwise, under the same liveness rules;
Main can reserve fixed expression slots in the fast range before any calls.
Those bytes stay occupied throughout the program. Main's own variables and
pinned storage stay in work RAM, where a debugger and the
AI host read them by name. Every library-reserved block is reported under the
reserving library in the capacity report (`libraryRam`), the build report
(`libraryRam`), `.sym`, and `.runtime-abi.json`. The stack sits at the top of
work RAM: SP starts at `$E000` and the 256 bytes `$DF00-$DFFF` are reserved for
it (#1478). The sprites' RAM is Portable2D's (#4908): a program that draws
reserves the `sprite_table` and `sprite_draw` HRAM blocks and, before any
other family's block, the `sprite_passes` WRAM block, at `$C340`: 296 bytes,
of which the 216 between its marks and its entries hold nothing, so such a
program's pool goes on from `$C468`, 128 bytes later than while the target
held these tables (#4913 shrinks the block). One with paged sprite assets
reserves the `paged_sprites` WRAM block (8 bytes per instance the tile plan
double-buffers, at most 6, plus the 8-byte VBlank upload cursor, #4586), and one whose `Flash` or `Glow` shows in
the free palette the `sprite_effect` HRAM block. A load or store of A at an
absolute address of `$FF00` or above is emitted as `LDH`, 12 cycles and 2 bytes
against 16 cycles and 3 bytes for the same access to work RAM; the emitter picks
it from the address alone, so a range moves between work RAM and high RAM by
changing its start. Accesses through HL and 16-bit loads or stores keep their
usual forms. A DMG's RAM holds whatever it powers on with, so boot first zeroes
work RAM from `$C000` through the page that holds the last fixed runtime range,
every reserved library WRAM block, and every page of `UserStorage` the program
uses below the stack, and high RAM up to `$FFFF` (#3265): every runtime state,
library block, and user variable starts at zero, as a C runtime's startup zeroes
its static storage, within the boot's first wait for a vertical blank. The
benchmark runs check that the program loads no other stack pointer than that
one and that the stack never leaves its 256 reserved bytes.

## Portable SDK Projection

Portable frame, input, audio, scene, palette,
Actor, projectile, and effect calls are collected before Game Boy emission and
lowered through `GameBoySdkOperationLowerer`, while Portable2D sprite draws,
`Sprite.Width`, animation clips, paged sprites, sprite `Flash` and `Glow`, camera,
streaming, world activation, `WorldPack`, collision query, tile-change,
and collectible runtimes are lowered through `Portable2DGameBoySprites`,
`Portable2DGameBoyPagedSprites`, `Portable2DGameBoySpriteEffects`, `Portable2DGameBoyCamera`,
`GameBoyWorldPackRuntimePlan`, `Portable2DGameBoyCollision`, and
`Portable2DGameBoyTileChanges` in
`RetroSharp.Sdk.Portable2D.GameBoy`. Capability and aggregate frame
budgets are validated before bytes are emitted.

Game Boy input reads both `JOYP` rows and exposes the shared qualified
`Button` API. `Input.Poll()` defines the tick boundary; held counts saturate at
`255`.

Logical sprite draws use retained OAM and publish the shadow with DMA at the
frame boundary. The `sprite_entry_set(index, x, y, tile, attrs)` hardware
intrinsic (`GameBoySpriteEntries`, #4823) writes raw 4-byte OAM entries
`(y, x, tile, attrs)` to `$C200 + index * 4` (dropping `index >= 40`) and
publishes the shadow via the same VBlank OAM DMA; in 8x16 mode (`LCDC = $97`),
`tile` selects the pair `tile & 0xFE` / `tile | 1`. Without logical sprite
draws, `sprite_period_end` is omitted so raw entries persist across frames
until overwritten or hidden (`y = 0`); `Scene.Activate` zeroes both hardware
OAM and the `$C200` shadow. Each frame lists the 8x16 cells that hold a pixel
of it, placed from the corner of the sprite's box (`SpriteFrameCells`); unused
reserved OAM pieces are hidden when a frame with fewer is selected.

Each frame is cut into 8x16 pieces from its first row, or from a lower one, up to
its first opaque row, where the asset then stores fewer tiles
(`SpriteFrameCuts`, #348): a drawing that bobs a pixel between frames is cut into
the same pieces in both. `SpriteTilePlan` stores each distinct piece, a pair of
tiles, once across the frames, the assets and the scenes that load together. A
frame cut from a lower row and drawn flipped on Y can have a piece above the
corner of its box, which takes the signed draw. Frames that show the same pieces at the same
places, such as a held pose, share one list. A paged sprite keeps each frame's
tiles together, repeated ones included, so a paged sheet is cut from its first
row. A program that places sprite tiles as background (ADR 0012) keeps every
frame cut from its first row and every cell, empty ones included, which it numbers
in the sheet's order.

When code uses switchable banks, draw routines and frame tables stay in bank 0.
All sprite piece lists share one switchable bank. The report groups them as
`sprite piece lists` in `codeOwners`.
Each draw maps it once after reserving OAM entries and restores
the program bank after reading the pieces. If the lists exceed 16 KiB, reduce
the number of frames, orientations or pieces.

Games that fit the code and lists in bank 0 keep them there,
even when trailing map or tile data spills into a switchable bank. ROM-only
games also keep the lists inline.

`Sprite.Draw` and `Sprite.DrawTransformed` place and clip their pieces through
the Z80 family's routine (`Z80FamilySpritePieces`, ADR 0016 D3.2), as the
Master System and the Game Gear do. Portable2D's Game Boy lowering
(`Portable2DGameBoySprites`) answers its port
`IZ80FamilySpritePiecePrimitives` over the target's memory and code builder: OAM keeps a piece at its x + 8 and y + 16
and shows an 8x16 piece while its OAM X lies from 1 to 167 and its OAM Y from
1 to 159; an OAM Y of 0 hides it. A frame's piece carries its tile and the flip
bits of its orientation, and each orientation a program draws a sprite in has
its own frame table, with the offsets mirrored inside the logical box, since
OAM flips each piece in place. The draw's object palette is stored once per
draw in Portable2D's `sprite_draw` HRAM block and added to every piece's
attributes. At run time a draw stores its position as two words at the start
of that block, the 6 bytes of its scratch in high RAM, points DE at its frame (a runtime frame index goes through the frame
table), and calls the
routine in the fixed bank, which takes as many OAM entries as the draw
reserves (see below) and writes them all: each
piece lands at the position plus its offsets, read as words on both axes, and
shows only within those ranges; a piece off the screen on either axis, the
spare sprites of a smaller frame and every sprite of a runtime frame past the
last are written hidden, so the next publication shows nothing of an earlier
run of the same draw since the last one. No coordinate wraps (#1189, #1685): a
16-bit one (`i16`, `u16`, `Pixel`, an `(i8)` cast, an `i8` variable, field or
element, which reads as its `(i8)` cast, or a constant from -32768 to 32767) is
read as its word, and a byte one (`u8`, a `(u8)` cast) as a word whose high
byte is 0, so a piece its offset carries past 255 is hidden as any other past
the right or bottom edge. A piece of a frame lies at most 255 pixels from the
sprite's origin on each axis (-128 to 127 once a piece lies above or left of
it); a draw of larger art is refused with the sprite's name. The origin is the
corner of its box. Only the sprites the
program draws are checked, each in every orientation any of its draws shows, as
on every target: a flipped frame mirrors its pieces inside the logical box,
which puts one left of or above the origin when the box is not a whole number
of pieces wide or tall, and the sprite's range then becomes -128 to 127, so
such art over about 130 pixels drawn flipped is refused. The Game Boy's pieces
are 8x16, so a box whose height is 8 more than a multiple of 16, flipped on Y,
puts its last piece 8 pixels above the origin where the 8x8 pieces of the other
targets keep every piece below it: such art 136 pixels tall or more, drawn
flipped on Y, is refused on the Game Boy alone (#1799). When the position puts
every piece of the frame on the screen, the pieces take 8-bit sums; otherwise
each piece clips on words. A piece on the screen costs about 280 T-cycles; the
6-piece player of the packed platformer, signed and partly clipped, about 2,800
for its draw. `Sprite.DrawWorld` places its pieces the same way.

Each draw call site reserves hardware sprites at compile time, which name its
passes and bound the budgets; the entries of the `$C200` shadow a pass writes
are taken as it runs (`Z80FamilySpriteTable`, #4516), from a cursor in
Portable2D's `sprite_table` HRAM block, as many as the pass reserves, so the shadow holds, packed from its
start and in the order they ran, the draws that ran since the last frame
wait. A pass that runs again before the frame wait writes the entries it
took: each pass keeps the mark of the period in which it last took entries
and the first it took, in the `sprite_passes` WRAM block, whose 40 marks and
40 first entries share their low address byte on two pages (296 bytes with the
216 between them, aligned on 64), and `sprite_table` holds the period's mark.
Draws that share reserved sprites (the arms of an if/else) are one pass
where they start at the same sprite, and reserve as many there: a
draw of fewer pieces takes the stride of the one that starts there and hides
its spare, and one of more starts at a sprite of its own
(`SpritePlacementPlan`). When such arms all run in one frame, a draw may
find fewer entries left than it reserves, and then draws nothing. A user
function that draws, directly or through a function it calls, is
never emitted as a shared `CALL` body: every call substitutes it and keeps
reserved sprites of its own, as on NES and Master System, so a helper called once per
enemy shows every enemy (#1293). A shared body reads its parameters from
their slots, so a function that passes a parameter, directly or through a
function it calls, to an operand an SDK operation reads when the game is
compiled (the width or height of `Scene.Collect` or of a box query, a kind,
an asset) is substituted at every call too, where the argument is a constant
(#3760). Other non-`inline` helpers may still become subroutines. The
portable rule that a `Sprite.Draw` call that has
not run since the previous publication is hidden (#1684) is kept by the
end of the sprites' period (`sprite_period_end`, the routine shared with the
Master System and the Game Gear), which every frame wait calls before it
waits for its VBlank: the DMA copies the whole shadow, so the routine sets to
0 the Y of the entries from the cursor to where the cursor stood at the last
publication (also in `sprite_table`), the ones the last DMA showed that no draw wrote since;
then it moves the cursor back to the first entry and steps the mark. The
VBlank keeps only the OAM DMA and the scroll, and the hide writes only the
shadow, in frame time. It costs about 160 T-cycles when as many sprites were
drawn as before the last publication, plus 28 for each entry it hides, inside
the incomplete `sprite.publish` contributor.

With the packed camera every frame wait publishes too: when the camera has an
edge to commit, the frame wait's commit publishes in the VBlank it enters, then
copies the edge, and the frame wait runs its jobs after it (#2089),
so a sprite drawn anywhere between two frame waits shows at the next one.

A draw in a counted loop (Portable2D "Logical sprites and animation") reserves
one band of its pieces per pass and passes the band's first sprite,
`(i - start) × pieces` after the draw's first, to the routine, which names the
pass by it. A draw in a
loop has no limit other than the 40 sprites.

A draw with `Effect.Flash` or `Effect.Glow` draws in the object palette no draw
uses (#2403): its attribute bit 4 selects that palette instead of the draw's own,
and the build picks it from the program's draws, so a program whose draws
without those effects use both OBP0 and OBP1 draws them as `Blink` and warns
at each such draw. A `Flash` or `Glow` draw also sets a bit of the byte of
Portable2D's `sprite_effect` HRAM block (4 for `Flash`, 2 for `Glow`), what the free palette asks of the next
frame wait (#4636). A frame wait (`Video.WaitVBlank`, also the one of a game's
own loop) whose byte is not 0 chooses a level, after the frame's draws, in SDK
source (`portable2d_sprite_effect_step`): 3 shades (white) when a `Flash` was
drawn, else 0, 1, 2 and 1 as bits 2-3 of the frame clock count when a `Glow`
was, else 0, which gives the palette back its colors. The level sets the byte
to 1 when it is above 0, else to 0, so the effects step only in the frames that
draw them and the one after; a wait whose byte is 0 tests it and goes on. The
step's colors are SDK source too (#4954): those of the lowest palette slot the
draws that can `Glow` name, as the scene loaded them, lightened by that many
shades (the screen effect's `Darken` on the complemented palette), which it
writes through the screen effect (`__rs_screen.Write`), so a fade darkens them
as it does the other palettes, and `vblank_palette_write` shows them at the
next frame boundary. The base shades come from the scene's ROM palette,
including in a loop that omits `Video.Init`. The draw request occupies one byte
of HRAM. A program whose effects fall back to blinking leaves the request idle.

The resolved PNG (`.gb.png` ahead of the generic file) maps opaque colors to
tones 1..3 by perceptual lightness through the neutral palette plan (ADR 0005)
with its relative-ramp layout: the lightest color of the whole sheet uses tone 1,
the darkest tone 3, and other colors tone 2; a one-color sheet uses thresholds
192 and 96. Transparent pixels use tone 0. Each object palette that the draws
select (a draw's `paletteSlot` low bit) and no `Palette.Sprite` declares shows
on tones 1..3 the three shades, lightest first, that its sprites' pixels lose
least in: each pixel weighs the distance from its color to the shade its tone
shows, over 1-2-3 (`0xE4`, which wins a tie), 0-1-2, 0-1-3 and 0-2-3 (#4118).
So a sprite whose art draws white, such as runner-lift's Pilot, shows white:
its OBP0 is 0-1-3 (`0xD0`). The art's lightness decides, not the scene behind
the sprite: a sprite color as light as the backdrop shows the backdrop's shade.
The object palette no draw selects keeps `0xE4`; Flash and Glow write the one
no draw keeps. Tiled background tiles use the
identity layout over `TargetColorPalette.Grayscale4`: each map plans all of its
shown and drawn tiles together. Its colors keep their lightness order and take
the four grays (0 for the lightest) that lose least: each color's distance to
its gray, plus the contrast of each two colors that touch and show one gray.
Colors touch inside a tile, across two cells side by side as the map shows
them in the scene slice (each cell's front tile that is not blank, each frame
of an animated tile included), and against the
backdrop where a tile is transparent or a cell shows nothing (white for a map
without `backgroundcolor`). So two tones of one tile that are both nearest one
gray, such as runner-lift's hill greens, take two grays even when
the map uses all four, and colors that never touch keep their nearest gray
(#4106). Because the
background plan's entries are fixed shades, BGP's default value `0xE4`
projects each tone to its corresponding DMG shade. Explicit palette
declarations and raw register writes override that projection; a scene's
`backgroundcolor` then exchanges indexes 0 and its tone in BGP (below), so a
raw BGP entry lands at the index of the tone it colors.
Sprite assets are Aseprite or PNG files. An Aseprite file gives the sprite its
frames; a PNG is one frame the size of the image. Drawn sprite
assets are placed by `SpriteTilePlan` (#4568, #4570); undrawn `SpriteAsset`
declarations consume 0 sprite tiles (unless a no-tileset program uses them as
background tiles from tile 6 under ADR 0012). In multi-scene programs with
scene-scoped sprite assets, resident sprites load once at boot while each
scene's sprite set uploads to `$8000` during display-off `Scene.Activate`
(deduplicating identical scene blobs in ROM) and split-VRAM background headroom
is computed from the peak concurrent sprite tiles per scene rather than the
whole-program sum; per-scene `OBP0` and `OBP1` object palettes update alongside
`BGP` at `Scene.Activate` (keeping `Screen.Play` and `Effect.Flash`/`Glow` base
palettes in sync). When static resident and per-scene sprite tiles would still
overflow the 256-tile hardware table or the split-VRAM peak ceiling beside the
busiest scene's background tiles, `SpriteTilePlan` automatically promotes the
eligible multi-frame sprite assets to double-buffered VBlank paging
(`SpritePagingMode.DoubleBufferedSlot`, #4586). It tries single-owner assets
first, then assets with a bounded number of draws, up to 6 paged instances
in total. Each instance reserves two even-aligned VRAM tile slots
(`2 × maxFrameTiles` tiles). Instances of a sheet share its frame tables and
pixels in whole-frame ROM chunks (`<= 16 KiB` each, placed in MBC1 banks or
inline in ROM-only cartridges). A paged asset whose
frames all hold their pixels in the same places emits only 2 OAM piece frames per
orientation (buffer 0 and buffer 1); any other has `2 × FrameCount` table entries,
equal frames sharing one list. At
draw time, `paged_sprite_select` swaps immediately with zero VRAM writes when
the requested frame is already in the other buffer (ping-pong), hides the
sprite if the frame index is out of range, and otherwise keeps showing the
previous coherent frame while arming the back buffer to stream across VBlanks. Portable2D's Game Boy lowering
(`Portable2DGameBoyPagedSprites`, #4906) emits the draw's frame select, the
fixed-bank "paged sprite routines" group, the VBlank job (through the
extension's trailing VBlank jobs) and the frame chunks (as extension ROM data,
which asks the target to bank read-only data); the target keeps the slots'
RAM. Each draw prefers a slot according to its site and, for counted loops,
its index. A repeated draw can claim another free slot of the same sheet.
Claims expire when the sprite table ends its period. Unbounded draws stay
resident, so they must fit beside the other assets.

`Palette.Set`, which writes a raw palette entry, and the hardware intrinsics are
escape hatches. They are not evidence of portable SDK support.

In a scene with a tileset, `Tilemap.Set` and `Tilemap.Fill` take the number of a
tile of the scene's tilesets (#2368). Each scene loads the tiles the program's
calls may place after its map's, and a table in ROM per scene turns the number
into the scene's tiles, one plane per subtile: the run-time call queues one
write for each subtile of the tile, at the scene's grid (x and y count tiles of
the tileset, so a 16x16 tileset has 16 columns), looking the number up in the
active scene's table; static setup looks the number up at build time (#2373).

`Tilemap.Set` at run time (an argument that is not a constant, or a call outside the setup) follows the rule of every
target (#1806): the call queues the write in WRAM (`$C300-$C336`,
`GameBoyRuntimeMemoryLayout.TilemapWrites`: up to 18 writes, then their count),
and the next frame wait writes the queue to the background map inside its
vertical blank, so a cell set after a frame wait shows from the next frame and
no write reaches VRAM while the LCD draws. The drain writes the queue whole or
not at all, so the cells set in one frame show together: it reads from LY,
with a table of about 56 T-cycles a write, how many writes the rest of the
vertical blank holds (all 18 through line 150, 12 on line 151, 4 on line 152,
none on line 153 or a line the LCD draws, all with the LCD off), and when the
queue holds more it keeps the queue, without waiting, for the next drain, so
those cells show a frame or more later (#1714). Wherever it commits its
camera's edges, a program drains the queue the same way after them, the frame
wait after the packed camera's edges or `Camera.Apply()` after the others, so
a cell set while the camera scrolls every frame
shows from the next frame, or a later one when that vertical blank has no room
for the whole queue, and the camera keeps its step. A write that finds the
queue full waits for a vertical blank with room and empties the queue there
first, so a loop that sets more cells takes
extra frames; a program that never waits for a frame writes each cell in the
next vertical blank. x wraps within its row, a row past
31 is dropped and a scene activation drops the queued writes. A call whose
arguments are all constants is static setup, drawn before the screen turns on.

The `vblank_scroll_set(x, y)` hardware intrinsic (called by Portable2D's
`Tilemap.SetScroll(x, y)` escape hatch) keeps SCX and SCY in WRAM
(`$C0E0-$C0E1`), and every frame wait writes them in its VBlank right after the
sprites' OAM DMA, so the background and the sprites the loop drew move on the
same frame and the scroll never changes on a displayed line (#1183, #4818). The
last call before a frame wait wins and holds until another call, because every
frame wait writes it again. The camera keeps its scroll in the same shadow
(below), so the last of `vblank_scroll_set` / `Tilemap.SetScroll` and
`Camera.Apply()` before a frame wait wins. A program that never waits for a
frame gets the registers at once. Because `Scene.Cover(rows)` uses the hardware
Window, the dialogue box stays fixed on screen while the background above it
keeps its `vblank_scroll_set` scroll.

The `vblank_palette_write(entry, color)` hardware intrinsic (#3346, #4825)
writes BGP (entry 0), OBP0 (1) or OBP1 (2); the entry wraps at 4 and entry 3
is dropped. The call stores the byte in a WRAM shadow of the three registers
(`$C0E4-$C0E6`) and marks it (`$C0E7`); the next frame wait writes the three
registers in its VBlank when a call marked them. Boot loads the shadow with
the registers the static setup wrote, and every scene activation with the
registers it loads, marked, so a write lasts until a later write or an
activation. A program without frame waits writes the register immediately.
For screen effects, Portable2D stages the three bytes from the scene's ROM
table at the current shade level before the transfer. Activation publishes
those bytes while the LCD is off, before restoring it or handing it to the
camera. No extra frame wait is required.

The `bank_read(string table, u16 offset) -> u8` hardware intrinsic (#3346,
#4821) reads one byte from a compile-time-named read-only ROM data table
(`DeclareBankedData` up to 64 KiB, `DeclareRomTable`, or project `immutableData`), or from
a table an analyzer names with `DeclareImportedRomTable`, whose bytes the library's
`GameBoyMachineExtension.FillImportedRomTables` writes from the tile numbers the
import gave the animated tiles of the declared map (#4941). When a
referenced table lives inline in bank 0 / ROM-only space, the call lowers to a
direct indexed load. When read-only data is banked into MBC1 switchable banks
(`$4000..$7FFF`), a fixed bank-0 helper (`bank_read_byte`) saves
`ActualVisibleBank`, selects the table's bank, reads `(HL)`, and restores
`ActualVisibleBank` before returning (zero stack bytes, safe from both bank 0
and switchable code banks). Tables larger than 16 KiB force MBC1 banked layout,
split into 16 KiB chunks in `GameBoyReadOnlyDataPlan`, and dispatch through a
bank-0 chunk descriptor table `(bank, addrLo, addrHi)` and `bank_read_paged`.

## Scenes, Camera, And Collision

`Scene.Map(...)` and `Scene.Load(...)` produce target-owned visual data and
collision flags. `Scene.Load` accepts finite orthogonal TMX with uncompressed
CSV layers or TMJ with unencoded arrays, external TSX/TSJ tilesets, and PNG
target variants. Source tiles whose dimensions are positive multiples of 8 are
expanded into 8x8 hardware cells; visual composition and collision remain
independent.

The current Tiled contract uses a required `scene` layer, an optional
`collision` layer, other tile layers drawn behind and in front of the scene
([Tiled layers](Portable2DScenes.md#tiled-layers)), and `retrosharpStreamY`; optional
`retrosharpSceneY` and `retrosharpSceneHeight` select the streamed slice. Tile
object rectangles or `retrosharpCollision`/`retrosharpFlags` properties may
declare `Solid`, `Hazard`, and `Platform`.

`Scene.AabbTiles` and `Scene.AabbHitTop` compute their box's corner and call
one routine in bank 0, `world_box` (#3453), as the Master System's queries do.
It walks the box as the rows of a `Scene.TouchTiles` walk are read (#3757): one
routine finds once the columns and rows of the active scene the box covers,
clipped to its edges, and reads each row from the top, up to its first cell with
an asked flag. Over a compiled collision plane it reads the rows in place, with
the plane's bank selected once for the walk; without one, or before the pack is
validated, each cell goes through the scene's cell read (the packed collision
lookup, or the map's flags). The first row with an asked flag answers. No
interrupt touches the bank or the plane, so a walk in the vertical blank reads
on without waiting for the blank to end. A 16x16 box at a pixel that is no
tile's first, 3x3 cells of a packed scene, costs about 1,800 T-cycles
(`AabbTilesCostTests`). The walk keeps 11 bytes of high RAM, and a program holds
only the code of the entries it uses: the row marks only with `Scene.TouchTiles`.

The shared importer accepts the native Tiled `backgroundcolor` field. The DMG
backend projects it onto one of the four tones by luminance, as it does the art,
and the scene's backdrop (color index 0 of BGP: transparent pixels and the area
outside the art) shows that tone. To keep the art's own shades, the importer
exchanges that tone and tone 0 in the scene's tiles and BGP is written with
indexes 0 and that tone exchanged, on boot and on each scene activation: opaque
art keeps its shades. Background content the scene does not own (text, the
HUD, other tilemaps) shares the one BGP: its index 0 shows the
scene's backdrop, as the NES's universal color does, and its tone of the
backdrop shows as tone 0. A map without `backgroundcolor`, and a program without a
scene, keep the backdrop at shade 0, the lightest, as on the other targets.

Native Tiled animation is supported. Animations start enabled, collision stays
bound to the authored root, and `BackgroundAnimation.SetEnabled` freezes or
resumes visual updates. Portable2D runs the timers in
`background_animation.rcs`. A frame wait takes one tick from
every running animation, and switching them off holds each on its frame with
the ticks it had left, and holds its upload. Current limits are 32 animated roots, 256 authored
frames per animated tile, and 96 pattern bytes (six 8x8 tiles) per animated
root. The source requests a new frame through
`vblank_tile_upload(string table, u16 offset)`. The Game Boy extension
fills each scene's ROM table from the final tile allocation. Each eight-byte
row has the slot in the first byte's high five bits and the length (1 to 6)
in its low three bits, then the first destination tile, then one source
tile per pattern, padded with zeroes. Destination tiles must be contiguous
in pattern memory. The queue discards misaligned or incomplete reads, invalid
lengths and transfers past the pattern region. The caller's ROM bank is
restored after staging the row in WRAM. A newer request replaces a waiting
row in its slot. `vblank_tile_upload_hold(bool paused)` suspends or resumes
pending transfers. The active transfer retains its own cursor and sources.

The VBlank job copies each 8x8 pattern whole from VRAM to VRAM. It budgets
436 T-cycles per tile and charges one extra tile to start a further group.
It runs among the
VBlank's jobs (#2055, ADR 0017): after the OAM DMA, the scroll publication and
the camera's edge it drains the `Tilemap.Set` queue (whole or none), then the
queue of collected and changed cells (as many writes as fit), then the
animation, and finally any pending double-buffered paged sprite upload
(`paged_sprite_job` / `paged_sprite_upload`, #4586). The code that took the VBlank calls the routine: the frame wait,
after the packed camera's edges it commits, or `Camera.Apply` with another
camera or in a program without frame waits. Each job reads LY once, when
it starts, and writes as many tiles as the rest of the VBlank holds (not a read
before each tile). A cursor in work RAM keeps the root and the frame it began,
so a root that does not fit the rest of the VBlank is finished in the next one,
from the frame it began, and the roots take turns starting after the one begun
last. The camera does not stop the animation: up to 4 px a frame on each axis
the animation keeps running beside the camera's edge, and a tile mixes at most
one displayed frame of two animation frames (two on a vertical reversal, never
three), each tile always showing whole. Above 4 px the picture stays safe and
correct, but the animation may stand still while the camera moves. The compiler
cannot warn about the camera's speed, which the program decides at run time. If
`Scene.Collect` or `Scene.SetTile` and `Tilemap.Set` touch the same cell in the
same frame, what shows there is undefined. The frame plan counts the tiles a
VBlank is guaranteed from the line on which the routine reads LY: with no camera
7, or 6 when the program has both queues (their drains come first), 3 beside a row camera and 2 beside a column or diagonal one (a packed
camera, three roots). A lap over the roots that
takes more VBlanks than the shortest frame lasts ticks lets that frame pass
unseen, and the build warns, naming the scene (#1652).

Camera requests use word coordinates. The target walks toward the requested
position by at most 16 px per axis per call, 8 px for a packed scene's camera,
stages exposed rows/columns, and publishes only resident work during a safe
frame boundary. The walk is the one the Master System and the Game Gear emit
(`Portable2DZ80FamilyCameraStep`, #1790): it moves to the tile's edge in one move and
crosses each edge by one pixel, and it goes by the order of the target and the
position read as signed words, so a negative target takes the camera left of
or above the scene's origin as the program asked. A scene repeats horizontally
only when it declares `Scene.RepeatHorizontally` (#3901, #4016). Every scene
that does not declare horizontal repeat — and every scene narrower than the
screen's 20 columns — shows once, with the blank tile beside it wherever the
camera stands, a negative X included: the camera's columns are signed words
that do not count round at the scene's width, a column or a row the camera
streams, packed or not, writes the blank tile outside the scene, and
`Camera.AabbTiles` and `Camera.AabbHitTop` find nothing there (#3523, #3901).
Over scenes that activate, a program that mixes repeating and non-repeating
scenes stores the active scene's horizontal repeat flag in its descriptor and
keeps it at `world activation.RepeatsHorizontally`, so switching
scenes switches wrapping at run time (#3596, #3901); a program whose activated
scenes all show once omits the wrap loops and the run-time check. The camera
starts left of a scene narrower than the screen by half the columns it leaves
free, rounded down, so the screen shows it centred from the first picture: at
boot and after `Camera.Init`, and at each activation, whose descriptor carries
the world's start, which the commit keeps at `world activation.StartColumn` (`GameBoyCameraStart`,
#3603). The
camera's X holds the start either way. A camera a call moves horizontally shows
it through SCX; one no call moves horizontally, and a program with no camera call, keep SCX at 0
and draw the scene into the tilemap from the start instead: tilemap column `c`
shows scene column `start + c`, so `Text.Print` and `Tilemap.Set` keep the
screen columns they name, and a collected or changed cell, and the redraw after
`Camera.Init`, go to the tilemap column that shows it (#3626). When a
scene is shorter than the playfield, starts at background row 0 and does not
repeat vertically, it is centred vertically by the same rule (#3636, #3662):
the camera starts above it by half the rows it leaves free, rounded down, at
boot, after `Camera.Init` and at each activation, whose descriptor carries the
world's start row, which the commit keeps at `world activation.StartRow`, and `Camera.Y()` reads
that negative start. A camera a call moves
vertically shows it through SCY; one no call moves vertically, and a program
with no camera call, keep SCY at 0 and draw the scene into the tilemap from the
start, tilemap row `r` showing scene row `start + r`, so the HUD, `Text.Print`
and `Tilemap.Set` keep the screen rows they name. One rule says
where rows stream (#3651): the camera streams a scene's rows when it moves
vertically over it, as its description says (`SdkCameraStreamingFeatures.MovesOver`,
#3654). A camera a call moves vertically does over every scene, whatever its
height and the program's other scenes, and its Y takes any position; the follow,
which keeps the camera inside the scene, only over a scene taller than the
playfield. The same fact gives a scene with collected or changed cells its row
lists (`Scene.Collect`, `Scene.SetTile` below), with no height of their own. The
row cursors count from the camera's start row, so a scene centred above its top
row (#3636) streams from there. Above a scene
that does not repeat vertically and below its last row it shows the blank
tile, never the scene's rows again: its source row
cursors count the scene's rows as signed words that never wrap; off the packed
camera, a row crossing outside the scene writes the blank tile across its
tilemap row and a column writes only the rows its span shares with the scene,
which each change of the camera's rows works out outside the vertical blank
(#3640); the packed camera's preparation stages a row outside the scene, and a
column's cells outside it, as the blank tile (#3644); under both, collected and
changed cells are placed in the scene's rows.
A crossing whose queue is
full holds the camera at its tile's edge until the commit frees it, and,
off the packed camera, a vertical blank commits the columns or the rows, never
both: they take turns,
the columns first when both wait and the rows that waited on the next vertical
blank (`SdkCameraStepPlan.EdgesTakeTurns`, #1791). The scroll then waits only
on edges its vertical blank writes: over a scene written in source, a row
waits alone in its queue and a column crossing on the rows' turn stops at its
tile's edge, so a camera streaming both axes crosses up to two columns and one
row a frame and the screen follows it as it walks diagonally. A camera that scrolls vertically needs a scene at most 256
rows tall, which its row cursors count, and fails with a diagnostic
otherwise. Packed scenes read through fixed-bank helpers and fixed
staging; their format and relative offsets do not expose MBC1 to source.

In a program that waits for frames, `Camera.Apply()` does not write SCX and
SCY: it keeps the camera's scroll in the shadow at `$C0E0-$C0E1`, and the next
frame wait writes it right after the OAM DMA that publishes the sprites drawn
after that `Camera.Apply()`, so a sprite at a scene place stays on it while the
view moves (#1566). The edges the unpacked camera's `Camera.Apply()` commits
are written a vertical blank before the scroll that shows them, while the spare
tilemap columns and rows (11 and 13 off the screen) hold them. The packed
camera's `Camera.Apply()` writes no video memory: the next frame wait that
finds its edge waiting commits it, in the vertical blank where it publishes the
OAM shadow and the scroll, after them, so the vertical blank that shows a step
also holds the edge that step brings into view, whatever the loop does between
`Camera.Apply()` and the wait, and the screen shows the camera's step on every
frame while every frame commits, with or without animated tiles (#2089). While
the display is held off, a frame wait commits the waiting edge at once. A
scene's commit writes SCX, SCY and the shadow together, and `WorldShow` writes the shadow while the LCD is still off, since
frame waits with the LCD off return without writing it. The packed camera
commits a column a vertical blank, so its walk stops at 8 px a call: a target
farther away is reached a frame at a time, and the camera `Sprite.DrawWorld`
reads stays on the scroll the screen shows (#1576). Moving on both axes it
keeps 8 px a frame on each, with no stalled frame: the frame wait's commit
prepares the column and the row while the screen still draws, and its vertical
blank holds only the publication and the two copies;
the column a walk prefetches for the next frame takes an edge slot only while
both are free, so the row crossed with it always finds one (#1714).

Over activated scenes that declare `Scene.RepeatHorizontally`, the unpacked
camera's column cursors count round the active scene's columns: past either
edge it queues that scene's columns again, never those of the scene beside it
in the map that holds every scene, and a repeating scene narrower than the
tilemap shows a column at more than one place, each of which takes a tile
`Scene.Collect` or `Scene.SetTile` redraws, in the columns and in the rows the
camera streams (#1786, #3901). Over activated scenes that do not declare
horizontal repeat, columns stay signed words and show the blank tile outside
the active scene. A map in the fixed bank commits two
columns a vertical blank, and such a camera keeps up at 16 px a frame. A map in
a switchable bank, or a program that collects or sets tiles, commits one, 8 px
a frame. A later `Camera.Init` turns the LCD off in a vertical blank, copies
the boot's tilemap again (mapping its bank and then the caller's when it lies
in a switchable one), puts SCX, SCY and the scroll the frame boundary publishes
back at 0 and gives LCDC back, and the camera's start takes the boot's 32
columns again and drops what the old camera had streaming
(`camera_restart_screen`, #2143). Before LCDC comes back, in a program that
collects or sets tiles, each of those columns takes its edge list as a queued
column does and writes it, so the cells collected or changed before the restart
keep their tiles.

On the unpacked camera path, `Camera.Apply()` streams the edges the walk queued (two at most per axis) and checks LY before each one: an edge starts
only while the rest of the vertical blank holds the compile-time bound of its
copy, or while the LCD is off. An edge that no longer fits, such as the second
column a turn queues behind a pending one, or any edge when work before
`Camera.Apply()` delays the commit, stays queued, so a freshly revealed edge can
show its old tiles for a frame but no tile is written while the LCD draws
(#1329). The next frame wait commits it first, right after its publication and
before its jobs, by line 146, where every edge fits; until then a row that waits
holds the vertical scroll (#1898). The camera so goes on wherever the program
calls `Camera.Apply()` and whatever the frame wait's jobs take, such as the cells
a print or a collect queues (#3677). In a program that collects or changes
tiles, the commit copies each edge from where it was staged before the vertical
blank ("Staged edges" below).

A walk that reaches a tile crossing while that axis still holds two queued
edges stops there for the frame instead of dropping an edge. Without a diagonal
`Camera.SetPosition(x, y)`, columns and rows share one queue, and a crossing of
one kind also stops while an edge of the other kind waits. A full-height
column of a map in the fixed bank costs at most about 1,250 T-cycles (#1338): a
fixed-bank routine copies it fully unrolled, the map in HL stepping with
`ADD HL,BC` and the tilemap in DE a row at a time, so two columns fit one
vertical blank from a commit that starts by line 146, and a camera chasing a
target 16 px a frame away keeps up. A column still commits alone, so such a
camera settles at one column, 8 px, a frame horizontally, when its map lives in
a switchable bank, when its scene repeats vertically, or when the program
collects or sets tiles, whose column also redraws its cells. A column covers
the 19 rows the screen shows from the camera's top row however short the band,
and a step down writes the screen's bottom row, so the scene's rows below a
short band show the scene (#1800); below a scene shorter than the screen the
camera shows the empty tile, the packed camera too (#2047). Under a camera that
streams no rows, a column of either camera writes the scene's rows from its
first, no further than the row under the screen's last, also over a scene that
the program activates low in the tile map (`retrosharpStreamY`, #491); collected
and changed cells are placed in the same rows (#493). A background band
above the scene band adds its rows to the column. A row costs more than a
column, about 2,100 T-cycles, and a second row lands in the same vertical blank
only when the first leaves it room. A row of a map wider than 255 columns fits
one vertical blank too (#1339), but with the LCD on the second row normally
waits for the next one; with the LCD off both commit at once.
Once automatic camera follow is registered a scene's commit leaves the LCD off, and the
follow moves the camera to its target with it off, without frame waits, before
it restores the LCD (#1507): in such a program a frame wait, and the packed
camera's wait for a vertical blank, return at once while the LCD is off, since
LY then stays 0. A packed camera that walks both axes at once does not walk a
far entry's whole way (#1509): the follow's `WorldPlace` jumps it 21 columns
short of the target's tile, on the tile's first pixel, and the 21 crossings of
the rest of the walk stream the 21 columns the screen shows there; an edge
queued before the jump commits first, and the walk writes over it
(`Portable2DGameBoyHeldPlaceEmitter`). A far entry into runner-lift's level,
about 2,200 pixels in, shows 33 frames after the request instead of 277. The
music does not tick while the LCD is off, so the commit routes no channel to
the speakers (NR51) from its start, saving the routing when the picture was shown,
and the follow's show restores it with the LCDC: no note hangs through the
change. A music or an effect that starts, or a music or effect trace that routes
the channels, while the commit holds the LCD off sets the routing the show
restores instead of NR51.
Moving the camera several times without `Camera.Apply()` between the calls
stops at the second crossing. Every edge streamer is bounded to fit one
vertical blank; the compiler rejects one that would not.

The Game Boy importer keeps collision chunks raw. General packed collision
lookups retain the validated two-slot 64-byte chunk cache and fail closed for
malformed data. A program that performs collision queries may instead use a
target-private byte-per-hardware-cell collision plane when the expanded flags
fit in one 16 KiB bank. The plane holds each scene column by column at that
scene's own height, so a program that activates scenes stores no byte for the
cells that pad them side by side in the composite (#2312: before, reads over
activated scenes decoded the pack and waited for the safe zone of the next
frame, and runner-lift with its cave lost every other frame). That lookup
checks the column range and height of each scene and validation state, falls
back to the generic reader until validation succeeds, and restores the
previously visible MBC1 bank after each read. Larger planes stay on the
generic reader. A program
that fits in a 32 KiB ROM-only image keeps the plane at the top of that image,
where bank 1 is always visible and the lookup's bank selects do nothing
(#1287): without it, every query decoded the pack, and `platformer-landing` lost
about one gameplay step in eight while it scrolled. The camera's column plane
sits there too, below the collision plane, when both fit in that bank (#1714):
without it, each column crossing decoded the pack and a camera at 8 px a frame
stopped for a frame every 128 px. The camera copies from the plane
the cells of a column that lie in the scene's rows; where a call moves it
vertically, the others are the blank tile, and otherwise the column goes no
further than the row under the screen's last. It copies a row, which goes on
from the scene's first column past its right edge, as a camera left of the
scene's origin or past its width shows it (#3597), only in a scene at least as
wide as the row; any other row is prepared cell by cell, so a narrow scene never
shows tiles from past it (#1065).
The camera's column plane holds each scene at its own height too (#2315), so a
composite over 16K cells whose scenes' own cells fit in 16K, such as
runner-lift's exterior and cave, gets one; before any scene is active the camera walks the composite, which
no one scene's plane holds, and decodes.

Visual data remains compressed independently. When the packed scene and its
predecoded visual column plane do not share one 16 KiB window, ROM layout gives
the column plane its own bank instead of disabling that bounded camera path.

Scene collision returns `0` outside the active scene. Scene hit-top uses the
shared `i16` result with `-1` as no hit. Movement and
landing response remain source policy.

A scene declared with `Scene.RepeatVertically()` (see the
[Portable2D reference](Portable2DScenes.md#repeating-scenes)) fills all 32
tilemap rows with its rows in turn at boot, and the camera seeds its bottom edge
18 rows below the top however short the scene is. Its row cursors already wrap
at the world height, so a camera Y past the scene streams one row per tile
crossing, as in any tall scene, and a column write covers 19 rows whose source
wraps back to row 0. The vertical walk goes the shorter way round the camera
word. Camera queries take the signed tile rows from the camera's top tile to
the world Y, add the top source row and reduce it modulo the height: a mask for
a power-of-two height, otherwise a binary long division of about ten steps.
The repeat needs the raw camera path, so a packed `Scene.Load` scene (taller
than 32 rows, wider than 255 columns, or animated) or an activated one fails
with a diagnostic, as does a camera that also scrolls horizontally over a map
placed in a ROM bank.

`Scene.Collect` (see the [Portable2D reference](Portable2DScenes.md#collectibles))
keeps its state in 87 bytes of WRAM (the `collectibles` block),
reserved only by a program that collects or sets tiles: 32 bytes of bits, a queue of 8 tilemap
writes, each stamped with the camera's left column, and scratch; and in 230
bytes more (`collectible_edge_lists`) two edge lists of 37 writes, one for each camera column that
may wait to be committed: the 16 collected tiles a column redraws and a changed
tile in each of the 21 rows a staged column holds at most (#4712, #4716). Its
per-world tables and the routines a frame or a vertical blank runs sit in bank 0
beside the other helpers; those an event runs leave it in a program that spans
banks ("What stays in bank 0" below). A collect
call probes its box through the scene's flag read (`world_cell_flags`). In a
program that never waits for a frame, `Camera.Apply()` applies the camera in a
vertical blank and drains the queue after it: it waits for the next one, or,
with a packed camera edge waiting, the commit enters the current one when its
copies still fit there, so a loop that applies its camera does so at most once
a frame (#1807, #1714). The frame wait drains the queue in its vertical blank,
the oldest writes the rest of it holds, counted from LY at about 136 T-cycles a
write (200 under a camera that streams rows), and keeps the others for the next
one; it drops a write whose column the camera has since scrolled more than ten
columns past. `Camera.Apply()` drains the queue the same way after its edges,
and the frame wait drains it after the packed camera's edges it commits, so a
coin taken while the camera crosses an edge every frame shows
sky within two frames and the camera keeps its step (#1714). A cell of a column the camera queued and has not committed
joins that column's edge list, which goes into the column the camera stages in
WRAM before the vertical blank, so the vertical blank only copies the column
(`collect_patch_slots`, "Staged edges" below). Queueing a column fills its edge
list with its collected cells. The camera's initialization tells these routines how the camera holds
the map: whether it streams columns, the rows a column holds and the map's
width. With scene activation each commit tells them too, from the map that
holds every scene, so a scene that a managed game's `Start` activates before
`Camera.Follow`, which then skips the initialization, redraws its cells past the
tilemap's 32 columns (#1554). A scene that repeats vertically and has
collectibles fails with a diagnostic. The capacity report shows the bits as its
`collectibles` resource.

Under a camera that also scrolls vertically, rows stream too, over a scene of
any height (#1503, #3651), and a program that collects or sets tiles
takes 266 more bytes of WRAM (`collectible_rows`):
a queue of 8 writes in place of `Scene.Collect`'s, each also stamped with the
camera's top source row so the drain drops one whose row the camera has scrolled
more than ten rows past, two row edge lists of 32 writes, one for each queued
row, and scratch. Queueing a row fills its list with the replacement tiles of
its collected cells and the tiles of its changed cells, in the span of columns
the row streams; a write a call queues for a cell of a queued row joins its
list. Either camera patches a row's list into its staged bytes before it
commits, as it does a column's, which adds nothing to the vertical blank; a
list holds a place of the tilemap row once, so no row fills it. A column's list
then counts the rows from the camera's top source row. While columns and rows
queue apart (a packed camera always),
a column and a row wait together and either commit may write their shared cell last: queueing a row adds
its cells to the list of each queued column, and queueing a column adds its
cells to the list of each queued row, without a write twice. Each scene gets three more tables: where each authored row's
collectibles start, their indexes row by row and their authored columns. A
scene taller than the 32-row tilemap that is no wider than it streams no
column, and fails with a diagnostic.

`Scene.SetTile` (see the [Portable2D reference](Portable2DScenes.md#changing-tiles))
keeps its 25 changes, each an authored cell and a tile number, with their count
and its scratch, in 89 bytes of WRAM (the `tile_changes` block),
and shares `Scene.Collect`'s queue, edge lists and scratch, which a
program that sets tiles reserves and drains as one that collects does. A change
redraws its cell's tiles through `Scene.Collect`'s enqueue, and queueing a column
fills its edge list with the column's changed cells after its collected ones.
The list goes into the staged column outside the vertical blank, so one
authored column may hold all 25 changes, under either camera (#4712, #4716). A change that would put more than the queue's 8 writes in a frame
answers `false` too. With the packed camera, the frame wait drains the queue
after the copies of the edges it commits, so the edge's copy keeps its place in
the vertical blank. That drain writes only what the rest of the vertical blank
holds, so in an activated scene as wide as the screen, whose column the
camera's window of 21 holds twice, the two copies of a changed cell may show one frame apart; neither
is ever written outside the vertical blank. The [SDK walk](WorldCoordinateCollisionContract.md#changed-cells-scenesettile)
reads runs through `world_box`. Single-cell flag and kind reads and
`Scene.Collect` probes read the replacement tile.
Over a scene whose rows the camera streams (#1503, #3651), queueing a row fills its list with the row's changed cells after its collected
ones, and the list goes into the staged row. The capacity report's `tile-changes` resource counts
the tiles the program names.

**Staged edges.** In a program that collects or changes tiles, the plain camera
builds each column and row it queued in WRAM before the vertical blank, as the
packed camera does (#4716): `camera_stage` runs on the main thread in
`Camera.Apply()` and at the start of every frame wait, before the wait for the
vertical blank, reads each edge the next commit takes from the map as the
camera holds it then, and copies the edge lists into it (`collect_patch_slots`).
It stages into two slots with the layout of the packed camera's (the slot metadata
and 32 bytes each, the `camera_staged_edges` block only such a program reserves),
one slot for each place of the queue the vertical blank commits.
`camera_commit` then asks the LY guard for the copy alone, about 1,540 T-cycles
for a column of 19 rows and 1,130 for a row, whatever bank holds the map and
however many collected and changed cells the edge shows, and frees the edge's
list: with the guard's 68, a column may start until line 149 and a row until
line 150. A row outside the scene is still written blank by the commit, and a
program that changes no tile has no list and keeps the commit that streams
each edge straight from the map.

`Scene.Strip` (see the [Portable2D reference](Portable2DScenes.md#scene-strips))
composes a scene 20 columns wide, the screen's width, from its image and lowers
it like a `Scene.Load` map that repeats vertically, on the raw camera path: the
image's tiles, and the mirrored end border as tiles of its own (the DMG
background cannot flip a tile), take generated background tiles. `Viewport.Left`
is 0.

### What stays in bank 0

A helper may be called with any bank in the `$4000` window, so a program whose
code spans switchable banks keeps its helpers in bank 0, and they are what
fills it (`fixed-bank-helpers`). Since #3699 (and #3720 for the world-pack edge
routines) a routine leaves bank 0 for a switchable bank, reached through a far
call of about 560 T-cycles (`GameBoyBankingRoadmap.md`), when it runs on an
event and maps no bank itself (reading any banked data through a small bank-0
leaf helper). What stays, and why:

- The world-pack validation, chunk decoders, collision lookups, plane directory
  loader, banked-byte reader, and compiled-plane block copiers (~3 to 4 KB in a
  top-down game): these map the world pack's or compiled plane's bank over the
  window and read it in place, or run on every frame's collision probe.
- What a frame runs several times: the probes and lookups of `Scene.Collect`
  (a collect over a 16x16 box probes 4 to 9 cells), `Scene.TileKindAt`
  (`touch_cell`), the rows of a `Scene.TouchTiles` walk (`touch_rows`,
  `world_kind_rows`), the box query of a changed scene, the cell and flag reads, the sprite routines
  and the read-only data readers.
- What runs inside the vertical blank under an LY bound: the redraw queue's
  drain, the writes and frees of a committed column's or row's edge list, and
  the tilemap places they use. Their bounds above are unchanged.
- The bank helpers, the far-call helper, scene activation and boot.
- The ROM tables of the language's const arrays and of the SDK's analyzers,
  such as the trigger objects' edges and types (#3756): a lookup reads its
  table in place, with no reader and no bank switch.

What leaves: taking a collectible (`collect_cell`), queueing a redraw
(`collect_enqueue`), filling the list of a column or row the camera queues
(`collect_edge_list`, `collect_fill`, `settile_fill`, the row lists' fill),
setting a tile (`settile_set`, `settile_room`), the packed camera's patch of
a staged column (`collect_patch_slots`, before its wait for the vertical
blank), and the world-pack edge routines (`worldpack_prepare_edge`,
`worldpack_visual_edge_lookup`, `worldpack_visual_edge_continue`,
`worldpack_visual_edge_expansion`, and the visual cache helpers, split into two
banked groups so each fits small test banks and leaves bank 0 through small
bank-0 leaf readers and plane copiers). A ROM-only program keeps them where
they were, with plain calls.

## HUD

A program's HUD (`Hud.Print`, see `docs/Portable2DText.md`) is the window
layer, under any camera (#1225). The boot sets `WY` to the screen row of the
HUD's first row, 144 less 8 for each HUD row, `WX` to 7, the screen's left
edge, and LCDC bits 5 and 6, the window on and its map at `$9C00`; nothing
else writes `WX` or `WY`, and every later LCDC write (a scene activation, a
camera restart, the follow camera's first show) restores the whole saved
register, so the window stays on. The window map's rows from `$9C00` are the
HUD's rows, top first: they hold tile 0, the blank background, from the boot
ROM's clear of video memory, and the HUD's kept cells (two bytes a cell in
RAM, as a run-time `Text.Print`'s) go there through the tilemap queue at the
frame boundaries, at most its capacity a vertical blank, again after each
scene activation. The window needs no interrupt and stays still while the
camera scrolls the background on both axes; the background rows behind it
are not playfield (`Viewport.Height` leaves them out), and a `Tilemap.Set`
there writes behind the window. Sprites draw over the window. The build
report's `hud` says the HUD is the window and which screen rows it covers.

## Background page

Portable2D's operation `RetroSharp.Portable2D.ScenePage(state, row)`, behind
`Scene.Cover()` (`docs/Portable2DText.md`, "Covering the scene", #3705), sets
the page the background shows and takes its screen cells' writes on. The
library lowers it (`Portable2DGameBoyScenePage`) and chooses, at each frame
wait, which of the two tile maps
[the list the background shows](#the-background-down-the-screen) takes: the
first with the scroll shadow, or the
second from its row under the window's, whole or below a scanline, with the
window on or off. The spare page is the
window's map shown as the background too: LCDC bit 3, with the scroll at
(0, 8 for each HUD row), so the page's first row is the map row under the
HUD's rows and the page ends at map row 17; rows 18 to 31 stay free. Nothing
but the writes sent to the page lands on those cells, so they hold tile 0, the
blank background. The scrolled background's map at `$9800`, its scroll in the
shadow and every queue stay as they are and keep taking their writes, unseen,
so nothing is saved or restored.

- A program that calls it pays one byte for the page's state, one for what the
  last list showed of it and, where its
  run-time prints land on the page, two for its blanking, in the library's
  `scene_page` block, and the list, which the frame wait publishes in the
  vertical blank, with the sprites: 84 T-cycles for a page that covers the whole
  screen, against 56 for the scroll alone. No frame is without a picture or torn.
- While the state's bit 0 is set, the feed that moves the kept cells of the
  run-time prints into the tilemap queue places a cell outside the HUD on the
  spare page: its place plus `$400` and 32 for each HUD row. The call that
  clears the bit drops the cells still pending.
- Once the state's bit 1 goes clear, the feed queues tile 0 for the page
  place of every kept cell outside the HUD, the cells a print can have
  written, before it moves any cell: the queue's capacity each frame, so 2
  frames for a page of 19 kept cells and 22 for a whole screen of them, during
  which the other prints wait. A page asked for again before that ends shows
  once it has ended. A page still shown whose bit 0 is set again, after it
  was cleared, is blanked the same way where it shows.
- The LCDC a scene activation's commit restores has bit 3 clear.

### A band of the page

The operation's second operand is the first screen row the page shows from
(`Scene.Cover(rows)`, a dialogue box above the HUD, #3704). The page is the
same one, at the same cells, with the same prints and blanking; over a band it
shows from a scanline down instead of from the top, and the scrolled background
shows above it. The window cannot be the box: it starts at its map's first row,
the HUD's, so a taller window would put the HUD above the box. So the
background's map and scroll change at a scanline, as one more entry of
[the list the background shows](#the-background-down-the-screen). The call
keeps the line above the page's first row, `row * 8 - 1`, in one more byte of
`scene_page` (`$FF` for row 0, the whole page), and the list of the next frame
wait has the page's entry under that line. So the band opens, moves and closes
at a frame wait, with the sprites, as the whole page does. The lines below draw
the page, down to the window's rows, which are the HUD's.

- A tool that rebuilds the screen from the console's memory cannot tell the
  band from the registers of one instant, which hold the scene's map and
  scroll above the band's line and the page's below it. The library publishes
  what it needs for tools (`Portable2DGameBoyScenePage`), and the AI plugin
  writes it into the game's manifest as `screen.pageBand`: `shown`, a byte of
  `scene_page` that holds the value its enum names `Shown` while a band shows;
  `line`, the last scanline above the band; `sceneScrollX` and `sceneScrollY`,
  the scroll shadow at `$C0E0-$C0E1`; and the
  constants `sceneMap` (`$9800`), `pageMap` (`$9C00`), `pageScrollX` and
  `pageScrollY`. Every program also publishes its camera,
  `screen.camera`: the words `x` and `y`, and `originX`, the active scene's
  origin in the map, in a program whose scenes do not all start it; the
  screen's top-left pixel is the scene's `(x - originX, y)`. The host's use
  of both is [the screen as a picture](AIMcpServer.md#the-screen-as-a-picture).

### A page over the HUD's rows

The state's bit 2 (`Scene.Cover(hud: true)`, #4281) asks for a page
that covers the HUD's rows too. The page goes on below them in the window's
map: under a HUD of 2 rows the page's screen rows 16 and 17 are map rows 18
and 19, which nothing else writes. So the page is the same, whole or over a
band, and the window, the HUD, is off while it shows: every entry of a picture with
such a page has LCDC bit 5 clear, and every other entry has it set. The HUD
goes and comes back in the frame the page does, with the sprites. In a program none of whose covers may pass
`hud: true` none of this is built.

- The kept cells hold a copy of the HUD's for the page, right before them,
  80 bytes under a HUD of 2 rows: cells outside the HUD, which the feed puts
  on the page, the page's blanking blanks, and the call that sends the prints
  back drops. A `Text.Print` at a HUD row writes the copy while the page's
  state has bits 0 and 2: at a constant position the print picks the cell at
  run time; placed at run time, a short entry before the placement routine
  turns a HUD row into a row of the copy, past the screen's in the table of
  rows. `Hud.Print` writes the HUD's cells, and the window's map, unseen.

### The background down the screen

A program whose background is more than its scroll, one that covers its scene
or shows [layers at another speed](#layers-at-another-speed), has one list of
what it shows down the screen (`Portable2DGameBoyPicture`): entries of `SCX`,
`SCY` and LCDC, the first from the top of the screen and each other from a
scanline on. The scene, its bands and the page are entries of the same list, and
the window, the HUD, lies over it. Every frame wait writes the list before its
vertical blank, in the one of two that the screen does not show, and publishes
it in the blank after the OAM transfer, where other programs write the scroll
shadow (`GameBoyRaster`). An entry that nothing shows of, under the page or the
HUD, is left out.

- A list of one entry enables no interrupt: a program with a whole page only, a
  scene without bands and a scene under the whole page run with `IE` 0. A
  program with neither a page nor bands has no list: its ROM holds neither the
  lists nor the handlers.
- STAT's interrupt (`LYC = LY`, vector `$0048`) comes at the line above an
  entry's first. Its handler leaves `LYC` at the next entry's, waits for the
  line's horizontal blank and writes the three registers, the last one at most
  108 T-cycles into it. The next line's drawing starts 167 T-cycles after the
  shortest blank begins, so no line is torn.
- The vertical blank's interrupt (vector `$0040`) writes the first entry again,
  so a frame whose frame wait comes late shows the last list whole.
- An entry that would start on line 1 starts on line 2: the line above it is 0,
  and `LYC` 0 matches on line 153, in the vertical blank, where the handler
  would hold the last writes to video memory. So where the scroll's low three
  bits are 7 and a band starts on the screen's second row, one line of it shows
  at the speed of the band above.
- The publication takes 84 T-cycles of the vertical blank for a list of one
  entry and 468 for a longer one, the vertical blank's interrupt included.
- Both handlers push `AF` and `HL`, 6 bytes of stack with the return address, and
  sit from `$0068` on in the cartridge's first 256 bytes, which hold nothing
  else. Video memory is written only in the vertical blank or with the LCD off,
  when no line counts, so the handlers delay no video write; a scene
  activation's commit clears `IE` where it turns the LCD off.

### Layers at another speed

A map's [layers](Portable2DScenes.md#tiled-layers) on rows of their own move
across at their own parallax factor, as bands of the one background: each is an
entry of the list above with another `SCX`. `samples/parallax/landscape.rcs`
shows six speeds. The bands follow the camera on both axes, so a boundary may
lie on any line of a cell. `SCY` is the same in every entry of the map, as a band
keeps the scene's vertical factor.

A program with bands moves its camera as a packed scene's, whatever the size of
its maps, and each band streams its own columns through the same edge
preparation as the scene's, in a slot of its own. A row that comes in is prepared
from the column of whoever moves it. The vertical blank writes the columns of the
scene and of every band as one list of cells, each row once, and the row. Its
worst case, 21 rows, the row the camera entered since and a second column of the
bands faster than the scene, fits with the sprites and the list whatever the
number of bands, so no band is refused for the vertical blank. Tiles that
animate take what the cells of one column leave of it.

These layers are drawn with the scene, and the build warns of them:

- one that shares rows with another: there is no plane behind the background;
- one with a vertical factor other than 1;
- one more than twice as fast as the scene, in either direction;
- every one in a scene that repeats vertically or whose camera never moves across;
- one that the frame has no time left for.

The last limit takes the worst frame, where the camera moves 8 pixels on each of
its axes and every band comes into all the columns it can. The camera's step and
the bands must fit in the frame's 70,224 T-cycles together:

| Work | T-cycles |
| --- | ---: |
| The step without bands, across only | 9,300 |
| The step without bands, on both axes | 17,600 |
| The first band: the columns written cell by cell, and the walk down the screen | 10,400 |
| Each band | 1,850 |
| Each line where the speed changes | 600 |
| The column of a band that moves | 5,900 |
| The second column of a band faster than the scene | 5,900, and 370 for each row |

So five moving bands no faster than the scene fit with a camera on both axes. A column takes this time
read from the program's column plane, a byte a cell in one 16
KiB bank. Where the scenes' cells together do not fit it, or one is taller than 255 rows, each of
a column's 21 tiles is decoded for 2,000 T-cycles more, which leaves time only for bands
that stay still. A game's own work shares the frame, but a camera that moves a
pixel or two a frame brings a column in only every few frames. A step that
misses its frame leaves the last picture on screen whole.

The first band takes 182 bytes of RAM, each further one 12, and the second
columns of the fast ones up to 63 more. The packed camera's and the column
plane's are those of any packed scene.

## Multiple Scenes

Typed `SceneAsset` declarations compile to independent descriptors.
`Scene.BeginActivate` selects a pending scene and repeated
`Scene.AdvanceActivation` calls perform bounded replacements until an atomic
commit returns `true`. Activation resets target camera/streaming/animation and
world-owned Actor state. It waits only for vblank when the LCD is on, and does not poll
input, advance audio/gameplay, or expose banks. See `SceneActivation.md` for the shared lifecycle.

For MBC1 activation programs, the backend retains the specialized fixed-bank
helper whenever its measured emitted size plus any required continuation fits.
Otherwise it selects one compact target-private descriptor helper and records
both measured sizes, fixed capacity, continuation reserve, and the exact
fallback reason in the build report. This does not alter scene payload
placement, runtime ABI, RAM, or per-frame work.

### The tiles of each scene

In a program that activates scenes, every scene numbers its own background
tiles from the same first tile, and its activation loads them into video memory
over those of the scene it replaces (#3702), as on the NES and the Master
System. A scene's cells show only while it is the active one, so the background
holds the tiles of the largest scene, not of every scene together, and a game
has as many scenes with their own art as its ROM holds. The cartridge keeps
each scene's patterns; the commit copies the active scene's, then its tilemap,
with the LCD off.

- Tile 0 is the blank tile. The glyphs of the program's fonts, icons included,
  take tiles 1 to G in every scene and are loaded once, at boot: `Text.Print`
  and `Hud.Print` show the same glyphs over every scene, and an activation
  neither reloads nor moves them. The HUD is the window, whose map an activation
  does not write.
- A scene's own tiles follow from tile 1 + G: those its map draws, those the
  program's `Tilemap.Set` and `Tilemap.Fill` may place and the pictures of the
  tiles `Scene.SetTile` draws in it. `Tilemap.Set`, `Tilemap.Fill` and
  `Scene.SetTile` name a tile of the active scene's tilesets, looked up in that
  scene's table, so they show the active scene's art and never another
  scene's: a tile only another scene's tilesets have is not loaded while this
  one is active.
- A scene has up to 255 tiles less the glyphs. Sprites and background share one
  table of 256 tiles while the blank tile, the glyphs, the largest scene's
  tiles (rounded up to an even number) and the sprite tiles fit it; past that
  they split (#4485): sprites take tiles from `$8000`, ending at tile 128 when
  they take 128 or fewer, and the background reads tiles 0 to 127 at `$9000`
  and 128 to 255 at `$8800`, the sprite tiles past 128 among them. A scene's
  tiles past 127 then take the numbers after those sprite tiles, so each scene
  still has up to 255 tiles less the glyphs, fewer by each sprite tile past
  128. Its activation copies its tiles below 128 and its others apart. A scene
  past its limit stops the build, naming the scene, and the font when the
  program prints, and so do glyphs that pass tile 127 beside sprite tiles
  past 128. An animated tile of several tiles, whose tiles are consecutive in
  video memory, starts at tile 128 instead of spanning tiles 127 and 128 of a
  split background, after up to 3 blank tiles.
- Each scene's animated tiles have timers of their own, up to 32 a scene, and
  only the active scene's run; its commit starts them on their first frames.
  The timers share storage sized for the scene with most animated tiles.
  The build warns for each scene whose frames are too short for a lap of
  its uploads.

A program whose one scene the boot shows without an activation (`Scene.Load`,
`Scene.Strip`, or a declared scene never activated) loads that scene's tiles at
boot, numbered the same way.

## Battery RAM

A program that calls the cartridge RAM's hardware work (`battery_ram_out`,
`battery_ram_in`, `battery_ram_read`, `battery_ram_write`;
`docs/ArchitectureOverview.md`, "Target Intrinsics"), as Portable2D's `Save`
does, gets cartridge type `$03` in its header, MBC1 with RAM and a battery, and
RAM size `$02`, one bank of 8 KiB at `$A000-$BFFF`. That holds for a program
of 32 KiB too, which otherwise is ROM-only: on a ROM of two banks the mapper
keeps bank 1 in view, so the program runs as it did. Any other program keeps
its header and its ROM byte for byte. The build report's `batteryRam` section
names the cartridge, why the build selected it, and each storage the program
copies to or from the RAM, with its place and its bytes.

The RAM is closed except while one of those calls runs: a call loads its
operands and calls one of three routines in bank 0 (`Z80FamilyBatteryRam`,
shared with the Master System), which write `$0A` to `$0000`, copy, and write
`$00`, so a console switched off while the game runs finds the RAM closed. The
frame's interrupt work touches neither `$0000-$1FFF` nor the RAM. The mapper's RAM bank register is never written, so the RAM is its
bank 0. `GameBoyTestCpu` models the enable (closed RAM reads `$FF` and drops
writes) and hands a cartridge's battery to the machine that powers on next
(`Battery`), which is how `GameBoySaveTests` switch the console off and on.

## Audio

Music and sound effects play VGM/VGZ DMG logs natively, and otherwise convert
another supported variant (`.nes`, `.sms`, or an unsuffixed log of those chips,
tried in `.gb`, unsuffixed, `.nes`, `.sms` order) on the fly through
`SoulConverter` (ADR 0006), reporting provenance, skipped silent logs, and
conversion losses as `RS2007` warnings. A `.uge` song fails with an
unsupported-format error; declare a VGM/VGZ log of the song instead (for
example recorded from an emulator). A standalone SFX
may use the supported DMG channels. While BGM is active, an effect owns only the
channels its trace starts a note on (writes NR14, NR24, NR34 or NR44 with the
trigger bit); its writes to other channels and to NR50-NR52 are dropped, and
the BGM's state of the owned channels, wave RAM included, is restored when it
ends. An effect that starts no note is a resource error. `Sfx.Stop()` takes the
same terminal path as natural completion: it is a 40 T-cycle inactive check or
under 7,000 T-cycles to clear the effect and restore/silence its owned channels,
including the terminal `JP` emitted by that path. `Sfx.Play` over an effect still
playing gives back the channels the new one does not own through the same path,
within the same bound.
That bound excludes later `Audio.Update()` asset playback; a banked audio read
selects its owning data bank before use and the compiler restores any active
program-tail bank after the authored call. The player is Portable2D's
(`Portable2DGameBoyAudio`, in its Game Boy assembly, #4995): it lowers the six
audio calls through the target's hardware primitives, places its streams as
ROM data the target banks, and keeps its state in the `audio` block it
reserves in WRAM when the program plays audio (page-aligned, 64 bytes): the
music's and the effect's stream positions, waits and data banks, then the
music's shadow of the channel registers and wave RAM. How a log is packed into
ROM and played lives in `GameBoyMusicStream.md`.

## Runtime Tooling

`--runtime-abi-out <path>` emits a deterministic
`retrosharp.gb.runtime-abi` v1 JSON sidecar projected from
`GameBoyRuntimeMemoryLayout` and the RAM blocks libraries reserved, and bound to the emitted ROM.

`--symbols-out <path>` emits deterministic debugger symbols derived from the
same layout and blocks plus compiled user variables, and where `Main` and each copy of a
function begin (`Name()`, `Name()~2`...; `README.md`), as `BB:AAAA Name()` in a
switchable bank (`retrodebug` breakpoints do not check the
bank: `RuntimeDebugging.md`). Both outputs are metadata only: they add no cartridge
instrumentation and do not change ROM behavior. Other code labels are not part
of the symbol projection.

`--build-report-out <path>` writes the build report that
`tools/roms/diff_roms.py` compares and `tools/perf/frame_budget.py` profiles
with: the ROM segments by owner and bank, every code label of the program with
its switchable bank (none in bank 0), the owner of every run of code (a user
function by its compiled name, `Main`, or a routine entered from outside (a call, a jump the
compiler makes into a helper, a published entry or vector), named by its label, or by the prefix a generated label was made from, so
two routines made from one prefix share a name; a label only a branch reaches, and a data table, open
none, and an inlined function belongs to its caller) with its bank and address, as
the compiler recorded them while emitting, the points a
tool must recognize (`marks`), the frame CPU estimate, and the runtime
multiply, divide and shift loops of each function priced in T-cycles
(`RetroSharp.Language.md` §5), the locals the compiler declares
(`compilerStorage`), and what it chose for each function with two
copies or more, one shared body or a copy at each call with the reason
(`sharedBodies`), what each function emitted costs, its copies and their
bytes (`functions`), and each code-bank cut's banks, address, function, crossing jump counts and unused padding (`bankCuts`). It is a diagnostic, not a contract.

A frame wait has two boundaries in `marks`. The test CPU counts one completion
at `frame-wait-end` after publication, whether the camera entered VBlank
directly or waited for it. `frame-wait-entry` identifies the source wait
before preparation. The boot and camera waits that replace a source wait
also count. A wait skipped while the display is held off counts nothing.

The frame budget tool takes the picture and applies the next input before
publication, at the successful `frame-vblank-poll` read of LY or at
`commit-admitted`. It excludes only idle polling, starting at the first
`frame-wait-poll` or `frame-vblank-poll`. A `commit-probe` on a visible
line starts polling too. In VBlank the admission decision is work, even
when too little time remains. If the camera prepares a transfer between
the picture check and the wait for VBlank, the step pays for the picture
check and preparation. A first poll that already sees VBlank advances
the script once and reports a late step.

`--capacity-report` prints `GameBoyCapacityReportProjection`'s
`retrosharp.gb-capacity/v1` JSON to stdout (see `README.md`). It reports both
WRAM user regions — `locals` (`user-locals`, 224 bytes) and `userStorage`
(`user-storage`, at most 7,113 bytes), each with allocator high-water mark, capacity,
remaining, named and unnamed bytes, and a breakdown by `ActorSlots` pool, Tiled
spawn state, other SDK state, variables and temporaries — and `fastLocals`, the at most 107
bytes of `UserFastLocals` in high RAM, reported the same way but no resource (a local
that finds no room there takes `user-locals`), the linker's program placement (ROM-only or MBC1, bytes per
program bank, last-bank headroom, and the fixed-resident helper bytes that must
stay in bank 0 once the program spans switchable banks), every bank's measured
occupancy, and the binding resource among `user-locals`, `user-storage`, `rom-only-program`,
`fixed-bank-helpers` and `mbc1-banks`. It reuses the storage plan and the
build's segments, adds no gate, and leaves the ROM unchanged. The build's own
limits fail with `CapacityExceededException`, whose message names the same
resource and its capacity: user RAM past either region (`user-locals` or
`user-storage`, reporting both regions' occupancy and what was allocated before
it), fixed-bank
helpers past bank 0 (`fixed-bank-helpers`, with the routines bank 0 held and
their sizes, largest first), and a cartridge past 32 banks
(`mbc1-banks`).

Sample portability is owned by `samples/manifest.json`; completed target
milestones and exact acceptance snapshots are under `docs/history/`.
