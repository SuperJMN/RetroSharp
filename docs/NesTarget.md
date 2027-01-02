# NES Target

Status: experimental, current target contract.

The NES backend emits mapper 0 when the complete image fits, then automatically
selects an internal MMC3/TVROM-style profile when PRG, DPCM, scene data, or CHR
residency requires banking, when a packed camera streams columns, whose
prepare reads the pack through an R6 bank, when the program saves, which
needs its battery-backed PRG-RAM, or when user storage or a library's RAM block
overflows internal 2 KiB RAM and spills into MMC3's 8 KiB cartridge PRG-RAM
(`$6000-$7FFF`, #4234). If fixed gameplay code also
overflows, the linker may use remaining whole R6 banks for executable code.
Source does not select a mapper, bank, or board size.

The shared language and SDK surfaces live in `RetroSharp.Language.md` and
`Portable2DSdk.md`. This document contains only NES capabilities and
target-visible differences. Data/CHR placement is owned by
`NesLargeWorldsCartridgeProfile.md`; executable placement is owned by
`NesCodeBankingV1.md`.

## Capabilities

| Capability | Current value |
| --- | --- |
| Target id | `nes` |
| Screen | 256x240 px; 32x30 visible 8x8 cells |
| Background buffer | 64x30 for horizontal scenes; 64x60 four-screen surface when vertical movement is used |
| Camera | Word X/Y positions and fine scroll on both axes |
| Runtime background writes | 32 tiles plus at most 11 attribute writes per explicit stream call; the camera's own columns, up to 60 tiles, are priced against the vertical blank; automatic work is staged |
| Sprites | 64 total, 8 per scanline; 8x8 and 8x16 hardware modes |
| Palettes | Four logical background and four logical sprite slots |
| Colors | Four entries per palette from the 64-color master palette, 2bpp tiles; a sprite asset may span two palette slots |
| Sprite transforms | Horizontal and vertical |
| Collision | Scene AABB plus camera-relative AABB/hit-top queries |
| HUD | `Hud.Print` in the screen's last rows above row 29, which a television may crop: background rows under a camera that does not scroll the map, a split of the screen through the MMC3's scanline interrupt under one that does (see [HUD](#hud)) |
| BGM | VGM/VGZ 2A03 logs (with pulse, triangle, noise, DMC/DPCM, `$4015`, and `$4017`) or `.gb`/`.sms`/unsuffixed logs converted on the fly by `SoulConverter` (ADR 0006) |
| SFX | VGM/VGZ one-shot traces (native 2A03 or converted from `.gb`/`.sms` by `SoulConverter`) owning only the voices they sound on |
| Cartridge | Mapper 0 when possible; automatic MMC3/TVROM profiles up to the supported 512 KiB board; MMC3 with 8 KiB PRG-RAM (`$6000-$7FFF`) for `Save` (battery-backed) or when user storage or a library's RAM block overflows internal 2 KiB RAM (see [Cartridge Profiles](#cartridge-profiles)) |
| User RAM | Internal `$0000-$00F7` (248 bytes of zero page, `user-locals`, less the zero-page blocks a library reserves, such as Portable2D's 8-byte `camera` and `audio`) + `$0107-$01BF` (185 bytes in page 1, `user-storage`): 433 bytes total at most, expanding automatically to MMC3 8 KiB cartridge PRG-RAM (`$6000-$7FFF`, up to 8,192 B volatile or 6,144 B beside `Save`) when user storage or a library's RAM block overflows; CPU stack keeps `$01C0-$01FF` (64 bytes, statically bounded at build time) |

User storage on the NES spans two regions governed by the shared allocator
(`docs/Portable2DInternals.md`, "User RAM regions"): up to 248
bytes of zero page (`user-locals`, `$0000-$00F7`, less the zero-page blocks a
library reserves from its top: 240 bytes in a program with a camera or with
audio, 232 with both) and 185 bytes in the bottom of the stack page
(`user-storage`, `$0107-$01BF`), 433 bytes in all at most. The target packs its
own zero page against `$FF`: the runtime's scratch at `$F8-$FC`, the pad's
snapshots at `$FD-$FE` and the rendering hold at `$FF`. Programs that fit
in internal 2 KiB RAM keep their existing cartridge and ROM byte-for-byte. When
whole-program `user-storage` overflows internal RAM (or when a library's RAM block,
such as Portable2D's `text_cells`, spills into PRG-RAM), the build automatically promotes to MMC3 with 8 KiB of
cartridge PRG-RAM (`$6000-$7FFF`, #4234) and places `user-storage` there (up to
8,192 bytes volatile, or 6,144 bytes at `$6800-$7FFF` when coexisting with
battery-backed `Save`, less the library blocks placed at its bottom).
Whole-program arrays, `ActorSlots` pools, and SDK/library state prefer
`user-storage` (falling back to `user-locals`), whole-program scalars prefer
`user-locals` (spilling to `user-storage`), and scoped/inlined temporaries and
unnamed runtime scratch stay strictly in zero-page `user-locals`. The 6502
hardware stack keeps the top 64 bytes of page 1 (`$01C0-$01FF`), proved at
build time by a static upper bound over the linked program's call graph (return
addresses, saved registers, bank veneers, linked runtime routines, and
enabled NMI/IRQ handlers); a build whose bound exceeds 64 bytes fails naming
the deepest call chain, and `--capacity-report` reports `locals`,
`userStorage`, and `stack`. Before emitting the first function whose
multiplies, divides, remainders or shifts need scratch, the compiler reserves
six bytes of user zero page. All such operations reuse them.
See the [language specification](RetroSharp.Language.md)
for the costs.

The NES selector consumes the same typed operations as the Z80 family. It
keeps immediate results in A, uses X for indexing and addresses operands
directly when their values cannot change before use. Values that outlive a
register use fixed slots, reused after their last use. These slots and saved
element offsets count against user RAM and appear in `compilerStorage`.
They follow scalar placement in the main program and temporary placement
inside a scope. The selector leaves the pad snapshots, rendering hold and
runtime scratch outside the allocator.

The active scene's background uses pattern table `$0000`; sprites use `$1000`
(the MMC3's CHR inversion; a mapper-0 image holds its CHR halves in that order),
so PPU line A12 rises once a line, at the sprites' fetches, where every MMC3
emulator clocks its scanline counter (#4087).
Declared scenes receive target-owned CHR working sets and descriptor banks.
Those hardware choices are not public API.

A line shows the first 8 sprites in OAM order whose rows cover it, whatever
their X, and the earlier one is in front where they overlap. `ActorSlots.Draw`
rotates its slots through the OAM, so a full line drops a different actor on
each frame, and overlapping actors of a pool swap which one is in front on
each frame (Portable2D, "Sprites on a full line").

## Frame And CPU-Work Policy

A physical `vblank_wait` takes the next fresh vertical blank, drains queued cell
and palette writes and publishes the scroll and shadow OAM. Direct
`sprite_entry_set` entries persist. With or without a library, the CPU report
charges a DMA transfer when a wait publishes them. A shadow write alone
does not transfer anything.

`NesPhysicalFrameScheduler` owns NMI admission, explicit PPU transfers, DMA,
and the joint video-safe budget. Portable2D selects its RAM after shared-body
selection and supplies the transfer costs for each attempted cartridge layout.
Its NES extension prepares columns and text before the wait, commits its
admitted work after the hardware queues and settles it after OAM. Explicit
transfers skip these hooks. A packed scrolling game records its completed step
after settling. A raw wait never advances the SDK animation clocks.

The NES camera streams a scene's columns through one of these paths (ADR 0015
lists them with their status):

- **A scene kept whole in ROM** (mapper 0, or MMC3 for a scene that repeats
  vertically, which the cartridge alone never packs; no packed camera) commits one column
  per vertical blank from the scene map's row tables.
- **A static band with a lead**: a packed camera whose band starts at the
  scene's stream row, at most 60 rows tall, and which the program moves. Its
  columns prepare in one call; it keeps a lead of columns written ahead of it
  and moves only inside the committed window. Every packed camera that streams
  columns takes it (#1628): runner, runner-lift, the phase-banked-frame
  sample, and every tiled-hscroll scenario, whatever their Tiled animation.
  Its prepare reads the pack through an R6 bank, so such a program takes MMC3
  even where its image would fit mapper 0. A packed camera the program never
  moves streams no columns and has no column prepare, nor does one whose scene
  fits the four-screen ring whole on MMC3, such as the tiled-animation
  sample's.

Every packed band is static: its columns hold the scene's rows from the
scene's stream row, written at that background row (#1615). A scene whose rows
start below row 0 writes its column attributes in the attribute blocks its rows
reach, up to 16 bytes a column when a 60-row band covers both vertical name
tables. The camera names the scene's stream row: the build refuses one that
names another row.

No camera streams rows: the build refuses a camera that moves vertically over a
scene taller than the 60 rows the nametables hold (`NesCameraConfig.RequireNoRowStreaming`);
a camera that only moves horizontally takes the fixed columns. It
also refuses a packed camera on four-screen nametables that would show tiles
and palettes of other world positions (#1601,
`RequireSupportedFourScreenPackedCamera`): one the program moves horizontally
over a scene taller than the 60 rows the nametables hold. A packed camera that
moves vertically is supported over a scene of at most 60 rows, or when the
program never moves it horizontally (`NesFourScreenPackedCameraTests`). A static band shorter than the scene
builds (#1605, #1363). A packed camera never streams rows and never repeats
vertically, and nor does a raw column of a scene kept whole in ROM that streams
no rows: its column holds the scene rows that fit the nametables from the stream
row, no more than the band names (the screen's rows from the stream row at the least, plus the row the bottom overscan shows under a screen-tall band) and, for a
packed camera, at most 60 (the rows a packed column stages). The rows below them,
and the rows below a scene shorter than the screen, stay the empty tile; outside
the scene a cell is always the empty tile. In a program that moves the camera
horizontally, the camera stops where those rows still cover the screen, so
`Camera.SetPosition` keeps the camera Y at most `Camera.VerticalScrollMax()`,
those rows less the screen's 30 rows, in pixels: a 44-row scene under a 20-row
band stays at Y 0, and one under a 40-row band reaches Y 80. A program that only sets Y streams no column, so that stop does
not apply to it: its Y reaches the four-screen name tables' 60 rows less the
rows the screen shows, in pixels: the playfield's, short of the row the bottom
overscan crops unless the scene's band reaches the screen's last row and moves
the picture down by it, or the rows above a HUD that shares the scene's name
tables. Above a scene that does not repeat, every such camera reaches up by
the 60 rows less the scene's, the active scene's among packed scenes, or less a
HUD's last row there, and the rows above the scene show the empty tile
(#3601, #3637): -336 over an 18-row scene. Such a camera starts above a scene
shorter than the playfield by half the rows it leaves free, at the even row
nearest that half, so the screen shows it centred with the empty tile above
and below, at boot, after `Camera.Init` and at each activation, from the
activation's first picture (#3637): Y -48 over an 18-row scene under a 30-row
playfield, or Y -32 under a 28-row one. Where such a start shows rows of a HUD
split in the scenes' columns above row 0 (#3701), the picture's lines above
row 0 show the backdrop: they start with the background off and the sprites
on, and an MMC3 interrupt two lines before row 0's first turns the background
on in the horizontal blank before it (#4096), so the HUD shows once, at its
line. Among packed scenes of different heights the activation keeps the
active scene's start and its top in RAM.

Under a camera no call moves vertically, or none, the image holds that start
(#3666): the name tables show the scene from the start row (scene row `r` at
name-table row `r` less the start), the scroll stays where it was, and the
HUD, `Text.Print` and `Tilemap.Set` keep the rows they name. `Camera.Y()`,
`Sprite.DrawWorld`, the follow and the box queries read the start, a constant,
so no frame does more work. The start is the even row nearest the centre, as
the start column is, whoever shows it: the attributes give a 16-pixel cell one
palette only where its rows and columns stay in their pairs
(`Target2DCapabilities.CentredStartCells`), and the follow camera rounds by
the same fact, so it holds the camera where the target starts it. Packed
scenes, which a camera streams as one shape, the widest and tallest scene's,
share one band of name-table rows: where the image holds the start they all
show from that shape's start, the tallest scene's, so a shorter scene of such
a program is not centred by its own height (#3670). A scene's background layer moves
down with it.

The Master System differs from the NES in this case in two ways. It holds no
fixed column rows (`Portable2DMasterSystemCamera.StepTarget`), so its camera has no stop at the
bottom of the column's rows: its column holds the scene rows that fit its 28-row
name table (`MasterSystemWorld.BandRows`), and a program that moves the camera
vertically streams rows (`features.StreamsRows`) over the whole name table, so
the same 44-row scene reaches its last rows where the NES stops at Y 80.
And it has no cap of 60 rows, the height of the NES four-screen name tables
that a packed column fills. The reach was run on a Master System ROM with a
44-row source-declared scene and a camera moving down one pixel a frame: the camera
reached Y 200 and the screen showed the scene's tiles, and the empty tile below
the scene's last row. A Tiled
scene under a 20-row band was not run on the Master System. Game Boy keeps its
own limit (#2047).

The camera of a scene kept whole in ROM covers the screen's rows instead (#1800):
each column it streams holds every scene row the nametables hold from the
band's first row, up to the band's bottom (the screen's rows at the least), so
the rows below a short band show the scene. Below a scene shorter than the
screen the camera shows the empty tile, where four-screen nametables used to
repeat the scene; a scene that repeats vertically still fills them with its
rows in turn. The build prices the column once, against the window the
vertical blank leaves after the frame's fixed work (about 2000 cycles with no
sprites, about 1500 with retained ones). It rejects a program only when the
column cannot fit even then, naming the animated placements or retained
sprites to reduce; slowness alone never rejects one. With no sprites the
camera keeps 4 pixels a frame on each axis, even walking diagonally. No line,
the overscans included, shows a column half-written. A camera that moves vertically over a scene
of more than the 60 rows the nametables hold would stream rows, and the build
rejects it: keep the scene at most 60 rows tall, or split it into several
scenes or levels. A vertically repeating scene keeps all
its columns in the nametables, so one wider than 64 columns (32 without
four-screen nametables) is rejected too. A camera that
streams no columns, because the scene fits the ring or the program never moves
it horizontally, keeps the nametables the scene was uploaded with and reaches
every row of the scene. A scene repeats horizontally only when it declares
`Scene.RepeatHorizontally` (#3902, #4016, #4035; packed `< 64` still-ring wrap
is tracked in #4207); every scene that does not declare it
— narrower than the screen or wider — shows once, with the blank tile left of
column 0 and past its last column (#3522). Under a still ring, a camera over
shown-once scenes (or mixed with one) keeps its X a signed word from the active
scene's width less the ring's 64 columns, in pixels (-352 for a 20-column
scene, -256 for a 32-column scene, 0 for a 64-column or repeating scene beside
a shown-once one), to 256, the positions from which the ring shows the scene
once (`Camera.X()` reads the negative X back, and the camera's boxes find
nothing outside the scene). Under a still ring where every scene repeats
horizontally, a width that divides 64 (32 or 64 columns) keeps an unbounded
signed word, while a width that does not divide 64 (packed 33–63 column scenes,
or a raw scene repeating on both axes) keeps its X in 0 to 256 so the picture
and box queries agree (#2297, #4207).
Under a streaming camera (packed with a lead, or a scene kept whole in ROM), a
free camera over a non-repeating scene walks past either edge wherever
`Camera.SetPosition` asks, over blank columns prepared or streamed outside the
scene (preserving the last partial 4-column attribute block of an odd-width
scene), keeping its tile column a signed word with no wrap modulo, and its
boxes find nothing outside the scene (#3540, #3902); a bounded `Camera.Follow`
over non-repeating scenes stays inside each scene without streaming blank
columns past it. Programs that mix repeating and non-repeating activated scenes
keep whether the active scene shows once (`ActiveShowsOnce`), and still-ring
programs with differing left bounds keep the active scene's smallest X, both in
Portable2D's `world_activation` block; non-mixed programs emit neither. Either camera, where a
call moves it horizontally, starts
left of a narrow scene by half the columns it leaves free, so the scene shows centred, at boot, after `Camera.Init`
and at each activation, whose commit writes the scroll of that start (#3602); in a program whose packed scenes give
different starts, the activation keeps the active scene's start column in the same block. A camera that no call moves
horizontally, and a program without a camera, show such a scene centred from the image instead (#3611): the scroll
stays 0 and nametable column `n` holds scene column `n` plus the start, an even column so that the scene's 2x2
attribute quadrants stay its own, so the HUD, `Text.Print` and `Tilemap.Set` keep their nametable columns, while
`Camera.X()`, `Sprite.DrawWorld`, the box queries and the cells `Scene.Collect`, `Scene.SetTile` and the Tiled
animations write take the start into account. The two starts differ by a column for some widths (a
22-column scene starts 5 columns left of the screen under a camera a call moves, 4 under the image) and both are
needed: the moving camera's is the portable rule's (`SdkCameraStreamPlan.StartColumn`), which Portable2D's follow
keeps and `Camera.X()` reads on every target, while the image, whose scroll stays 0, can shift the scene only by
whole attribute pairs. Whether a call moves the camera from a start left of column 0 is the program's one camera
description (`SdkStaticSetupPlan.Camera`, #3620), which the HUD's split and the scenes' nametable width read too.
The background layer stays at its nametable columns. A band as tall as the screen scrolls one row down to
clear the bottom overscan when no HUD owns row 29, whose last 8 lines then show the row below the band, from an activation's first picture
on (#3671, #3701).

The camera of a scene kept whole in ROM commits its pending column in the
vertical blank from the scene map's row tables: one PPUADDR pair at the band's
top row, then PPUDATA steps 32 bytes down the nametable column, so each tile
costs only its read and store, and then the column's attribute bytes. A scene
wider than 255 columns reads through a word cursor: each row's pointer is its
row label plus the source column's high byte, read at the low byte in Y, and
the attribute block index is computed once a column (#1579). A 30-row column
with its 8 attribute bytes ends about 650 cycles into the vertical blank on a
narrow scene and 1,250 on a wide one. `NesRawColumnCommit` prices the commit,
one coefficient per emitted shape (647 and 1,226 cycles for those columns), and
the build refuses a camera whose column, with the frame's fixed work and
retained OAM, does not fit the video-safe window: scenes activated in turn
dispatch every read over the scenes, so a 30-row band fits over at most four of
them, or three beside a 64-sprite OAM DMA. A camera that moves vertically takes
four-screen nametables, and the column of a scene kept whole in ROM may then
go past row 29: it runs down the first nametable to row 29 and takes a second
PPUADDR pair at the top of the nametable below for the rows from 30, and their
attribute bytes go to that nametable's attribute table, whose blocks start
again at row 30 (#1585). A 32-row column with its 9 attribute bytes is priced
at 722 cycles on a narrow scene and 1,345 on a wide one. The column runs from
the camera's stream row, while `Scene.Load` and `Scene.Map` put the scene's
rows from the scene's own stream row, so the build refuses a `Camera.Init` over
a scene kept whole in ROM that names another row (#1608). The packed camera
keeps its own rules.

A packed camera with a static band commits its columns through an unrolled
commit (ADR 0015, migration step 5). Before the frame waits for the vertical
blank, the main thread selects the slot that holds the pending column, checks
it against the pending descriptor and marks it ready
(`packed camera.ReadyColumns`, in the `packed_camera` block). The vertical blank then writes each
ready column straight into the nametables, its addresses decoded once from the
slot's target: about 480 cycles for a 30-row column (runner-lift), 650 for a
40-row one (runner). Settling the committed columns moves after the OAM DMA.
Each vertical blank does one of these, in this order: the Tiled animation
commit when an animation advanced or a lead brought an animated run onto the
screen (below); the collectible queue's drain, when the main thread found no
column ready or the queue has waited 4 frame waits (`packed camera.DrainWait`);
otherwise up to two ready columns. One column also commits beside the
animation commit or the drain, the drain first, when
`NesFramePlan.VideoSafeSharing` proves the pair fits the window beside the
frame's fixed work, and a second column only when two fit;
`VideoSafeCycleCost` holds the costliest combination the frame can take, and
the frame boundary branches on the same flags. The camera readies one column a
frame, and its lead (below) two, a pair, while it refills.

The packed camera prepares each column in one call
(`NesPackedWholeColumnPrepareEmitter`, ADR 0015 migration step 4). It checks
the pack once and the column against the scene's width once, then walks the
column down the raw chunk planes: one chunk lookup and at most one R6 bank
select per chunk row, the metatile ids staged in the slot and expanded in place
to the column's subcells of each metatile, and the attribute bytes copied from
constant offsets of the column table. It serves every metatile shape and visual
id width a raw pack has, 8-pixel tiles and two-byte ids included, through the
cheapest expansion read the shape allows. The last chunk column, when it is
narrower, reads its rows with offsets of its own. R6 is back on its entry bank
when it returns. A Tiled animation that animates through CHR pages leaves the
tiles alone; one that rewrites tiles gives its animated cells their current
frame from compile-time tables of the columns that hold its runs
(`Portable2DNesFrames.ColumnsTable`): the runs alone name the animated cells, and
where runs overlap the last one's cell wins. The column attribute tables, and
the visual-plane addresses the prepare cannot read straight from the pack,
close the pinned R7 bank (`pinned:worldpack-column-tables` in the build
report); a program whose camera streams no columns has none of them. A
column costs about 1,480 cycles on runner-lift and 2,530 on runner, whose band
is 40 rows and whose question blocks' columns cost up to 2,850, attributes
included. The tests bound each vertical blank's
writes by its window and the frame plan's model, not each column's cost
(`NesColumnLeadTests`).

A camera that keeps a lead (ADR 0015, migration step 6) fills it before each
frame wait: while no column is pending, the main thread prepares the column
after the committed window in the direction of the camera's last tile crossing,
or of the last step its window stopped (`packed camera.FillDirection`), as long
as it lies inside the scene and at most 16 columns past the screen. Where the
frame plan proves that two columns fit the vertical blank, it prepares the
column after that one too, on the same terms, into the other slot (#1589): the
pending column takes slot 0 and the next one slot 1, the stage readies both,
and a vertical blank that commits columns alone writes both, so a lead short of
two columns or more refills two a frame. The pending descriptor keeps the first
column; once a vertical blank has written it, the settling after the vertical
blank folds it into the window and hands the descriptor to the second, which
stays pending when that vertical blank had room for one column only, beside the
animation commit or the drain, and commits alone in the next one. A pair takes
no RAM: its second column lives in slot 1's descriptor. On runner-lift two
columns and the OAM DMA end about 1,710 cycles after the NMI, on runner about
2,040. The window's attribute-block eviction keeps it 61 to 64 columns wide, so
as the lead grows the columns furthest behind the camera make way, about 12
behind it, and a turn starts with them written.

Such a camera moves only inside the committed window (ADR 0015, migration step
7). Each pixel of its walk goes ahead only while every column the picture would
then show, a partly visible one included, is in the window: a step to the right
from a camera x that is a multiple of 8 brings in the column 32 past the
camera's tile column, and a step to the left from one brings in the column
before it; no other step brings in a column. A step the window does not cover
ends the walk for that frame and turns the fill to its side. So when the lead
runs out, after a trim or a run faster than the fill, the camera waits at the
window's edge, with the window's end column whole at the screen's edge, trails
its target and catches up as the vertical blanks commit columns; it has no
prefetch, request or crossing rollback of its own, and `Camera.SetPosition` and
`Camera.Follow` targets farther than that are reached the same way, a frame at
a time. The scroll a vertical blank restores comes from a camera that walked
inside the window the main thread saw, and a commit only adds columns to the
window or evicts columns at least 12 behind the screen, so no column reaches
the screen before its tiles and attributes are in the nametables, the partly
visible one entering it included, whether the program moves its camera before
its frame wait or after it (#1581). The fill prepares no column past either end
of the scene, so such a camera stops at the scene's ends and never streams a
column past them. runner-lift counts as such a band: `Camera.Follow` asks for
four-screen nametables, but its 30-row level fits them.

Such a camera walks up to 16 pixels a frame horizontally, two columns, where
every other camera walks 8 (ADR 0015, migration step 8; the camera step
plan, `SdkCameraStepPlan`, reads it as two tile edges a frame); each of the two columns a
16-pixel walk brings in is checked against the window as it enters. Where a
vertical blank commits a pair, the fill keeps up with that speed (smoothness
is guaranteed only up to 4 px a frame; see the SDK's "Camera speed"). A vertical
blank that the Tiled animation commit or the collectible queue's drain takes
commits one column of the pair, and the second commits alone in the next one,
so each such blank costs the lead about two columns; the lead's 16 columns
absorb the first ones, and then the camera trails its target and catches up
when it slows down. Where every vertical blank has room for one column, the
camera keeps up while its lead lasts, 16 frames, and then moves at the fill's
rate, 8 pixels a frame. Before each frame wait the fill releases a pending
column, with the rest of its pair, once the camera has walked away from it past
the lead, as it can through vertical blanks with no room for a column:
committed there, its ring column and attribute block would repaint columns the
screen shows, so the vertical blank commits only columns within the lead and
repaints only columns at least 12 behind the screen.

A camera's init and a scene's activation upload the 64 columns from the
camera's, which hold a full lead. `Camera.Follow`'s unseen settle (#1507) does
not walk to its target a frame's step at a time (#1509, #3429): while rendering
is off it repeats the frame's walk and, after each walk, stages and commits one
screen column past the committed window through the shared scene-row stager and
committer (`nes_scene_rows_stage` and `nes_scene_rows_commit`, #3996), several
times a frame within `HeldPlaceBudget`, since the PPU then takes writes at any
line. A target whose screen the window does not hold is not walked to: the
camera goes to the target's tile column, on the tile's first pixel. If the
window holds that column, it stays, and the held place writes the rest of the
screen past its end; past the window's end, the window starts again, empty, at
that column. The settle shows the scene once the window holds the screen, the 33
columns from the camera's or up to the scene's end, and the lead ahead of it
fills in the frames after, as it does whenever the camera has moved
(`Portable2DNesHeldPlaceEmitter`). A target behind the camera, or whose
screen the window holds, is walked to over written columns. A `Scene.SetTile` or
`Scene.Collect` on a cell of an off-screen column the window holds trims the
window there, on that side, so the fill writes the column again with its edge
list; a trim also releases a pending column beyond it, which would commit apart
from the window, and a pair with it. A Tiled animation that rewrites tiles
commits only the runs the screen shows, so the animated cells of the lead keep
the frame they were prepared with; the lead keeps them all the same and reaches
16 columns over animated runs too (#1588). When the main thread publishes a
camera that brings a column holding an animated cell onto the screen, one of
the two at most that a move of
up to 16 pixels brings in, or moves it more than 16 pixels, it sets the refresh
bit of the animation's pending commit
(`Portable2DNesFrames.RefreshRequest`, bit 7 of
`NesLoweringMemory.TransferScratch.PendingCommit`), and the next vertical blank's animation commit
writes the runs the screen shows, a frame before the picture shows that camera.
It reads the columns' animated cells from the prepare's tables. Neither a
refresh nor the camera's publication holds the animation's timeline back: a step the camera's
publication delays commits in the next vertical blank it leaves free, with the
frame the timers have reached then. While the animation is off it writes the
frozen frame, unless a step is pending.

The prepare copies the attribute bytes of the column's 4-column scene block,
and the commit writes them whole into the column's ring block; the camera of a
scene kept whole in ROM (mapper 0) writes them the same way in the vertical
blank. Over a packed repeating scene with a column lead (#4035), the camera
tracks linear unwrapped column coordinates in the 64-column ring while wrapping
scene columns modulo the active scene's width; when a repeating scene's width is
not a multiple of 4 columns, the main-thread prepare merges the left (`$33`) and
right (`$CC`) halves of each 4-column ring attribute block from the two authored
scene blocks straddling the wrap seam (#1563, #4035), keeping VBlank cost
unchanged. The mapper 0 camera's columns past a scene's right end wrap to its first ones,
but their ring columns follow the last column's, so in a scene whose width is
not a multiple of 4 columns the first of them share the ring block of the last
columns, which are on screen at the right end: it writes no attribute bytes
for such a column, so the block keeps those the last columns wrote, about 11
cycles a column in the vertical blank (#1563). Programs whose scenes are all a
multiple of 4 columns wide pay nothing.

For Tiled background animation with a packed camera, the target tests run
visibility before the frame boundary. VBlank checks compact run flags, then
writes only the displayed runs; the budget still charges every flag check and
every cell of each intersecting run alongside retained sprite DMA. A pending
frame refreshes those flags after a disabled interval so resuming animation
uses the currently displayed camera. Maps whose run flags do not fit the
animation scratch space retain the conservative whole-map budget.

For programs that use `Video.WaitVBlank`, gameplay publication waits for a fresh
signal from the existing NMI handler. Every boundary discards a stale signal
before waiting: a step that overruns its frame shows its sprites and scroll from
the next vertical blank, so a game slower than its frame takes more frames per
step but never holds its picture (#1655). The wait never polls `$2002` at the
upcoming VBlank edge: those reads can suppress the event they await. The frame
signal storage is initialized and
NMI is enabled only for the relevant frame policy. Camera control writes retain
the NMI bit. This corrects a periodic physical hold observed in both managed and
manual screen canaries on AprNes, including the packed runner-lift running jump.
Deterministic scheduler tests protect the absence of edge polling and video
safety, while the physical observation is the cadence authority because
`NesTestCpu` does not reproduce the PPUSTATUS suppression race.

In a program that waits for frames and moves its camera, the scroll a frame
boundary restores is the one the previous camera application captured: the
camera the sprites copied by this boundary's OAM DMA were drawn with, so a
sprite at a scene place stays on it while the view moves (#1566). Each frame
wait applies the camera: it commits its edge, writes `$2000` and `$2005` from
that capture (`NesRuntimeMemoryLayout.VBlankScroll`: `$0300-$0302` for
PPUCTRL and the horizontal and vertical scrolls) and, after the
OAM DMA and a static band's column settling, out of the vertical blank,
captures the camera as it then stands for the next boundary.
`Camera.Apply()` outside a frame wait, such as after a `Camera.SetPosition`
that follows the wait, may run while the
picture is drawn: it writes no PPU register and only captures the camera as it
stands, so the next frame wait commits its edge and shows its scroll with the
sprites drawn after it (#1575). A committed edge therefore reaches the
nametables a vertical blank before its scroll shows it when the camera moved
before the frame wait, which the 31 columns and 29 rows the screen does not
show hold, and in the same vertical blank when it moved after it; a collectible
drain or a Tiled animation commit that takes that vertical blank instead can
leave the entering column unwritten for a frame (#1581), except under a static
band's lead, whose camera never shows a column the window does not hold. Boot, once it has
cleared the camera, captures too, a scene's commit sets the capture to the
neutral scroll it writes, and a held scene's show writes the capture before it
turns rendering on. A program that never waits for a frame applies its camera
where it calls `Camera.Apply()`: the application waits for the next vertical
blank, as a frame boundary does, and writes its edges, the collectible queue's
drain and its scroll in it, so a loop that applies its camera does so at most
once a frame (#1807).

A NES's RAM holds whatever it powers on with, so boot zeroes all 2 KiB of it,
`$0000-$07FF` (and the volatile partition of cartridge PRG-RAM when present:
`$6000-$7FFF` without `Save`, or `$6800-$7FFF` beside battery-backed `Save`,
preserving `$6000-$67FF`), between its two waits for a vertical blank, before
anything reads or writes it (#3270, #4234): every runtime state and every
variable starts at zero, as a C runtime's startup zeroes its static storage,
and the runtime's initialization writes only the state that does not start at
zero.

Boot palette and nametable uploads take a share of the frame that depends on
where their ROM data lands, so boot clears a stale VBlank flag and waits for a
fresh edge before enabling rendering. Rendering therefore starts inside VBlank
whatever the program size, and the first frame's PPU work does not spill into
the visible area. That first frame shows what the first frame boundary will: the
camera's scroll as boot captured it in a program whose frame waits write the
camera, the scene from its origin otherwise (#1713). The 2 KiB nametable upload
copies two bytes per iteration so it stays well inside one frame for any data
alignment, keeping that wait to a fraction of a frame. NMI is not yet enabled, so a suppressed edge only delays
boot by one frame.


The build report exposes incomplete bounded `frame` and `video-safe` windows
without pricing arbitrary user loops or exposing cycles to source. Current
contributor names and budget algebra live in
`GeneratedCodeCpuWorkContract.md`. Exact cycle traces and emulator comparisons
are diagnostics under `docs/history/`, not target support criteria.

## Array Element Access

An access at a runtime index uses X as a byte offset. The selector can
load a byte index directly into X. It doubles an index for word arrays and
uses the carry to select the upper page. For arrays of structs it multiplies
by the stride with shifts and adds. The frontend checks that the offset fits.

Repeated accesses to fields of an array of structs can share one saved
offset. The same index and array declaration must reach the use on every
incoming path. A call, a loop back edge or a write to the index ends reuse.
The builder can omit a load of X while X still holds that offset.

## Word comparisons and arithmetic

Comparisons start with the high byte. Equal high bytes require the low
byte as well, unless the bound already decides the result. Signed ordering
flips the sign bit before the unsigned compare. A comparison with zero can
test the sign directly. The linker checks the reach of each relative branch.

Addition and subtraction run from low to high byte, preserving carry or
borrow between them. An unsigned byte can supply an immediate zero for the
high byte. A signed byte is extended before the low-byte operation. The
selector can store the result directly at its destination. When a later
operation can change an earlier operand, the earlier value has its own slot.

## Library RAM Blocks

`NesRuntimeMemoryLayout` declares the RAM the target's own runtime fixes. A
library reserves the blocks its active families need from the target, under its
own name (`INesRamAllocator`, `RamBlock`; #4884), in one of three memories
(`NesRamSpace`):

- `WorkRam`, the default: the bytes of `$0300-$07FF` that the target's ranges
  leave free in this program. The target packs its own state from `$0300`, the
  Tiled animation's 256 selected-tile bytes last (`$0309-$0408`), so the free
  bytes are one run from the end of the selected tiles the program uses to
  `$07FF` (`FreeWorkRam`): from `$0309` in a program that animates no runs, past
  the bytes an animation that rewrites runs writes, or, in a program that
  collects or sets tiles, past its share of 30 (5 beside the cell-write queue).
  A block takes the first free bytes that hold it, on its alignment, and leaves
  the gap before them to the next block that fits. A block that finds no room
  fails the build naming the library and the block; it never moves the program
  to another cartridge.
- `ZeroPage`: from the top of the program's locals down, so the locals keep
  every zero-page byte no library reserves.
- `PrgRam`: the cartridge's PRG-RAM, before the program's own storage there; a
  program on a cartridge without it is built again on one that has it.

Portable2D reserves a block only for a program that reads it: the collectibles'
bits and the redraw queue for one that collects or sets tiles, the list of
changes for one that sets them, and the scratch they share also for one that only
reads tile kinds or world boxes through it. A program that activates scenes
keeps the activation's state in `world_activation` (the active and pending
scene, the next name-table chunk, the request, the activation flag, and each
field of the active scene's shape its scenes differ in: width, shows-once,
smallest still-ring X, start column and row, top camera Y) and its banked
lookup and 32-byte upload in `world_activation_upload`; one whose boot holds
rendering keeps the hold in `display_hold`, one that covers rows with a
box keeps the band in `scene_rows`, one that covers its scene keeps the
page's state and what the first name table holds in `scene_page`, 2 bytes of
zero page, and one whose page shows over a band of rows keeps the band's rows
in `scene_page_band`, 2 bytes of work RAM, one that prints text at run time
keeps its cells in `text_cells`, and one with a camera (one that calls
`Camera.Init`, `Camera.SetPosition` or `Camera.Apply`, or asks the camera
about a box, as `Camera.AabbTiles` does) keeps the camera's position, tile
edges and the edge it is about to stream in `camera`, 8 bytes of zero page
(the bytes its stepping and streaming index through), and its high bytes,
pending stream, walk and publication state in `camera_control`, 14 bytes of
work RAM; the target reads only the shown scroll, in its own
vertical-blank scroll shadow. A camera that streams a packed world keeps its
column slots, the commit it stages, its lead and the scroll the screen shows in
`packed_camera`, 79 bytes of work RAM, and the library's tile transfer reads
that shown scroll from `Portable2DNesRam.PackedCameraBlock`. A program without a camera reads its position as
the world's origin, at no RAM. The target reads the bytes its sprites
and frame boundary need through
`NesMachineExtension` members such as `OamHold` and `SplitRowsCoveredFlag`. A program whose scenes are packed
keeps the WorldPack reader's state in Portable2D's blocks too (#4903): the
columns it stages in `world_pack_staging`, from the start of a page and sized to
the program's scenes (408 bytes with one-byte ids, at most 616), its pointers,
offsets, results and collision cell cache in `world_pack`, the active scene's
banks and tables in `world_pack_tables` when its scenes keep tables of their
own, and the cell a query converts in `cell_query`, which a program that asks
the scene about cells without a packed world reserves alone. A camera that
stages columns without a packed world keeps its 76-byte column in `column_slot`,
from the start of a page. A program that draws sprites keeps the operands its
draws hand the draw routine (position, frame, flip and the high bytes of the
screen place) in `draw_operands`, 7 bytes of work RAM, which the camera's shared
box queries reserve too and use for their own operands, since neither calls the
other; one that recolors sprites with `Effect.Flash` or `Effect.Glow` keeps
what the free palette asks of the next frame, the drawing effect, the row shown,
its dirty flag and the drawing palette in `sprite_effect`, 5 bytes of work RAM.
The OAM shadow (`$0200-$02FF`) stays the target's. A program that plays audio (one that calls `Audio`, `Music` or `Sfx`, or
declares music or sound effects) keeps the player's stream pointers, the
effect's pointer and the music's tick and command count in `audio`, 8 bytes of
zero page from the top of the program's locals (the bytes its player indexes
through), and the loop pointer, the channel masks, the effect's linger and
bank, the banked music's cursor and the count of its updates in `audio_state`,
16 bytes of work RAM, which it reserves before every other block. The target
keeps only the gameplay's frame step counter (`runtime.GameplayTickCount`) and
reads the byte the
main thread tests again after a push through
`NesMachineExtension.StackTrackedFlag`. The capacity report and
the build report (`libraryRam`), `.sym` and `.runtime-abi.json` show every block
under the library that reserved it; `.sym` names where one starts
`RetroSharp.Portable2D.redraw_queue`, so a variable may take the block's name.

## Portable SDK Projection

Portable frame, input, audio, scene, palette, Actor, projectile, and
effect calls are collected before NES emission and lowered through
`NesSdkOperationLowerer`, while Portable2D camera, streaming, scene-rows,
world activation, `WorldPack`, collision query, tile-change, collectible,
sprite draw, `Sprite.Width`, animation clip and sprite effect runtimes are
lowered through `Portable2DNesCamera`, `NesWorldPackRuntimePlan`,
`Portable2DNesCollision`, `Portable2DNesTileChanges`,
`Portable2DNesSprites` (#4840, over the target's `NesSpriteDrawBridge`) and
`Portable2DNesSpriteEffects` (#4925) in `RetroSharp.Sdk.Portable2D.NES`. Capability and aggregate frame
budgets are validated before PRG/CHR linking. The static setup is the library's too:
`Portable2DNesBackgroundSetup`, which the target runs through its `CreateBackgroundImage`
extension hook, imports the scenes and fonts and lays out the palettes into a
`NesBackgroundImage` the boot uploads and whose `NesRuntimeBackground` the run time
reads; a program built without the library boots the blank background, the default
palette RAM over empty name tables.

`Input.Poll()` strobes controller port `$4016` and exposes the shared qualified
`Button` API. Logical sprite draws write a retained shadow and publish it with
page-$02 OAM DMA at the accepted frame boundary; mainline code does not publish
sprites through `$2004`. After each publication the Y byte of every reserved
sprite in the shadow is set to `$FF` (#1684), so a `Sprite.Draw` call that does
not run before the next publication is hidden instead of republishing its
previous pose; its other bytes keep what the last draw wrote. The loop costs 18
cycles a reserved sprite, where clearing all four bytes took 48 (#1475).
The `sprite_entry_set(index, x, y, tile, attrs)` hardware intrinsic
(`nes_sprite_entry_set`, #4823) writes raw hardware bytes `(y, tile, attrs, x)`
into `$0200 + index * 4` (dropping `index >= 64`) and schedules full 256-byte
page-$02 OAM DMA at each frame boundary. Without logical sprite draws, the
reserved-sprite hide loop is omitted so raw entries persist across frames until
overwritten or hidden (`y >= 240`); `Scene.Activate` resets all 64 shadow OAM
entries to `$FF`.

The `vblank_scroll_set(x, y)` hardware intrinsic (called by Portable2D's
`Tilemap.SetScroll(x, y)` escape hatch, #4818) wraps `y` modulo 240 so
`PPUSCROLL` never scrolls into the attribute table (`240..255`), stores
`(PpuControlBase, x, y)` in the shown-scroll shadow (`$0300-$0302`),
and publishes it to `$2000`/`$2005` inside VBlank at each frame
boundary (after tilemap/screen-effect drains, sharing the shadow with
`Camera.Apply()` so the last write before a frame wait wins; while a whole page
of `Scene.Cover()` is shown, VBlank writes `(0, 0)` without clobbering the
shadow so `Scene.Uncover()` restores it). Combining `vblank_scroll_set` with a
dialogue box (`Scene.Cover(rows)`) is rejected at compile time (`RS3100`)
because the NES draws the box inside the scrolled background nametable. Under
2-screen vertical mirroring (512×240 across `$2000` and `$2400`), `x > 0`
scrolls horizontally into nametable `$2400` rather than wrapping at 256 px,
while `y` wraps at 240 px. In a program that never waits for a frame,
`vblank_scroll_set` waits for VBlank before writing `$2000`/`$2005` so no
unsafe video write occurs.

The `vblank_palette_write(entry, color)` hardware intrinsic
(`nes_palette_write`, #3346, #4825) writes one of the 32 palette entries at
`$3F00`; the entry wraps at 32, and an entry whose index is a multiple of 4
also writes its `$3F10` mirror (or `$3F00` one), as the PPU does. The call
stores the byte in a RAM shadow of the palette and marks it, in RAM the build
report names under `RetroSharp.NES` and reserves only in a program that calls
the intrinsic. A write of the color the entry already holds does nothing. The
next frame boundary uploads the whole shadow in its VBlank when a call marked
it, and the frame plan charges the upload's cycles. Boot loads the shadow with
the palette it uploads, and every scene activation with the colors it loads,
before its commit uploads the shadow, so a write lasts until a later write or
an activation, and a write made between the activation's preparation and its
commit shows with the scene. A program that never waits for a frame waits for
VBlank when a call changes a color and uploads the shadow there.

The `bank_read(string table, u16 offset) -> u8` hardware intrinsic (#3346,
#4821) reads one byte from a compile-time-named read-only ROM data table
(`DeclareBankedData` up to 64 KiB, `DeclareRomTable`, or project `immutableData`). On
NROM builds, referenced single-bank tables (`<= 8 KiB`) live in fixed PRG and
lower to an indirect zero-page indexed load. On MMC3 builds, referenced banked
tables up to 8 KiB bin-pack into switchable R6 (`$8000..$9FFF`) data banks and
call a fixed-PRG helper (`nes_bank_read_byte`) that saves `Mmc3R6Shadow` on the
CPU stack, maps the target R6 bank via `mmc3_select_r6`, reads `(Ptr),Y`, and
restores the caller's R6 bank before returning (safe from fixed PRG and
switchable R6 code banks alike). Tables larger than 8 KiB require MMC3, place
consecutive 8 KiB chunks through `NesR6PagedPlacement`, and dispatch through a
per-table fixed-PRG bank table and entry (`offset >> 13`, `$8000 | (offset &
$1FFF)`) tail-jumping into `nes_bank_read_byte`.

A `Sprite.Draw` or `Sprite.DrawTransformed` coordinate held in 16 bits, an
`i8` variable, field or element (read as its `(i8)` cast), a constant from
-32768 to 32767 or an `(i8)` cast is a signed screen position: like
`Sprite.DrawWorld`, each piece takes the carry of its offset into the high byte
and is hidden (Y `$FF`) when it falls outside the screen. Any other byte
coordinate is 0-255; a piece its offset carries past 255 is hidden instead of
wrapping to the opposite edge, on both axes (#1685), a test folded at compile
time for a constant coordinate. Draws with a signed
coordinate keep their own inline body rather than a shared one. Because the NES
PPU draws each OAM entry on scanline `Y + 1` and cannot render sprites on
scanline 0, a draw whose piece would land on physical scanline 0 shifts down by
one line so its pieces stay visible without overlapping (#2364).

Sprite assets are Aseprite files, or PNG files of one still picture. Each frame
and base/overlay layer is a row-major composition of the 8x8 cells its art fills
(see "A frame is cut into 8x8 pieces" below). Piece offsets are relative to the
corner of the sprite's box, and transforms mirror around the box (each piece lies
in the portable range from that corner: at most 255 pixels, or -128 to 127 once a
piece of an orientation any draw of the sprite shows lies above or left of it,
checked for the sprites the program draws). Runtime frame draws reserve the largest selectable
composition while hiding unused OAM entries. A runtime frame past the sprite's
last writes every entry of the draw hidden, as on the Z80-family targets. Constant
frame draws reserve only that frame. A draw in a counted loop (Portable2D "Logical sprites and
animation") reserves one band per pass: Y holds the offset of the band its
pass selects, `(i - start) × 4 × pieces`, and every piece byte is stored
straight into that band with `STA abs,Y`, so a draw in a loop has no limit
other than the 64 sprites. The hide after each publication hides every band
no pass drew. The backend retains ownership of CHR tiles, palette derivation,
optional overlay pieces, OAM reservation, and target PNG variant resolution.
The sprite budget is the shared one (`SdkSpriteBudget`, see
`SdkArchitecture.md`): overlay pieces count toward the 64 sprites of a frame,
of a draw and of an actor pool alike, but not toward the 8 of a scanline. A
`.nes.png` variant takes precedence over the generic PNG. Derived sprite
palettes are assigned statically across drawn assets so source draw order does
not choose physical colors; assets whose colors fit in one palette share a
slot, whatever entries each would take on its own, and the compiler moves an
asset's pixels to the entries its colors took there. When the derived palettes
do not fit the four slots, the error names the file of an asset placed after
those with more colors. Four to six
opaque colors use overlay OAM pieces and a second palette, with a build warning
about the additional sprites. More than six opaque colors in the default
two-slot composition produce an asset-named error. An explicitly one-slot
asset keeps color compaction. Explicit palette declarations and raw writes
override inferred colors at their physical slots.

A draw with `Effect.Flash` or `Effect.Glow` draws in the sprite palette the
placed draws leave unused (#2404). After the draw stores its pieces, one routine
walks their attribute bytes and sets bits 0-1 to the free palette: under
`Flash` every piece, so the whole sprite turns white; under `Glow` only the
pieces in the draw's own placed base palette, so the layers of a two-palette
sprite above its base keep their palette and colors. The free palette is the
lowest one that no piece shows in while it keeps its own, counted after
placement: every palette of a draw whose effect is neither, or comes at run
time; those above the base of a `Glow` draw; none of a `Flash` draw. So a
sprite whose colors span two palettes takes its slot and the next, and a
glowing one keeps the next for its overlay; when no palette is left, `Flash`
and `Glow` draw as `Blink` and the build warns at each such draw. The
walk also sets a bit of a byte of RAM (4 for `Flash`, 2 for `Glow`), what the
free palette asks of the next frame wait (#4636). A frame wait
(`Video.WaitVBlank`, also the one of a game's own loop) whose byte is not 0
chooses a level, after the frame's draws, in SDK source
(`portable2d_sprite_effect_step`): 3 (white) when a `Flash` was drawn, else 0,
1, 2 and 1 as bits 2-3 of the frame clock count when a `Glow` was, else 0,
which gives the palette back its colors. The level sets the byte to 1 when it
is above 0, else to 0, so the effects step only in the frames that draw them
and the one after; a wait whose byte is 0 tests it and goes on. SDK source
(`portable2d_sprite_effect_colors`) then writes the level's three colors to
entries 1-3 of the free palette, never entry 0, through the screen effect
(`__rs_screen.Write`) and `vblank_palette_write`: the colors of the glow's base
palette, the lowest placed base palette among the draws that can `Glow`, as the
scene loaded them, lightened by 0, 1 and 2 luminance rows (`$10` each, white
past the lightest), or white (`$30`) at 3. A glowing sprite of another base
palette glows in those colors too, as on the Game Boy. A color the entry
already holds is not written again, so the frame boundary uploads the palette
only when the level changes them, and under `Screen.Play` they show at the
screen's level, as every other color does (#4956). The base colors come from the scene's ROM palette, so a sprite
that glows in its own palette always starts from its original colors.
A program whose `Flash` and `Glow` draw as `Blink`,
for want of a free sprite palette, compiles neither the step nor the colors'
source, and its frame boundary keeps no palette upload: the NES decides the
palette before it lowers the program and gives `portable2d_sprite_effect_palette`
and `portable2d_sprite_effect_asked` their values there, so the source that
would write the colors folds away. A program with no `Flash` or `Glow` draw
builds the same ROM as before.

NES image-backed scenes derive up to four background palettes from the
selected tileset images through the shared perceptual rule in `PalettePlan`
(CIEDE2000 over the NES master palette, preserving colliding ramp tones when a
slot has free entries). Compatible colors share slots. If a scene whose
tilesets are all `.nes.png` variants cannot fit in four slots, the compiler
reports an error naming the affected scene and tilesets. Portable unsuffixed
tilesets that exceed four slots, and rich tiles that exceed four colors per
tile, retain the weighted four-slot approximation with a build warning and can
be authored exactly in a `.nes.png` variant.
The build also warns when 2x2 hardware attribute quadrants contain tiles
assigned different derived palette slots; NES hardware displays one slot for
the whole quadrant. Arrange the source art or target variant around that
constraint when those colors matter.

`Palette.Set`, which writes a raw palette entry, and the hardware intrinsics are
escape hatches, not portable API.

In a scene with a tileset, `Tilemap.Set` and `Tilemap.Fill` take the number of a
tile of the scene's tilesets (#2368). Each scene loads the tiles the program's
calls may place after its map's, each drawn with the palette the scene plans for
it, and a table in ROM per scene turns the number into the scene's tiles, one plane per subtile: the
`nes_tilemap_set` routine queues one write for each subtile of the tile at the
active scene's grid (x and y count tiles of the tileset, so a 16x16 tileset has
16 columns); static setup looks the number up at build time (#2373). The write sets
the tile only, so the cell keeps the attribute palette of its 16x16 area.

`Tilemap.Set` at run time (an argument that is not a constant, or a call outside the setup) follows the rule of every
target (#1806): Portable2D's NES assembly (`Portable2DNesTilemapWrites`) queues the write through the
target's hardware cell-write queue (`NesCellWriteQueue`, the queue of `vblank_cell_write`) at `$06D3-$06EB`
(`NesRuntimeMemoryLayout.TilemapWrites`: up to 8 writes, then the count of their
bytes), and the next frame boundary writes the queue to the name table right
after its vertical blank begins, then restores the shown scroll, at most 379
cycles, which the frame's video-safe budget reserves. A cell set after a frame
wait therefore shows from the next frame and no write reaches the PPU while the
picture is drawn. A write that finds the queue full waits for the next vertical
blank and empties the queue there first, so a loop that sets more cells takes
extra frames; a program that never waits for a frame writes each cell in the
next vertical blank. x wraps within its row, a row past 29 is dropped and a
scene activation drops the queued writes. A call whose arguments are all
constants is static setup, drawn before rendering starts. The queue lies in the
Tiled animation's selected tiles, so in such a program an animation that
rewrites runs selects its tiles in the first 5 of them.

## Sprites And Flip-Aware Tile Deduplication

Drawn sprite assets are placed into the 256-tile sprite pattern table (`$1000`,
250 tiles available from tile 6 to 255) by `SpriteTilePlan` (#4568, #4570)
after derived sprite palette entry remapping (`MoveLayerEntries`), with
flip-aware 8x8 deduplication (`None`, `FlipX`, `FlipY`, `FlipX | FlipY`) across
all drawn assets and frames. In multi-scene programs with scene-scoped sprite
assets, `Mmc3ChrInversion = 0x80` keeps resident sprite tiles in `R0` (tiles
`6..127`, 122 tiles; any resident tiles past tile 127 spill into the opening
slots of every scene's `R1` bank so multi-scene programs keep the full 250-tile
window minus the busiest scene) and loads each scene's sprite set into `R1`
(tiles `128..255`, 128 tiles) via 2 register writes during mainline commit
preparation (0 VBlank copy cost; identical scene sets share one 2 KiB CHR bank,
promoting Mapper 0 to MMC3 when more than one distinct `R1` bank is needed),
while `PaletteSlotSharing.PlacePerScene` plans per-scene 4x3 derived sprite
palettes uploaded atomically alongside the 16 background palette bytes in the
commit NMI's 32-byte `$3F00–$3F1F` upload (updating `Effect.Glow` rows per
scene and resetting the `sprite_effect` block's `Shown` at commit). When static sprite tiles
exceed the 250-tile window (or a scene's `R1` window), `SpriteTilePlan`
automatically promotes the largest single-owner multi-frame asset to
`SpriteResidency.Paged` (`BankedResidentWindow`, #4571): resident tiles spill
into `R1`'s free room first (128 minus the busiest scene's tiles, either across
every scene's `R1` bank or into static CHR page 2 when single-scene), keeping
only the remaining residents in `R0` (capped at `122 - maxFrameTiles`) so `R0`
retains the largest possible free window and minimizes 2 KiB bank count. The
paged asset's frames are greedily packed into 2 KiB even-aligned `R0` banks
(Bank 0 at CHR page 0, extra banks after background and scene `R1` banks, each
repeating built-ins `1..5` and any `R0` resident prefix; automatically
promoting Mapper 0 to MMC3 up to 256 KiB CHR-ROM). Paged draws write the
selected frame's `R0` page byte to `Banking.Mmc3R0Shadow` (`$0306`), and the
mainline frame boundary latches `R0` (`$8000`/`$8001`, 14 CPU cycles) right
after OAM DMA and before the shadow-hide loop — adding 0 cycles to the
`video-safe` VBlank budget, keeping NMI 100% MMC3-bank-neutral, and showing
frame changes on the same displayed frame (0-frame latency). Undrawn `SpriteAsset` declarations consume 0 sprite tiles
(their declaration is validated, while tile/palette art compilation runs only for
drawn assets or ADR 0012 background copies).

A frame is cut into 8x8 pieces from its first row, or from a lower one, up to its
first opaque row, where the asset then stores fewer tiles, flipped matches
included (`SpriteFrameCuts`, #348): a drawing that bobs a pixel between frames is
cut into the same tiles in both. The two layers of a two-palette frame start at
the same row. A piece that starts above the screen is hidden whole, so such a
frame can lose up to 7 more of the 8 lines the overscan crops at the top. A
program that places sprite tiles as background (ADR 0012) keeps every frame cut
from its first row, with every cell of its base layer, empty ones included.

Frames have separate lists when that reduces the maximum number of hardware
sprites needed for a single frame, as when frames start at different rows. Otherwise all frames
share one list of the cells that hold a pixel in any frame. A constant draw
writes only the pieces of its frame in either case.

For separate lists, a run-time draw walks just the selected list. Draws of the
same asset share fixed PRG tables under `nes_sprite_tile_tables`. Each addressable
frame takes four index bytes (address, count and starting row) and four bytes
per piece (two offsets, tile and attributes), before sharing identical tables.
Another draw adds setup and loop code, independent of the number of frames.
CPU work grows with the number of pieces in the selected frame and the slots
reserved for the draw. A draw can skip the scanline-zero search when its top
bound is already below the first line. When both axes fit in the playfield,
one bounds check for the draw also saves the clipping checks on each piece.
Poll input before drawing if the pad needs sampling at a consistent point in
the frame (see `samples/platformer-landing`).

Each metasprite piece carries its placed CHR tile index and piece-level flip
bits, which sprite draws XOR with any draw-level `flipX`/`flipY` into OAM
attributes. A runtime frame of a shared list reads what changes between frames
from compact fixed-PRG lookup tables accounted under `nes_sprite_tile_tables` in
the build report. Exceeding the 250 available tiles in the 256-tile sprite
pattern table from tile 6 produces a `ResourceLimitExceeded` compiler diagnostic
naming the limit and assets.

In programs without a tileset scene (`SceneAsset`, `Scene.Load`, or
`Scene.Strip`), sprite art is mirrored into the background pattern table
(`$0000`) from tile 6 only when `SdkStaticSetupPlan.UsesSpriteTilesAsBackground`
holds (static `Tilemap.Set`, `Tilemap.Fill`, or `Scene.Column`, or a runtime
`Tilemap.Set`/`Tilemap.Fill` that may place a tile from 6, ADR 0012). Font
glyphs (`Glyphs.FirstTile`) follow that background copy when present and start
at tile 6 otherwise.

## Scenes, Camera, And Collision

`Scene.Map(...)` seeds either two horizontal nametables or a four-screen
surface. `Scene.Load(...)` consumes the shared logical Tiled model, resolves NES
PNG variants and palettes, deduplicates resident CHR, and emits target-owned
nametable and `WorldPack` data. Larger source-authored scenes stream exposed
columns or rows through bounded tile and attribute phases. A vertical blank
writes a column or one phase of a row: a column and a row that wait together
take turns, the column first and the row's phase on the next vertical blank,
and a crossing whose slot still waits, or a column crossing on the row's turn,
holds the camera at its tile's edge until that slot is written
(`SdkCameraStepPlan.EdgesTakeTurns`, #1791).

A `Camera.Init` after the first turns rendering and NMI off in a vertical blank,
writes the boot's nametables again (from the boot's R7 bank on MMC3), rewinds
the scene's background animation to the frames they show, running or held as it
was, starts the camera, which drops what the old camera had streaming, and turns
rendering back on in a vertical blank with the camera at (0, 0)
(`camera_restart_screen`, #2143). Before rendering comes back, in a program
that collects or sets tiles, each of the 64 ring columns the nametables hold
takes its edge list as a queued column does and writes it, so the cells
collected or changed before the restart keep their tiles.

Packed `WorldPack` lookups use the optimized NES coordinate path for eligible
8x8 metatile chunks, including final chunks one through eight cells wide.
If map size instead forces generic lookup, the NES build emits a warning naming
the limit: hardware width above 320 cells, hardware height above 255 cells, or
more than 255 chunks. Any chunk-column count takes the optimized path.
The warning flags possible lost gameplay ticks during scrolling; it does not
reject the map. Other lookup fallbacks do not receive a map-size warning.
NES reads `WorldPack` planes raw only: every scene `Scene.Load(...)` imports is
packed with raw planes, and a build rejects a pack with a run-length coded
plane with an error that names the plane and its chunk.

When a Tiled map declares `backgroundcolor`, `Scene.Load(...)` quantizes it to
the universal NES backdrop entry shared by all four background palettes.
Transparent source pixels and opaque colors that quantize to that same hardware
entry use background tone 0; a fully matching 8x8 cell therefore reuses blank
tile 0 instead of consuming CHR. Without the field, the existing weighted
palette derivation chooses the universal color.

A program without a scene boots with the empty scene's backdrop, white (`$30`),
in the universal entry and its mirror at `$3F10`.

Sprite tone 0 remains hardware transparency: it reveals the background pixel
under the sprite. It only appears as the universal backdrop where the
underlying background tile also uses tone 0; a sprite that must remain solid
over detailed terrain must spend one of its three visible colors on that color.

Native Tiled animation is supported and starts enabled.
`BackgroundAnimation.SetEnabled` freezes or resumes timeline and PPU work
without changing collision. The source timers in `background_animation.rcs` take one
tick per frame wait from every running animation of the active scene.
`Portable2DNesFrames` reads the same scene-local frame slots for packed
columns, camera refreshes and the next vertical blank. The limits are 32
animated roots per scene and 256 frame-table entries per animation. The compiler plans every frame of one
animation, and each tile that is a frame wherever it is placed, into one NES
background palette slot, quantizing with a warning when their combined colors
exceed one slot. Sparse animations write at most 32 visible
hardware tiles per transition. Dense animations on MMC3 keep stable nametable
tile IDs and switch a shared 1 KiB CHR-ROM page in VBlank. This requires all
ordinary patterns to fit below tile ID 192, at most 64 animated subcells,
power-of-two frame counts, no transparent animated subcells exposing a
background overlay, and CHR pages for the frame combinations. A scene stores
one 1 KiB page for each combination of frames its timers show, found by running
them from the start, so frame durations whose changes fall together store
fewer; a table of the scene selects the page of each combination. Every scene's
background pages, 4 for its tiles, or 3 and its animation pages, share the 256 pages
the MMC3 addresses, and a scene that does not fit is refused by name with the
pages it needs and those left.

Camera requests use word coordinates and walk toward each destination by at
most one tile crossing per axis per call, or two crossings, 16 pixels,
horizontally for a camera that keeps a lead of written columns (ADR 0015,
migration step 8). The walk goes by the order of the target and the position
read as signed words, as on the other targets (#1790); an X kept in a byte,
where the scene scrolls at most 255 pixels and does not repeat, keeps its
target from 0 to 255, a camera that streams no columns over a scene narrower
than the screen keeps its X in the signed range above (#3522), and a Y over a
scene that does not repeat keeps it in the signed range above, which is a word
unless it lies from 0 to 255 (#3601). Packed builds keep requested,
prepared, resident, and visible state separate so a camera edge is published
only after its data is ready. Mapper choice and bank restoration stay inside
the runtime.

Camera-relative AABB queries take a word world Y. Scene hit-top returns a
complete `i16` value with `-1` as no hit. When a loaded scene's flag grid fits in
1 KiB (one byte per 8x8 cell, so any single-screen 32x30 room), the build
keeps that grid resident and a tile is read through a row pointer, even when
the scene is packed for the camera. Larger scenes read collision through the
`WorldPack`. `Scene.TileKindAt(...)` samples one tile and shifts its
game-defined kind down from bits 3..7. `Scene.AabbTiles`, `Scene.AabbHitTop`
and the walk of `Scene.TouchTiles` are two entries of one routine a program
holds, which reads the rows of a box of tiles (#3925, #3753): the box entry
ends at the first row with a tile that has a flag asked, which is the hit top,
and the rows entry marks each row with a tile that has a kind, and answers the
first column of those rows' first such tiles (#4773).
`nes_cell_rows` (`nes_cell_box`) reads a flag grid's row pointer once a row,
with the scene's bank selected once a call, or a pack it cannot read directly
one tile at a time through the pack's cell lookup; a pack read directly is read
by `worldpack_collision_rows` (`worldpack_collision_box`, in fixed PRG), which
clips the box's columns to the pack once, places each row from the row above,
places a chunk's run and selects its bank only when the row enters another
chunk, and reads a metatile's id once for both of its columns. A query of an
Emberwick-sized 16x16 box over clear tiles costs about 1,463 cycles
(`AabbTilesCostTests`), and a `Scene.TouchTiles` walk over 16 tiles without a
kind about 3,700. Generic `Scene.TileFlagsAt(...)` is not supported on NES.
Gameplay response remains source policy.

`Scene.Cover()` (see the [Portable2D reference](Portable2DText.md#covering-the-scene))
works on the NES over every kind of scene (#3747, #3974). The NES has no
spare background, and a scene the camera streams fills the name tables' ring,
so the page takes the first name table and the scene is written again when it
closes. Portable2D lowers the page (`Portable2DNesScenePage`, #4890) over the
target's hardware work: rendering turned off at the top of a vertical blank
and held off until the next frame boundary's vertical blank turns it on with
the split's mask (`INesHardwarePrimitives.EmitRenderingOffInVBlank` and
`EmitHoldRenderingOff`), a fill of name-table rows and attribute bytes
(`EmitPpuSetAddress`, `EmitPpuWriteRepeated`), the scroll held at the first
name table's corner (`EmitCornerScroll`), and a frame wait's first work
(`Portable2DNesScenePage.EmitFrameWaitStart`), where the page publishes what
the state asks for and holds the scene's preparation:

- **The page** is the first name table's rows above the HUD's, shown at scroll
  (0, 0), where a run-time `Text.Print` already places its cells. The frame
  wait that finds the page asked for turns rendering off at the top of a
  vertical blank, releases the column the camera had pending and the queued
  redraws, fills those rows with tile 0 and their attribute bytes with palette
  0, the fonts' palette under the HUD's split, and rendering comes back on in
  the vertical blank that frame wait goes on to, with the page's sprites: one
  frame without a picture. The HUD's split shows its own rows throughout.
- **While the page shows**, and from the call that sends the prints to it, the
  camera takes no position (`Camera.SetPosition` and the follow do nothing),
  the frame wait prepares no column and no frame of the scene's tile
  animation, and the collected and changed cells, the camera's position and
  target and the animation's timers stay as they were. A run-time
  `Tilemap.Set` made meanwhile lands in the name tables and does not come back
  with the scene.
- **The scene comes back** with rendering off through one entry
  (`nes_scene_write`, #3996), which loops the band's column stager
  (`nes_scene_rows_stage`) and committer (`nes_scene_rows_commit`) over the
  screen's columns: each column is staged with its own cells from the reader its
  kind of scene has, its collected and changed cells and their attribute
  quadrants overlaid, and the scene's prints patched on top. The build decides
  the reader once:

  | Kind of scene | What stages each column | Frames without a picture |
  | --- | --- | --- |
  | A camera with a lead streams it: a loaded scene wider than the 64 columns of the ring, or activated scenes the camera streams, that the program scrolls sideways | `worldpack_prepare_edge` into a lead slot with its edge list and cell palettes, resetting the committed window to the screen's columns; the lead past the screen refills in the frames after | 6 in `samples/pause-screen` |
  | The plain camera streams its columns from the scene's rows in ROM | The ROM tile rows and column attribute bytes (or boot/active image attributes when uniform) into the 76-byte staging slot, with its edge list and cell palettes | 2 |
  | No camera streams it: no camera, a scene the name tables hold whole, a camera that only moves vertically | The boot or active scene's name-table image column (30 or 60 tiles and 8 or 16 attribute bytes; upper-left nametable only on uncover) into the 76-byte staging slot, with its edge list and cell palettes | 2 over two name tables, 3 over four |

  The tests hold the cover to 4 frames, the lead's uncover to 15 and the others
  to 6. The game's loop waits those frames, its music tick included. Where a
  camera covers only the rows above the HUD, the HUD's rows are left untouched.
- **A tile animation that rewrites name-table tiles** (`RewritesTiles`): the
  cells written again show the frame their source holds, so the uncover asks
  the animation commit for the runs the screen shows (the request a lead makes
  when a column with an animated cell enters the screen, #1588), and the
  vertical blank that turns rendering on writes them at the frame the others
  show, also while the animation is off.
- **The text.** The page's cells are the cells a run-time `Text.Print` keeps
  outside the HUD: internal staging beside a packed scene leaves 103 cells (see
  [Multiple Scenes](#multiple-scenes)), so a HUD of one row (64 cells) leaves 39
  internal cells; when the kept cells (or their cover copy below) overflow
  internal staging, they spill automatically into cartridge PRG-RAM
  (`$6000-$7FFF`, #4234), switching to 16-bit slot indexing past 256 cells
  (#4298).
  A print made with the cover waits for
  the page: the feed moves a cell outside the HUD only once the name table
  holds the screen the print was made for.
- **The scene's prints.** A line the scene printed outside the HUD before the
  cover comes back with it, and the page's text over the same cells does not
  (#3974): the call that sends the prints to the page copies the kept cells
  outside the HUD away, and the call that sends them back brings them home; a
  bit of a cell's flag says the scene holds a print there, and
  `nes_scene_rows_stage` patches those cells into each staged column before it
  commits. What writes a cell after the print forgets it: a
  scene activation, a run-time `Tilemap.Set`, the redraw of a cell
  `Scene.SetTile` changed or `Scene.Collect` took, and a column the camera
  brings in, for the rows the column writes (`nes_text_forget_column`, some 60
  cycles for each screen row that keeps cells up to 256 kept cells, or about 118
  past 256, where a lead prepares a column or the plain camera queues one). The
  copy takes two bytes a cell outside the
  HUD, in the RAM the kept cells live in, and is reserved only when a run-time
  `Text.Print` outside the HUD may run over the uncovered scene (#4059). When
  the kept cells and that copy together exceed internal staging, they spill
  into cartridge PRG-RAM (`$6000-$7FFF`, #4234) so the scene's prints still
  come back on uncover. A camera initialized again (`camera_restart_screen`) calls the same
  `nes_scene_write` routine after resetting the camera, so every kind of scene,
  its collected and changed cells, their palettes, and the scene's prints come
  back through one path.
- **The cost.** Three zero-page bytes: the page's state and what the first
  name table holds, Portable2D's 2-byte `scene_page` block from the top of the
  program's locals (#4892), and the target's rendering hold at `$FF`, the
  publication's code in the program's bank at each frame wait, 16 cycles of the
  vertical blank, which the frame plan counts, the shared `nametable rows routines`
  and `nes_scene_write` in fixed PRG, and the staging slot RAM listed under
  the box's band below. A program that never covers, restarts a camera, or
  writes non-lead cell palettes pays none of it and keeps its ROM.

`Scene.Cover(rows)`, the dialogue box (Portable2D, "A dialogue box"), is
Portable2D's operation `RetroSharp.Portable2D.ScenePage(state, row)` with a
row: the page over the playfield's bottom rows from that
screen row (#4013, #3996), working over every kind of scene. The first name
table is the scene's ring, so the box's cells are the scene's own under the
camera (or fixed screen), and a band of the scene's rows (below) writes them, a
column a vertical blank, with the display on:

- **Opening.** The frame wait that finds a box asked for over the scene
  starts the band at the box's row: from the pair of ring rows that holds it,
  the attribute bytes' block, to the playfield's bottom (plus one row under a
  camera that scrolls vertically, which shows a row below in part). A write
  queued before lands first: each vertical blank drains the tilemap queue
  before the band's column, and the collected and changed cells' queue drains
  whole in the first, whose column holds those cells already. Each frame wait
  stages the band's next column blank, tile 0 with the attribute bits of its
  pairs cleared to palette 0, the fonts', and the vertical blank writes its
  rows and only the attribute bytes those rows overlap (#4531). After the 33 screen columns (32 without a
  horizontal camera) the name table holds the box, and the prints the page took
  land in it: the feed places a cell at the ring cell the screen shows at the
  screen cell named, and writes nothing above the box.
- **Closing, or another row.** The band starts again at the box's first row
  with the scene's own columns, the collected and changed cells, their
  palettes, and the scene's prints laid over them. Another row asked for, or
  the same row after `Scene.Uncover(); Scene.Cover(rows)`, first gives the
  scene's rows back, or blanks the box again, and the box then opens. The
  whole page asked for over a box drops the box at once, even while its band
  is still being written (#4167), and its publication drops the band's
  remaining columns, blanks the first name table, and on uncover writes the
  screen's columns, every row of them, again.
- **The camera** stands while the band is written, and a step of the game runs
  on every frame. A scene activation and a camera initialized again drop the
  box with the band; after a restart the box opens again and its text lands
  again.
- **The text.** The box's lines are the page's kept cells, as above: beside a
  one-row HUD a packed scene leaves 39 internal cells before spilling to
  cartridge PRG-RAM.
- **The state.** Beside the page's three bytes, the row the last call gave
  and the box's first row the name tables hold or are being written for (0:
  none), Portable2D's 2-byte `scene_page_band` block in the work RAM.
- **The cost.** The band's routines, the place routine of the box's prints
  and the publication's steps; the vertical blank pays a column of the band
  (below). A program whose cover names no row pays none of it.

`Scene.Cover(rows, hud: true)` (Portable2D, "A box over the HUD") covers the
HUD's rows too (#4283, #4293), both where they are the first name table's last
rows and under a camera that scrolls the map where the HUD shows through the
MMC3 split:

- **The page and the box** take the screen's rows down to the last: the whole
  page blanks the first name table's rows down to row 29 with their attribute
  bytes in its frame without a picture, and a box runs its band to the screen's
  last row (plus the partial row under it when the camera scrolls vertically).
  A byte after the kept cells' cursor, `HudPage`, says whether the page holds
  those rows, 0 the HUD or 4 the page; the publication that writes them sets
  it. Under a split (`NesScrollSchedule`), the split's scanline interrupt is
  suppressed only while `HudPage` is nonzero and the page or opened box is
  shown (`scene page.Shown` bit 0 set, which the split reads through
  `NesMachineExtension.FirstNameTableShownFlag`), so a box's opening and closing
  bands keep the HUD visible instead of flashing map rows below the playfield
  (when `HidesTop` is active over a short scene centered above row 0, the
  top-hiding interrupt still runs for a box and skips arming the HUD split).
- **The text.** The kept cells hold a copy of the HUD's for the page
  (`SdkKeptCells.PageHudFirst`), whose slots map to the first name table's
  screen cells while the HUD's slots map to the HUD's own rows (the first name
  table's last rows without a split, or the split's rows under a split): a
  run-time `Text.Print` at a HUD row writes the copy while the page takes the
  prints and covers the HUD, through a test of the state at a constant position
  and `nes_text_at_page` at a run-time one. `Hud.Print` writes the HUD's cells,
  which the feed holds while `HudPage` is set. The copy doubles the HUD's
  cells: a HUD of two rows and the cropped row below keeps 96 and its copy 96
  more. Up to 256 kept cells use an 8-bit `Cursor` and direct `abs,X` indexing
  (leaving 102 internal cells beside a packed scene's staging because `HudPage`
  takes a byte of the 103's room); past 256 kept cells, the NES switches
  automatically to a 2-byte cursor and 16-bit slot indexing (#4298), so there is
  no 256-cell ceiling; cell name-table addresses are computed from the row
  tables and split HUD runs rather than stored in per-cell fixed-PRG tables
  (#4531). Programs needing more than internal staging (such as a
  1-row or 2-row HUD with its copy, or a dialogue box over a 2-row HUD with
  `AIBark`) automatically spill into cartridge PRG-RAM (`$6000-$7FFF`, #4234).
- **The HUD comes back** whole when the page goes: without a split,
  `nes_scene_write` writes the HUD's rows too, each staged column's HUD rows
  laid over with the HUD's kept cells; under a split, `nes_scene_write`
  restores the split's rows from the HUD's kept cells (`nes_page_write_hud`, in
  one or two runs if the split crosses from `$2000` into `$2800`) before
  clearing `HudPage` so the split resumes intact even when a whole page or box
  overlapped the split's ring rows. A closing box patches the HUD's kept cells
  into the staged column's HUD rows (for columns 0..31 under a split at column
  0, and without touching left-nametable scene rows when the split sits in the
  right name tables); any `hud: false` box's opening band under a column-0
  split likewise keeps the split's rows intact so they never take the box's
  blank, whether or not the program also covers the HUD. A page
  that turns from covering the HUD's rows to leaving them writes the HUD's
  cells back (`nes_page_write_hud`), and one that turns the other way blanks
  them.
- **A scene requested** from under such a page: the activation leaves the
  HUD's rows as they are, so the HUD's kept cells come back through the feed
  over the new scene's first frames (#4294).

A box's band (`Scene.Cover(rows)`, above) writes the scene's screen rows again
over every kind of scene (#3983, #3996), with the display on. The NES streams
no rows: the scene's rows stand at fixed rows of the name tables' ring, so the
band comes back a column at a time:

- **A column a vertical blank.** The publication keeps the band's first ring
  row, its count and the next column in the four bytes of Portable2D's
  `scene_rows` block, and without a packed camera the staged column's
  name-table column in a fifth. Each frame wait that finds the band
  stages the next column in `nes_scene_rows_stage` (for a lead, in one of the
  lead's slots instead of the lead's fill; for the plain camera or a fixed
  scene, in the 76-byte staging slot), with its collected and changed cells,
  their attribute quadrants, and the scene's prints overlaid, and the next
  vertical blank commits the band's rows of that column and its attribute bytes
  in one or two runs where the band crosses the ring's end. The rows are the
  screen's, where the picture shows them: over a scene that moves down by the
  row the bottom overscan crops, a row lower in the ring. A horizontal camera
  writes 33 columns (33 frame waits; a column outside a lead's scenes is
  skipped); a scene without a horizontal camera writes 32 columns (32 frame
  waits). The camera takes no step until the last column is written, and a step
  of the game runs on every frame.
- **What a band costs for each kind of scene.** Every kind shares the same
  vertical-blank cost model (`NesFramePlan`, #4047, #4531):
  `574 + 17 * rows` cycles (`601 + 22 * rows` when the column payload or
  attribute groups start at a non-zero stream row) plus `46` cycles per
  attribute group the band's rows can overlap (`MaxBandAttributeGroups`, up to
  8 bytes over two nametables or 16 over four; at most 4 groups for a 9-row
  dialogue band), budgeted for the most rows the program's box writes (a box
  of `r` rows writes `r + 2`, or `r + Hud.Rows + 3` when `hud: true`, one whose
  rows are computed at run time counted as the playfield's rows less one).
  A band whose column does not fit the video-safe window beside the frame's
  fixed work is a build error that names it and says to cover fewer rows. In
  RAM, PRG and frame waits:

  | Kind of scene | RAM | Staging and commit | Frame waits |
  | --- | --- | --- | --- |
  | Camera with a lead (`Lead`) | 4 bytes (`scene_rows`); reuses the lead's two edge slots | `worldpack_prepare_edge` + band-only attribute loop (`SceneRowsAttr*` tables); `nametable rows routines` in fixed PRG | 33 |
  | Plain camera (`PlainColumns`) | 5 bytes (`scene_rows`) + 76-byte column slot (`column_slot`, from the start of a page) | ROM tile rows + column attribute rows (or image attributes) + edge list / cell palettes; band-only attribute loop in fixed PRG | 33 |
  | No camera / fixed / vertical-only (`Image`) | 5 bytes (`scene_rows`; 4 when packed) + 76-byte column slot (`column_slot`, or reuses slot 0 when packed) | Boot or active scene name-table image column (upper nametable only when band stays in rows 0-29) + edge list / cell palettes; band-only attribute loop in fixed PRG | 32 (33 with horizontal camera) |

  A program that never covers, never restarts a camera, and never writes
  non-lead cell palettes pays none of it and keeps its ROM.
- **What drops it.** A scene activation, a camera initialized again, and the
  whole spare page's publication (whose uncover writes the scene whole) drop a
  band still being written.

`Scene.Collect` (see the [Portable2D reference](Portable2DScenes.md#collectibles))
keeps its state in three of Portable2D's [library RAM blocks](#library-ram-blocks),
136 bytes in all. These are `collectibles`, 32 bytes of bits,
`tile_change_scratch`, 27 bytes, and `redraw_queue`, a queue of 5 name-table writes (4 tiles and a changed cell's
attribute), each stamped with the camera's
tile column, or beside a lead with its own column's low byte, and two edge lists
of 8 writes. With `Scene.SetTile`'s `tile_changes` after them, they take the
first runs of work RAM that hold them, from page 3's free bytes on, never the
selected tiles the Tiled animation writes, so the plain camera, the packed
camera and a packed scene without a camera all keep them (#1504). Without a camera a packed scene
reads its collision flags only from the resident grid of a scene of at most
1024 cells of 8x8 (any single-screen room), so `Scene.Collect` and
`Scene.SetTile` in a larger packed scene without a camera fail with a
diagnostic naming that limit. A CHR-bank animation and a scene without
animation never touch those bytes; in a program that collects or sets tiles,
an animation that rewrites runs selects its current tiles in the first 30 of
them (5 with runtime `Tilemap.Set`), and under the packed camera its
visibility flags too, one per run, so a program whose animation needs more is
refused. Columns are words, so a scene may be wider than 256 columns of 8x8
cells, as runner-lift's 320 are. Its routines and tables are fixed-resident.

The frame boundary drains the queue, at most 320 cycles, before the scroll is
restored: under the plain camera and a packed camera without a static band on
a frame whose camera commits no edge, under a static band's packed camera as its
vertical blank's order above says, so a collected or changed tile on screen is
redrawn within 5 frames that commit no animation even while the camera has a
column ready on every frame. It drops a write whose column
the camera has since scrolled more than 30 columns past. A packed camera has no
drift rule of its own: it either keeps a lead, whose stage decides, or never
moves horizontally. Beside a static band's lead the drop rule follows the
committed window instead: before the frame wait the stage flags each queued write whose column
the window no longer holds, or whose attribute block the column the vertical
blank commits beside the drain repaints from another scene block, and the drain
skips flagged writes; a write whose column left the window stays dropped, even
when the column comes back, since its prepare drew the cell. However fast the camera runs while the drain waits, a
write never reaches a ring column that holds, or is about to hold, another
scene column; the next prepare of such a column writes the cell from its edge
list. Under the plain camera, in a program that collects or sets tiles,
a column the camera queued is built in RAM before each vertical blank that may
commit it (`nes_camera_stage_column`, #4717): its tiles from the scene's rows
in ROM into the 76-byte column slot (`column_slot`), then its collected cells from
its edge list, which a cell collected while the column waits joins and which
goes free there, then its changed cells from the change list, and its
attribute bytes where cells write palettes. The stage runs before the frame
boundary of each frame wait and, in a program that never waits for a frame,
before the vertical blank `Camera.Apply` waits for. The commit copies the
slot, 8 cycles a tile, and writes the attributes; the build prices it as emitted
(`NesRawColumnCommit.StagedTiles`) and checks it, or the drain, against the
video-safe window beside the frame's other work. A program that changes no
tile commits its columns straight from ROM. The packed camera fills a column's edge list when it has
prepared the column, and the frame boundary writes the list into the prepared
column on the main thread before it waits for the vertical blank, so the column
commit carries the collected cells and spends no more of the vertical blank;
the list goes free after the commit. The build checks the costliest work a frame
can take: the column commit, the animation commit or the drain, and for a static
band the pairs and the second column that fit. A queued write reaches a column the packed
camera has committed that the screen shows; a write to a column of the lead or
behind the screen trims the window instead. Each activation
clears the bits, and a collect takes nothing while an activation is pending,
as on every target (#1694), since the old scene stays active until the commit
(#1515). A replacement drawn with another background palette than its
collectible writes its palette as a changed cell does (see `Scene.SetTile`
below, #4002, #3996): the queue takes the quadrant after the cell's tiles, and
each staged column of any scene kind (lead, plain camera, or fixed image) takes
the palettes of the collected cells of its 32-pixel block, read from their bits,
before the changed cells'. Such a collectible is a 16x16 cell on the attribute
grid (even `retrosharpStreamY`); off that grid the build stops, naming the kind
and both palettes. A scene
may animate its collectible tiles: the animation commit, which rewrites each
animated run, checks the bit of every collectible cell in a run and writes the
replacement's tile for a collected one, at most 12 cycles more per such cell,
and a frame that commits animation leaves the queue to the next one, so the
window holds the larger of the two. A replacement whose animation the NES draws
by rewriting runs is refused, since a collected cell shows its first frame; an
animation drawn by switching CHR banks animates a collected cell as it animates
the replacement. In a scene at most 30 rows tall whose rows start below row 0,
a collected cell at background row 30 or below is redrawn in the lower
four-screen name tables (#1615). A scene the camera scrolls vertically is
collected under vertical scroll too, since the camera holds it whole and streams
no row, and each streamed column redraws the rows the camera holds (#1520). The
height limit is the camera's own, not a collectibles one: 60 rows, the
four-screen name tables' height, whether or not the camera also scrolls
sideways, also in a program that activates scenes the camera streams (#3328). A scene that repeats vertically
fails with a diagnostic. The capacity report shows the bits as its `collectibles` resource.

`Scene.SetTile` (see the [Portable2D reference](Portable2DScenes.md#changing-tiles))
keeps its 25 changes and their count, in order of row, then column (#4125),
and four bytes of scratch in the 80 bytes of
Portable2D's `tile_changes` block, beside `Scene.Collect`'s three, which a
program that only sets tiles reserves too: it shares their queue, edge lists
and scratch; the rest of its scratch reuses
collectible scratch bytes no routine holds at the same time. A change redraws
its cell's tiles through `Scene.Collect`'s enqueue, by an entry that joins no
edge list. A column a camera has prepared, the packed camera's in its slots and
the plain camera's in the column slot, takes its changed cells from
the change list itself, on the main thread before each frame wait
(`nes_settile_patch`, #4714, #4717): no edge list holds a changed tile, one
authored column holds any number of the 25 changes, a cell that changes again
while its column waits for its commit shows its latest tile, and the walk of
the list, about 30 cycles a change and 50 a tile written, runs once a frame for
each column that waits. A change that would put more than the
queue's 4 writes in a frame (one 16x16 cell) answers `false` too, and so does
one made while a scene activation is under way, as on every target (#1694):
the NES clears the changes in `Scene.BeginActivate`, so a change made before
the copy ends would otherwise reach the new scene. The [SDK walk](WorldCoordinateCollisionContract.md#changed-cells-scenesettile)
uses the NES map reader for the gaps between changes. In a scene drawn with more than one background palette, its
cells and the tiles `Scene.SetTile` draws, a changed 16x16 cell whose rows start
on an even name-table row is a quadrant of an attribute byte, and its change
writes the quadrant with its tile's palette (#3709, #3996): the queue takes a
fifth write beside the cell's four tiles, which the vertical blank reads back
and writes with that quadrant set, at most 120 cycles, and each column staged
for a commit or scene rewrite (under a lead, the plain camera, or a fixed scene)
takes the changed cells' palettes of its 32-pixel block into its attribute
bytes, on the main thread, so a column streamed back in, written by a band, or
uncovered writes them too. A scene drawn with more than one background palette
changes only 16x16 cells on that attribute grid (even `retrosharpStreamY`);
elsewhere the build stops at the call, naming the map and the tile. A scene whose tiles change has no background
tile animation that rewrites runs, which would draw over a changed cell; an
animation that switches CHR banks leaves the name tables alone. The packed camera writes the changes into the columns it prepares, as it does collected tiles (#1504, #4714);
a scene that repeats vertically fails with a diagnostic; a
scene the camera scrolls vertically changes tiles within the camera's own height
limit (60 rows, the four-screen name tables' height; #1520, #2289). The
capacity report's `tile-changes` resource counts the tiles the program names.

A scene declared with `Scene.RepeatVertically()` (see the
[Portable2D reference](Portable2DScenes.md#repeating-scenes)) uses the
four-screen surface `Scene.Map` already fills with the scene's rows in turn: its
height must divide the 60 rows (1, 2, 3, 4, 5, 6, 10, 12, 15, 20, 30 or 60), so
the surface holds whole copies and no row ever streams. The camera's tile row
counts round the 60 rows, the camera Y is a full word that `Sprite.DrawWorld`
reads with its high byte, and the vertical walk goes the shorter way round.
Camera queries take the signed tile rows from the camera's top tile to the
world Y, add the camera's tile row and reduce it modulo the height. A height
that does not divide 60, a scene wider than 64 columns, or than 32 when the
camera never moves vertically (whose columns would stream), a packed `Scene.Load` scene or an activated one fails with a
diagnostic.

`Scene.Strip` (see the [Portable2D reference](Portable2DScenes.md#scene-strips))
composes a scene 32 columns wide, the screen's width, from its image and lowers
it like a `Scene.Load` map that repeats vertically, so its height must divide
the 60 four-screen rows. The mirrored end border becomes CHR tiles of its own,
since background tiles cannot flip. Its palettes come from the image as for any
image scene: more than four colors in a tile or two palettes in one 16x16
attribute quadrant, such as a border edge that is not 16-pixel aligned, are
quantized with a warning. `Viewport.Left` is 0: the PPU shows the leftmost
background column.

## Multiple Scenes

Typed scenes retain independent NES descriptors and CHR page sets. The cells a
run-time `Text.Print` keeps (`Portable2DNesTextCells`) are Portable2D's
`text_cells` RAM block (#4886): in work RAM when the bytes the 616-byte
WorldPack staging limit leaves past the `world_pack_staging` or `column_slot`
block the program reserves hold it (103 cells beside a packed scene's 408-byte
staging, #3293); otherwise in MMC3's 8 KiB cartridge PRG-RAM, at the bottom of
the user storage, switching from 8-bit `abs,X` indexing to 16-bit slot pointers
past 256 cells with no 256-cell ceiling (#4234, #4298). The scroll split reads
whether the background page covers its rows from the block's flag
(`NesMachineExtension.SplitRowsCoveredFlag`). The
glyphs of a `Text.Print` in a program whose scenes number their own tiles take
background tiles 6 to 5 + G in every scene's CHR set, which holds a copy of
them, and each scene numbers its own tiles from 6 + G: a scene and the glyphs
share 250 tiles, or 186 below tile 192 when it animates through CHR pages, and
one with no room left beside them fails naming the font, its glyphs and the
scene.
`Scene.BeginActivate` starts or restarts a pending selection, and the next NMI
blanks rendering at the top of the vertical blank, before any upload (#3454).
A program that activates scenes boots with rendering off, as a follow program
does (#2370): its first frame wait turns rendering on, unless an activation or a
follow claimed the boot's hold first, so an activation at start shows no picture
before its scene. Each `Scene.AdvanceActivation` performs bounded work; `true` is
returned only after background, palette, camera, animation and active identity
commit atomically, with the OAM and its shadow emptied before rendering resumes.
The NES scene loop checks `WorldPrepared` before `WorldCommit`. An unfinished
chunk and a complete transfer awaiting the NMI both return false from the
step. Keeping the decision in the scene loop preserves the generated bytes
of manual loops that test `Scene.AdvanceActivation()` before each wait. With screen effects the SDK has already staged the
requested scene's ROM colors at the current level in the write shadow. The
commit NMI uploads that shadow before rendering resumes. With raw palette
writes alone, transfer preparation fills the shadow from the scene descriptor.
Once automatic camera follow is registered the commit NMI leaves rendering off: the follow
moves the camera to its target unseen, placing a far entry's camera on the target's
column, where the fill writes the screen, and turns rendering on right after a later
NMI, inside the vertical blank, with the scroll its last camera frame captured
(#1507, #1566, #1509, #3429). Such an activation writes its nametable image from the
program, 32 chunks a call, while rendering is off, instead of one chunk an NMI.
A change of scene then takes 7 to 11 frames in samples/top-down-rooms, and up to
14 into a far place of a scene wider than the nametables
(docs/SceneActivation.md, "NES Runtime Adapter").

Scenes that fit the resident 64x30 surface with one shape, or that no camera
scrolls, upload their whole nametables and never stream. When the camera scrolls
wider or taller scenes, or scenes of different shapes, the build pads each
scene's `WorldPack` with empty cells to the widest and tallest scene's shape and
gives each a pack of its own in its own PRG banks. All packed scenes share the
single pinned R7 bank (bank 1) for uniform `WorldPack` lookup tables, resident
audio, and resident routines; each scene's variable column attributes,
straddling visual plane copies, and column animation tables are bin-packed into
shared R6 banks alongside activation descriptors, and scene activation updates
the active scene's pack-bank table and table pointers in RAM without switching
R7, at the same cost whatever the number of scenes (#2267, #4572). Past its right edge a streamed scene
counts round at its own width, in the picture and in the box queries. Each scene keeps the limits it would
have as the program's only scene, over the common shape: one stream row, the
nametables' rows below it, at most 60 rows (#2289), one tile size, and no background layer under a smaller
scene's padding. Streamed scenes animate their background through CHR pages or, when
few cells animate, by rewriting nametable tiles, each its own (#2292, #2310). They collect
and change tiles as one streamed scene does (#3328): `Scene.Collect`,
`Scene.SetTile` and `Scene.TileKindAt` read the cells of the common shape, where a
smaller scene's padding carries no flag, and `Scene.SetTile` changes nothing past
the active scene's own edges, answering `false` there. Each
background working set fits 256 tiles, one descriptor cannot cross an 8 KiB R6
bank, and at most 255 scenes and 32 animation definitions per scene are accepted.
Activation does not expose mapper details or advance
audio/gameplay. See `SceneActivation.md`, "NES Runtime Adapter".

## HUD

A program's HUD (`Hud.Print`, see `docs/Portable2DText.md`) is the screen's
last rows above row 29, 8 lines each: a HUD of N rows covers rows 29 − N to 28
(#3477). Row 29, lines 232 to 239, falls in the bottom overscan that many
televisions and emulators crop, where a coin count printed there was lost; the
HUD keeps it as its blank background, one more row of its kept cells, so it
shows neither text nor the playfield. The HUD's rows and that row are kept
cells, 32 a row (spilling to cartridge PRG-RAM when they overflow internal
staging, 103 cells beside a packed scene's staging): a HUD must leave at least
one playfield row above row 29 (at most 28 HUD rows), and a taller HUD stops
the build at the `Hud.Print` that names its last row, whether or not anything
calls it (#4228). `Viewport.Height`, the camera's limits
and the split's line leave it out with the HUD's rows
(`Target2DCapabilities.CroppedBottomRows`). Under a camera that does not
scroll the map the HUD's rows are background rows. Under a camera that scrolls the map
(#1226) they are a split of the screen: from the HUD's first line the picture
shows, at scroll X 0, name-table cells the scenes leave, so the camera's
columns and rows never reach them.

- **The rows.** The build uses four-screen name tables (64x60 cells) and
  records the rows and columns the scenes take, those their maps seed and,
  for columns, the widest scene's. Under a camera that never moves
  horizontally (every `Camera.SetPosition` has X 0), which shows the left
  name tables only, a loaded scene is seeded in those 32 columns, and
  when none is wider and none has a background layer (which takes all 64)
  the HUD's rows are the right name tables' from their first row,
  whatever the scenes' height: a scene that repeats vertically
  (`Scene.Strip`, `Scene.RepeatVertically`) fills all 60 rows of the left
  ones. Otherwise the HUD's rows start at the first row past the scenes'
  that starts a block of 4 rows (rows 0, 4, … 28 of each name table), so no
  attribute byte the camera writes reaches them, and past the rows above the
  HUD's line, which a camera at Y 0 shows below a shorter scene, so the
  screen shows them only on the HUD's rows. A scene shorter than the
  playfield under such a split is centred vertically all the same: a start
  above the blank rows left past the split's last row would show the split's
  rows at the top of the picture, so those lines show the backdrop until an
  earlier interrupt of the counter turns the background on at the scene's
  first line (#3701, #3716, #4096), beside a 58-row scene whose 1-row HUD
  split takes rows 58 and 59 too. The HUD's rows hold tile 0 and palette 0
  from the boot's upload. Scenes that leave
  neither, such as
  one 60 rows tall under a camera that moves horizontally, stop the build at
  the `Hud.Print` that names the HUD's last row, saying the rows and columns
  the scenes take, how tall they may be, and that a camera whose X stays 0
  over scenes at most 32 columns wide without a background layer leaves the
  right name tables.
- **The split.** The MMC3's scanline counter, which the build takes for it
  (a mapper-0 program is promoted). The vertical blank arms the counter so
  its interrupt comes near dot 260 of the line two before the HUD's, where
  FCEUmm's counter, which clocks once a line at dot 266, comes too (#4087).
  The interrupt, once a frame, acknowledges and turns the counter off, and
  writes the HUD's scroll so its last two writes land in the horizontal
  blank (dots 257-320) of the line before the HUD. The NMI, on in such a
  program, writes the frame's scroll back before it arms the counter, so a
  frame whose game step runs late starts from the camera too, whatever line
  an emulator's counter clocks last (#3990). In a program whose starts show
  the split's rows above row 0 (above), each write that keeps a scroll also
  keeps the lines it shows above row 0, from its name tables and Y; while
  there are any, the counter is armed for an interrupt two lines before row
  0's first instead, which writes PPUMASK in the horizontal blank before it
  with the split's timing and arms the split's own. The NMI starts the next
  picture with the background off once this one rendered, the frame's scroll
  write sets the mask for the scroll it keeps, so a camera that crosses row 0
  changes it in that picture, and every write that turns rendering on does so
  too (#4096).
- **The cost.** The build report's `hud` gives the screen rows, the line, the
  name-table rows and the CPU cycles the split takes a frame; the frame
  plan prices the NMI's restore, the arming and the kept scroll in the
  vertical blank.

Under a split, every scene's background palette 0 keeps the colors of the
fonts the HUD prints, before the scene's own art (#3478, see the text section
of `docs/Portable2DText.md`), and the build names the shades the scene merged
for them. The HUD's cells, whatever the camera, go through the tilemap queue at the
frame boundaries, as a run-time `Text.Print`'s do. A scene activation writes
the scene's name-table image but the HUD's rows, which keep what they show, so
the HUD shows from the new scene's first picture (#4097); a print made while
the activation runs shows once the new scene does. A `Tilemap.Set` in
the HUD's rows under a split writes behind the HUD.

## Layers At Another Speed

A map's [layers](Portable2DScenes.md#tiled-layers) on rows of their own move
across at their own parallax factor, as bands of the one background, in a scene
of at most 64 columns under a camera that never moves down. The MMC3's interrupt
gives the PPU another position from the first line of each band, whether the
scene is the only one or the program activates others, with a HUD or without it.
The name tables hold each scene whole, so no band streams a column. Past the
scene's own columns a band shows the backdrop, and its animated tiles are
written whether or not the screen shows them.

These layers are drawn with the scene, and the build warns of them:

- one that shares rows with another: there is no plane behind the background;
- one with a vertical factor other than 1, and every one under a camera that
  moves vertically: a band keeps its lines;
- every one in a program with a scene of more than 64 columns, whose columns the
  name tables take in turn (#489);
- one whose position leaves the name tables' 64 columns somewhere in the
  camera's range: the picture would show both of its ends. A camera the game
  places with `Camera.SetPosition` may go past the scene's ends as far as the
  name tables do, and one that follows a target stays over the scene;
- every one in a scene that repeats vertically, or that `Scene.Cover(rows: n)`
  covers in part;
- one that the frame has no time left for.

`NesScrollSchedule` holds every change of scroll down the picture: the lines
above a short scene, the bands and the HUD's split, which go through the one
interrupt handler. A program with a HUD alone has its one event in the
handler's code. With bands the events are a list in RAM: the line count, the name
table, the row and the column of each. The camera places the bands when it
moves, in the one of two lists that the picture does not show, and the frame's
scroll write takes that list, so a step that misses its frame leaves the last
picture whole. Each interrupt comes two lines before its event, points the
counter at the next one and ends its two last writes in the horizontal blank
(dots 257-320) of the line before the event. Bands lie on rows of 8 lines, so two events
are never closer than the interrupt takes. A page shows the list without bands,
and a scene's activation stages the new scene's.

The camera's step and the bands must fit in the frame's 29,780 cycles together:

| Work | Cycles |
| --- | ---: |
| The step without bands | 1,800 |
| The first band: the list, and its start in the vertical blank | 330, 390 beside a HUD's split |
| Each band that moves | 1,430 at the most, by its factor |
| Each line where the speed changes | 202 |

The bands take 34 bytes of RAM, 49 beside a HUD's split, 10 more for each line where the speed changes
and 2 for each band, and a program with them takes the MMC3, as one with a split does.
One whose layers all move as the scene takes neither.

## Audio

Portable2D's NES machine extension (`RetroSharp.Sdk.Portable2D.NES`) plays the
audio: it compiles the music and sound effects, submits their data to the link,
links banked music into R7 banks and emits the player. The target knows no
audio: it offers the link's placement kinds, the R7 window
(`NesR7Window`), the MMC3 R7 select and its shadow.

NES plays VGM/VGZ 2A03 logs natively, and otherwise converts another supported
variant (`.gb`, `.sms`, or an unsuffixed log of those chips, tried in `.nes`,
unsuffixed, `.gb`, `.sms` order) on the fly through `SoulConverter` (ADR 0006),
reporting provenance, skipped silent logs, and conversion losses as `RS2007`
warnings. BGM and SFX may use pulse, triangle, noise, DMC/DPCM, `$4015`, and
`$4017`; expansion audio is outside v1. An SFX temporarily owns every voice its
trace starts while the voice's control is audible, or makes audible after
starting it (a write to `$4003`, `$4007`, `$400B` or `$400F` not kept muted at
constant volume 0 / triangle linear reload 0, or a configured DMC sample),
while BGM timing continues; writes to voices it only sets up or triggers while
muted are dropped. It then releases those voices without restoring a stale
note; a later BGM trigger reapplies its voice setup and may use them again
without inheriting SFX register state. A standalone effect may also own
`$4017`; with active BGM that global frame state remains music-owned.
`Sfx.Stop()` reuses natural completion's terminal path: it is a 7-cycle
inactive check or at most 100 CPU cycles to release the effect's channel mask
and leave coherent enable state. This bound excludes later `Audio.Update()`
asset playback and adds no scope-owned runtime state. Compiled trace details
live in `NesApuTraceFormat.md`.

## Cartridge Profiles

A program that calls the cartridge RAM's hardware work (`battery_ram_out`,
`battery_ram_in`, `battery_ram_read`, `battery_ram_write`;
`docs/ArchitectureOverview.md`, "Target Intrinsics"), as Portable2D's `Save`
does, links on the MMC3 whatever its size, with 8 KiB of battery-backed
PRG-RAM at `$6000-$7FFF`: mapper 0 has no PRG-RAM, so the selector promotes it
(`NesLinkConstraint.Mapper0BatteryRam`), and for a Save-only build the iNES 1.0
header's flags 6 are `$4A` (mapper 4 with four-screen nametables and the
battery bit). When user storage or a library's RAM block overflows internal 2 KiB RAM,
the selector likewise promotes automatically to MMC3 with 8 KiB PRG-RAM
(`NesLinkConstraint.InternalUserRam`, #4234)
and emits a NES 2.0 header (`rom[7] = $08`): without `Save`, flags 6 are `$48`
(battery bit clear) and byte 10 is `$07` (8 KiB volatile PRG-RAM, so emulators
create no empty `.sav` file); with `Save`, flags 6 are `$4A` (battery bit set)
and byte 10 is `$70` (8 KiB battery-backed PRG-NVRAM). That is a constraint
of the target: its MMC3 always has four-screen nametables, and with PRG-RAM the
header describes no stock Nintendo board (TVROM has no PRG-RAM, TKROM no
four-screen VRAM). Emulators and flash cartridges run it, and keep battery-backed
PRG-RAM in a `.sav` file beside the ROM. Any program that fits internal 2 KiB
RAM and never saves keeps its cartridge and its ROM byte for byte. The build
report's `batteryRam` section names the cartridge, why the build selected it,
and each storage the program copies to or from `Save`; when volatile PRG-RAM is
active, the build report also includes a `prgRam` section (`cartridge`,
`bytes`, `batteryBacked`, `reason`, `regions`), `--runtime-abi-out` /
`--symbols-out` expose `PrgRam.Save`, `PrgRam.UserStorage`, and
each library block there as `PrgRam.<library>.<block>` (such as
`PrgRam.RetroSharp.Portable2D.text_cells`), and `SdkPluginLinkedOutput.Regions` exposes both `RAM`
(`$0000`, 2 KiB) and `PRG-RAM` (`$6000`, 8 KiB).

PRG-RAM protection (`$A001`) and `$6000-$7FFF` partitioning follow three modes:

- **Save-only (`HasBatteryRam && !HasVolatilePrgRam`)**: unchanged. All 8 KiB
  (`$6000-$7FFF`) belong to `Save` (two 4 KiB copies). The MMC3 bootstrap
  writes `0` to `$A001`, and only the four `NesBatteryRam` routines enable it
  (`$80` writable for a store, `$C0` write-protected for a load) and disable it
  (`0`) before returning. They form a resident unit placed in the pinned R7
  bank (or fixed PRG when full), copying at 18 CPU cycles a byte without
  masking interrupts; the NMI handler touches neither `$A001` nor the RAM.
- **Volatile-only (`HasVolatilePrgRam && !HasBatteryRam`)**: `$6000-$7FFF` holds
  the library blocks that spilled there (such as `text_cells`), then
  `user-storage` (up to 8,192 B in all). The MMC3
  bootstrap writes `$80` to `$A001` and leaves PRG-RAM enabled so main-thread
  code and NMI handlers read/write without races; boot zeroes `$6000-$7FFF`.
- **Coexistence (`HasBatteryRam && HasVolatilePrgRam`)**: `$6000-$67FF` (2 KiB:
  Copy 1 at `$6000-$63FF`, Copy 2 at `$6400-$67FF`, 1 KiB per copy, enforced at
  compile time with `RS3302`) is reserved for battery-backed `Save`; `$6800-$7FFF`
  holds the spilled library blocks, then `user-storage` (up to 6,144 B in all). The MMC3 bootstrap writes `$80` to `$A001` and
  leaves PRG-RAM enabled (so `Save.Load` destinations in PRG-RAM and NMI handlers
  never race or fail write-protection); boot zeroes only `$6800-$7FFF`,
  preserving `$6000-$67FF` across resets and power cycles.

`NesTestCpu` models the 8 KiB PRG-RAM on any MMC3 image whose header sets the
battery bit or declares NES 2.0 volatile PRG-RAM: it powers on enabled and
writable, the worst case a board allows, honours `$A001` (a disabled read is
open bus, a refused write changes nothing), returns `Battery == null` when the
battery bit is clear, and hands a cartridge's battery to the machine that
powers on next (`Battery`) when the battery bit is set, which is how
`NesSaveTests` and `NesPrgRamTests` switch the console off and on.

Mapper 0 is preserved for images that fit. MMC3 profiles reserve world/data
banks before executable banks, keep startup, subroutines, handlers, DPCM,
vectors, and banking helpers fixed, and use veneers kept in the program banks for cross-bank
control flow. A loop in the per-frame unit that would straddle a cut between
program banks, and fits in one, starts a fresh bank instead, so its passes run
without veneers (#1277), as long as the program still fits the fewest banks
its code needs in order. Board capacity grows automatically when required. Public source,
manifests, the portable SDK, and runtime ABI expose none of these decisions.

## What the build publishes about the screen

For a tool that places an emulator's frame in the scene, such as the AI host's `look`
([AIMcpServer.md](AIMcpServer.md#the-consoles-frame)), the NES extension of Portable2D publishes where its runtime keeps
what the frame does not say (`NesScreenPublication`), which an SDK plugin writes into its sidecar
(the AI plugin, as the manifest's `screen`). It adds nothing to the ROM or RAM, and every RAM leaf
lives in internal 2 KiB `RAM` (`$0000-$07FF`).

- `Screen.Camera`: `x` and `y`, the scene's pixel the screen's top-left pixel shows, and the
  constants `overscanTop = 8` and `overscanBottom = 8`, the 8 NTSC overscan lines above and below
  that cores such as FCEUmm crop by default (`256x224`, alongside full `256x240` frames). Under a
  packed scrolling camera, `x` and `y` are the contiguous `i16` visible camera words
  (`VisibleCameraXLow`, `VisibleCameraYLow`), which also hold the negative centred origin of scenes
  smaller than the screen. Under an unpacked camera, each axis is a `u8` when it fits a byte or a
  split `u8` + signed `i8` (`xHigh`/`yHigh`) when its high byte lives in page 3. Without movement on
  an axis, it is a constant (0, or the centred image start in pixels, plus any 8-pixel bottom
  overscan inset), or `startColumn` (`i8` in 8-pixel cells, the `world_activation` block's `StartColumn`) when
  scenes without a horizontal camera vary in width; a moving vertical camera with a bottom overscan
  inset also publishes `offsetY = 8`.
- `Screen.PageBand`, published by Portable2D in a program that covers its scene (`Scene.Cover`): `shown` (`u8` at
  `scene page.Shown`), not zero while the name tables hold a page or box (or are opening or
  closing one), and, in a program whose page shows over a band of rows (`Scene.Cover(rows)` with
  `hud: false` or `hud: true`), `row` (`u8` at `scene page.Band`), the box's first screen row
  (0 while a whole-screen page covers the scene).

## Runtime Tooling

`--runtime-abi-out <path>` emits a deterministic
`retrosharp.nes.runtime-abi` v1 JSON sidecar projected from
`NesRuntimeMemoryLayout`, ROM-specific runtime regions, and user variables, then
bound to the emitted ROM. The frame-budget tool (`src/RetroSharp.FrameBudget`,
which `tools/perf/frame_budget.py` runs) reads its `FramePending` address from it.

`--symbols-out <path>` emits deterministic debugger symbols from the same
layout and final build report, and where `Main` and each copy of a function
begin (`Name()`, `Name()~2`...; `README.md`), as `BB:AAAA Name()` with the
physical 8 KiB PRG bank for code outside fixed PRG (`retrodebug`
breakpoints check the bank only through a condition on the mapper shadow:
`RuntimeDebugging.md`). Both outputs are metadata
only and do not change cartridge behavior; other code labels remain outside
the symbol projection.

`--build-report-out <path>` writes the build report that
`tools/roms/diff_roms.py` compares and `tools/perf/frame_budget.py` profiles
with: the PRG segments by owner and bank, every code label of the PRG, fixed and
banked, the owner of every run of code (a user function by its compiled name, `Main`,
or a routine entered from outside (a call, or an interrupt or reset vector's handler), named by its label, or by the
prefix a generated label was made from, so two routines made from one prefix share
a name; a label only a branch reaches, and a data table, open none, an inlined function belongs to its
caller, the jump that ends a bank to the bank's last routine and the bank veneers
to `bank veneers`) with its bank and address, as the link placed it, the
frame CPU estimate, and the runtime multiply, divide and shift loops
of each function priced in CPU cycles (`RetroSharp.Language.md` §5), and the
locals the compiler declares (`compilerStorage`), and what each function
emitted costs, its copies and their bytes as the link placed them, a shared
body's in fixed PRG (`functions`). It is a diagnostic, not a contract.

Sample portability is owned by `samples/manifest.json`; completed target
milestones, exact poses, ROM layouts, and emulator evidence are under
`docs/history/`.
