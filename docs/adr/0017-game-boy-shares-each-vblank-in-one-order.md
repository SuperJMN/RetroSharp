# ADR 0017: The Game Boy shares each vertical blank in one order

- Status: Accepted; implemented
- Date: 2026-10-17

## Context

Issue #1919, under roadmap #1821. Under the packed camera six jobs share the
Game Boy's vertical blank: the publication (OAM DMA, then the scroll), the row
entering, the column entering, the `Tilemap.Set` queue, the redraw queue of
`Scene.Collect` and `Scene.SetTile`, and the Tiled animated tiles.

(Context as of this ADR; #2089 later retired the yield and the reuse below.)
Each job has its own admission rule. The commit's entry reads LY once and is
admitted up to `PackedCommitLatestStartLine`, or waits for a vertical blank of
its own (`CommitEnteredVBlank`). The frame wait yields its vertical blank to a
waiting edge (`EmitYieldToCommit`, `FrameWaitYielded`) and reuses one a commit
took (`EmitReuseCommitVBlank`); a commit too late for the vertical blank a
wait yielded to it leaves no such credit. Both queues read LY again and count
their room from a compile-time table that counts only the whole lines after the read
(`EmitWritesWithRoomToA`). The animation uploads every root together or one a
vertical blank by turns (`CommitsStaggered`), and under the packed camera only
when no edge waits (`EmitPackedPatternUpload`).

The owner decided that on the Game Boy the camera guarantees up to 4 pixels a
frame on each axis with no defect: both axes step every frame and no frame stops
(#1714). No game goes faster today; runner moves about 2 pixels a frame. The
speed is not capped. Above 4 pixels the camera stays safe and the picture
correct, only slower: no VRAM write leaves the vertical blank, but fluency is
not guaranteed. The compiler cannot know a program's speed, since
`Camera.Follow` moves as fast as its sprite, so it does not warn; the docs say
it. From that decision, up to 4 pixels an animated tile mixes for at most 1
displayed frame on time (2 at a vertical change of direction, D1) and the
animation never stops; above them it may stand still. A coin shows within 1-2
frames, each tile is written whole within one vertical blank, nothing writes
VRAM outside it, and nothing resets. No mechanism is built for the cases above
the guarantee.

## The measured budget

Measured with the gameboy_debug emulator on the frozen benchmarks runner and
runner-lift, 150 traced frames each, in T-cycles. The vertical blank is LY
144-153, 4,560 T, 456 T a line. C, R and D are the vertical blanks that carry a
column, a row or both; free T is what follows the last VRAM write.

| Game | Speed | C | R | D | None | Free T |
|---|---|---|---|---|---|---|
| runner | (4,0) | 75 | 0 | 0 | 61 | C 2,061-2,093 |
| runner | (0,4) | 0 | 75 | 0 | 61 | R 2,677-2,709 |
| runner | (4,4) | 73 | 74 | 2 | 0 | C 2,061-2,121, R 2,633-2,709, D 1,117-1,165 |
| runner | (2,2) | 38 | 38 | 0 | 61 | |
| runner | (4,2) | 75 | 38 | 0 | 24 | |
| runner-lift | (4,0) | 75 | 0 | 0 | 41 | C 2,089-2,121 |
| runner-lift | (0,4) | 0 | 75 | 0 | 41 | R 2,677-2,709 |
| runner-lift | (4,4) | 71 | 74 | 4 | 0 | D 1,137-1,185 |
| runner-lift | (4,2) | 74 | 38 | 1 | 4 | D 1,153 |

No VRAM write fell outside mode 1 and no frame stopped in any trace. At (4,4)
the commits alternate column, row, column, row; a D vertical blank appears only
at a vertical bounce, where two row crossings land on consecutive frames, and
the next one carries a single edge. Nothing enforces the alternation: it comes
from the diagonal column prefetch at fine X 4
(`DiagonalColumnPrefetchFineOffset`) and from `EmitJumpUnlessBothSlotsFree`. The
animation uploads normally at (4,0), (0,4), (2,2) and (4,2), which leave
vertical blanks with no edge. At (4,4) it uploads once in 150 frames on each
game: every vertical blank carries an edge, and `EmitPackedPatternUpload` skips
whenever one waits. The rule freezes it, not the budget.

| Job | Measured T | Price in the code | Verdict |
|---|---|---|---|
| Publication | 760 | `PublicationCycles` 760 | exact |
| Column, 21 tiles (diagonal) | 1,408 / 1,436 | `PackedEdgeCopyTCycleBound` 1,516 | within |
| Row, 23 tiles (diagonal) | 952 / 996 | `PackedEdgeCopyTCycleBound` 1,004 | within |
| Column, 19 tiles (one axis) | 1,372 | `PackedEdgeCopyTCycleBound` 1,380 | within |
| Row, 21 tiles (one axis) | 872 | `PackedEdgeCopyTCycleBound` 924 | within |
| Diagonal commit | 2,472-2,524 | `PackedDiagonalCommitTCycleBound` 2,540 | within |
| Animation, 4 tiles | 1,488 | `PatternTileTCycles` 396 a tile | within |

The diagonal bound once left out the row's tail between the two copies (INC DE,
DEC B and the JR NZ that falls through, 20 T) and was 20 T short at 2,520; it
counts them now, and the admission still ends on line 145. Above the guarantee
the free time is about 1,105 T on a diagonal at 8 pixels, 2,061 on a column only
and 2,633 on a row only. `GameBoyVBlankPriceTests` now measures each price
(D3).

## Decision

### D1. One routine runs the jobs in one order

After the publication and the edges, one routine runs the vertical blank's other
jobs in one order: the `Tilemap.Set` queue, whole or none; the redraw queue, as
many writes as fit; the animation, as many whole tiles as fit (D2); and, when
the program has paged sprite assets (#4586), the double-buffered paged sprite
upload (`paged_sprite_job` / `paged_sprite_upload`), as many whole tiles as fit.
The two queues keep today's order. The animation moves after them: today the frame wait
uploads it before its drains. Each job admits itself from a fresh LY read,
through `EmitWritesWithRoomToA` with a table for its own price. The code that
took the vertical blank calls it: the frame wait, after the packed camera's
edges it commits; and Camera.Apply for the unpacked and window cameras and in
programs without frame waits. The end of the sprites' period, with its hide, runs before the frame wait's
vertical blank (#4516), and the LCD-off
path keeps a full room. (#2089 moved the packed commit of a program that waits
for frames into its frame wait, retiring the wait's yield to the commit and the
commit's vertical blank of its own.)

The animation job reading LY on line L grants floor(((153 - L) x 456 - 192 - S)
/ 396) whole tiles: 192 T is the table's take (`QueueRoomTakeTCycles`), S the
cursor's set-up before its first tile, about 130 T, and 396 T a tile. The
routine reaches that read about 200-330 T after the last edge write, depending
on the queues the program has. These are estimates until the routine exists, and
the table is robust to them: C keeps 2 tiles while S stays under about 380 T,
and R keeps 4 while the gap stays under about 400 T (above it R gives 3, and C 2
+ R 3 still covers a 4-tile root). On time is an entry at the start of line 144,
as in every trace; late is an entry at the end of line 145, the latest the
diagonal admission takes, about 900 T later. The frame wait always enters on
time.

| Vertical blank | Last edge write | LY read on line | Tiles on time | Tiles late |
|---|---|---|---|---|
| None (frame wait) | publication ends at about 820 | 146 | 7 | - |
| R | 1,851-1,883 | 148 | 4-5 | 2 |
| C | 2,439-2,499 | 149, or 150 with both queues | 2-3 | 0-1 |
| D | 3,375-3,443 | 151 or 152 | 0-1 | 0 |

A root of t tiles granted k tiles a vertical blank mixes for at most
ceil(t / k) - 1 displayed frames. A 16x16 Tiled tile is a root of 4 tiles. On one axis and
at (2,2) or (4,2), vertical blanks with no edge come between the edges and grant
7 tiles, so a root begun on an edge finishes on the next one. At (4,4) a C and
an R vertical blank take turns: a root begun on C with 2 tiles finishes on R
with 4, and one begun on R is whole or finishes on C. A late entry alone keeps
that bound (a late C's 0-1 tile then an R's 4, a C's 2 then a late R's 2) and
costs at most a frame of delay. A D vertical blank at a bounce grants 0-1 tile:
a root begun on the C before it with 2 or 3, or on the D with 1 and followed by
a C with 2, needs a third vertical blank and mixes for 2 displayed frames. The
other phase of (4,4), a D and then a vertical blank with no edge in turn, keeps
the bound (1 tile, then 7). A game late on every frame can reach 3 (a late C's
1, a late R's 2, a late C's 0, then an R), within the owner's limit below. The
2-frame case can happen only when the animation advances next to one of the 2-4
bounces in 150 frames. By the owner's criteria that is accepted and documented:
up to 4 pixels a mix lasts 1 displayed frame on time, or 2 when it meets a
vertical change of direction, and a mix of up to 3 displayed frames (about 50
ms) while the camera scrolls is not a perceptible defect. Above 4 pixels a D
vertical blank on every frame grants at most 1 tile, and none when late, so the
animation may stand still: safe, and the picture correct, only slower, and the
docs say so.

Coins keep their 1-2 frames: the redraw queue runs before the animation. Paged
sprite uploads (#4586) run last, after the animation, so they never delay
publication, camera edges, `Tilemap.Set`, collectibles, or animated tiles. The
upload reads LY once through `EmitWritesWithRoomToA` using its measured prices
(`Portable2DGameBoyPagedSprites`' `BankedSetupTCycles` 224 T under MBC1 or
`InlineSetupTCycles` 152 T in ROM-only, `TileTCycles`
400 T per 8×8 tile, `LastWriteTCycles` 360 T): it grants up to 7
tiles when stationary, 4 on an R vertical blank, 2 on a C vertical blank, and 1
on a D vertical blank. Because each paged actor owns two VRAM tile slots (front
and back) and commits the new buffer only after the final tile finishes, a
16×16 (4-tile) frame change completes within 2 displayed frames even at (4,4)
diagonal scrolling with zero tearing and zero unsafe VRAM writes. As a
design target, the routine adds no more fixed-bank bytes than the sites it
retires. The build enforces the limit: `ValidateBankedProgramShape` fails with
`FixedBankHelpersExceeded` when the fixed-bank helpers do not fit, so an
overflow is a build error. The gate's builds of the benchmarks, the samples and
the fixed-bank pressure test for scene activation are where it would show.

### D2. The animation goes by root, tile by tile, on both Z80 machines

A frame is one root's frame. A cursor in work RAM holds the begun root, its next
tile and its own copy of the begun frame's source pointer, so a root that
advances again finishes its begun frame first; its next begin takes its newest
frame, and the frames in between are skipped, never written half. A root begins
on a vertical blank's first animation tile, or after another root's tiles when
the room holds it whole, which keeps the upload together when everything fits.
Roots that advanced on one tick go in source order.

The cursor goes into the shared `Z80FamilyTileAnimation` and
`SdkTileAnimationPlan`, which gains each root's tile count, and their contract
text says so. `CommitsStaggered`, `UploadsTogether` and the by-turns search
through `NextUpload` retire. On the Master System `MaxPatternBytesPerFrame`
stays as the 128-byte root cap and the job's room. Its diagonal freeze is
#1926, and its guaranteed speed is pending with the owner.

The warning that replaces `SdkTileAnimationPlan.Warning` (the Game Boy's
`TileAnimationWarning`) fires when the scene's roots need more vertical blanks,
the sum of ceil(t / k), than its shortest frame lasts. k is the guaranteed
speed's figure for the program's own camera: the C vertical blank's 2 for a
camera that streams diagonally, the on-time figure of its axis at 4 pixels for a
single-axis camera (which the implementation counts from its own commit), 7 at
rest without a streaming camera, and one 128-byte job on the Master System. It
names the scene and a cheaper form (longer frames, fewer or smaller animated
tiles), and it is not an error. runner (one 4-tile root, Tiled tile 110 of
stage1.tsx, frames of 60 and 6 ticks) needs 2 against 6. runner-lift (three
4-tile roots, Tiled tiles 9, 32 and 40 of Part2.tsx, GIDs 10, 33 and 41, all
advancing on ticks 96, 108, 120 and 132 of every 132) needs 6 against 12. Both
build without it.

### D3. Prices are measured, not only counted

One Game Boy test runs each priced job in the test CPU and asserts that its
price bounds the cycles measured over its own span, like the NES
`AssertThePriceBoundsTheFrame`: the publication, the column, the row, the
diagonal commit, a `Tilemap.Set` cell, a redraw write (136 and 200 T) and an
animation tile (`GameBoyTileAnimationPriceTests`), and a paged sprite upload
(banked and ROM-only setup, per-tile copy, and resumed multi-VBlank half,
#4586). `PackedDiagonalCommitTCycleBound`
gains the 20 T row tail. Prices only go up from a measurement.

### Paths

| Path | Status |
|---|---|
| `EmitPackedPatternUpload`; the frame wait's upload after its publication in a packed scene without a streaming camera | Retired: the routine |
| The drains of `EmitFrameWaitDrainAndHide` | Retired: a call of the routine; the `FrameWaitYielded` skip and the hide stay |
| `EmitCameraApplicationDrains` | Retired: a call of the routine, then the pending hide |
| `CommitsStaggered`, `UploadsTogether`, the by-turns `NextUpload` | Retired on both machines: D2's cursor |
| `SdkTileAnimationPlan.Warning`, `TileAnimationWarning` | Replaced by D2's warning |
| `EmitWritesWithRoomToA`, `EmitRequireRoomForQueue`, `EmitWaitForRoom` | Kept: each job's admission |
| #1714's column plane in bank 1, the commit's preparation of its edges outside the vertical blank (by the frame wait since #2089), `EmitJumpUnlessBothSlotsFree`, row-plane block copy at the right edge, diagonal commit | Kept |

All of #1714's mechanisms are needed within the guarantee: without the column
plane, tiled-gb-fast-diagonal stops 3 frames in 150 at (4,4), next to the D
vertical blanks after a bounce, which take about 3,400 T with the edges the
commit prepares outside the vertical blank.

### Tests

The implementation deletes the tests of the retired behaviour:
`GameBoyTiledAnimationTests.Packed_camera_edge_defers_animation_pattern_until_a_free_boundary`,
`SdkTileAnimationPlanTests.Animations_uploaded_one_per_frame_warn_of_frames_shorter_than_their_count`
and
`SdkTileAnimationPlanTests.Animations_uploaded_together_take_frames_of_any_length`.
One test of the new warning, with k for each camera and runner and runner-lift
building without it, replaces the warning assertions of
`GameBoyTiledAnimationTests.Animated_patterns_stay_in_the_vertical_blank_beside_forty_reserved_sprites`
and
`MasterSystemTileAnimationTests.Many_animated_tiles_take_turns_and_write_only_in_the_vertical_blank`;
those two keep their heavy-load vertical-blank safety assertions.

The top-speed cadence test
(`GameBoyCameraSpriteTests.Sprites_at_world_places_stay_on_them_while_the_camera_pans_a_frozen_world_at_its_top_speed`)
gains an animated scene at (4,4), alone, with `sets` and busy, since its `sets`
and busy cases are all faster. Alone and with `sets` the camera steps every
frame; the busy variant keeps the scenario's busy cadence, a whole step on every
running frame while a frame its update overran may hold. In all three the
animated tiles advance during the pan, each is always a whole tile of a frame,
and no root's tiles show different frames for more than 3 displayed frames. Its
cases above 4 pixels, (8,0), (8,4), (8,8) and their busy and `sets` variants,
become safety-only (safe writes, the scene shown); (4,4) and the speeds below
stay strict. D3's price test, `EnforceVblankVramWrites` and the build's
fixed-bank check guard the rest.

## Verdicts on the related issues

- #1786 is merged and left the packed vertical blank prices unchanged. Its lost
  frames at the active scene's edge are #1925, a picture-time cost; the probe
  that found them walked at (8,4) and (8,-4), so whether they occur at 4 pixels
  is not known.
- #1898 (a stale row going up) stays a bug, with low priority. It occurs when
  the target jumps further than the camera's step, as the test's 24-pixel jumps
  do; a target that moves 2, 4 or 8 pixels a frame passes with the per-frame
  check on. By the owner's criteria a tile that is not the
  scene's is a defect at any speed: above the guarantee fluency is what goes
  unguaranteed, not correctness.
- #1900 (a scene above row 0) stays, orthogonal.
- #1915 (a row list overflow past a wide scene's edge) stays, orthogonal: it
  was found with #1786, and its row lists are copied on the main thread.
- D1-D3 go to the implementation issue #1927, which also states the 4-pixel
  guarantee in docs/GameBoyTarget.md and docs/Portable2DCamera.md, and that above
  it the animation may stand still and the camera may lose frames, safely.

## Consequences

Within the guarantee the animation no longer freezes at (4,4), where today it
uploads once in 150 frames. One routine and one order replace two drain sites,
two upload sites and the compile-time animation forms, at the cost of the cursor
in work RAM. The Master System uploads the same or sooner. The prices become
tested, and the diagonal bound rises by 20 T.

## Considered alternatives

- The animation only in vertical blanks with no waiting edge, as today: it
  freezes at (4,4), within the guarantee.
- A room counted from the bounds at the commit's entry, and a starved
  animation tile before the queues: needed only for a diagonal at 8 pixels,
  above the guarantee.
- Whole root frames only: a C vertical blank holds 2-3 tiles, fewer than a
  16x16 tile's 4.
- A root that advances again restarting on its newest frame: when a frame takes
  longer to write than it lasts, its last tiles keep an old frame for good.
- The animation before the queues, as on the NES: it delays coins.
- The packed edges one vertical blank ahead: the copy costs the same, so it
  frees no room.
