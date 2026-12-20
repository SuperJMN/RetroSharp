# NES camera lead: design record

Status: background only. Last updated: 2026-10-14.

The measurements, estimates and per-step results behind
[ADR 0015](../adr/0015-camera-moves-only-over-columns-written-ahead.md), kept
for provenance. They describe the NES packed camera before and while the lead
was built; the ADR, `docs/NesTarget.md` and the tests describe the camera as it
is.

## The NES packed camera before the lead

A packed world is a WorldPack in ROM, spread over MMC3 banks. Every NES world
is packed with raw planes (`NesTiledWorldImporter` builds it with
`WorldPackRawPlanes.All`), so the run-length chunk decoder only runs for an
external RLE pack. The nametable pair is a ring of 64 columns
(`NesPackedCameraRuntime.RingColumns`); the screen shows 32, or 33 when the fine
scroll is not 0. Rendering shows the leftmost 8 pixels (`PPUMASK` `$1E`), so
both partly visible columns are on screen.

A column goes through two slots and the states Requested, Preparing, Resident
and Committing (`PackedCameraStateProtocol`). The camera requests the column
it is about to show, or prefetches the next one; the main thread prepares it
in slices of 8 cells, four calls for a 30-row column
(`MaximumColumnPrepareCalls`), a schedule sized for a new column every four
frames at 2 pixels a frame; the frame boundary commits one column per vertical
blank, after the frame wait, before it restores the scroll and starts the OAM
DMA. The walk moves the camera at most 8 pixels a frame
(`NesFramePlan.CameraWalkStepsPerFrame`). #1334 added a record of the world
columns the ring holds (`PackedCamera.ColumnWindowLow` and `ColumnWindowWidth`),
folded on the main thread once the NMI has committed a column.

The scheme has two defects:

- **The right-edge strip.** The camera publishes the scroll that brings a
  column into view in the same frame it queues that column, so for up to four
  frames of camera movement, and longer while the camera stands still with it
  in view, the incoming partial column shows the ring's previous contents
  (see "Measurements"). The test that guards stale columns
  (`NesStreamedBackgroundTests.Turning_back_before_the_waterfall_leaves_no_stale_column_on_the_screen`)
  skips the partly visible columns 0 and 32, compares nametable tiles only,
  never attribute bytes, and skips animated cells, so it tolerates the strip;
  the gameplay perception checks never look at background columns.
- **Fragile just-in-time state.** A turn or a late prefetch could leave a
  column never written (#1334); the fix keeps a window record, a reversal path,
  a rollback of the crossing and two retry flags (`RetryAfterApply`,
  `PrefetchSlot1`). The speed is bounded by one commit per vertical blank and a
  prepare spread over four frames: the walk cap is 8 pixels a frame, but the
  sustained speed is about 2.

## A scrolling NES platformer as reference

The reference game decompresses the whole level into 6.5 KB of cartridge PRG-RAM when the
level loads, then draws edges without state: one "last column drawn" marker per
side, invalidated on a turn, and the column written in the same vertical blank
as the scroll. Its physics never ask for more than about 4 pixels a frame, and
it accepts edge defects (attributes a frame late, a 256-pixel screen with the
left 8 pixels masked). RetroSharp has no PRG-RAM to spare and does not accept
those defects.

## Measurements before the lead

Measured with a probe on `NesTestCpu` over `benchmarks/runner-lift` (NES), the
camera never going past 2 pixels a frame. "Raw" is the build every NES world
gets today; "RLE" is a scratch build with an RLE visual plane. Values marked
*estimate* are derived, not measured.

| Column preparation (CPU cycles) | Raw (today) | RLE visual |
| --- | --- | --- |
| Prepare slice, not the last | mean 2,720, max 3,065 | mean 2,606 |
| Last slice, with attributes | mean 3,107 (attribute tail about 1,004) | mean 2,740 |
| One column (4 slices, 30 tiles) | mean 11,300, range 9,964 to 12,553; up to 26,212 with reversal retries | mean 10,567; up to 31,835 when a column decodes two chunks |
| One chunk decode (64 ids) | none | mean 9,117 to 9,594, range 6,559 to 13,912 |
| Worst single slice | 3,370 | 14,864 to 16,469 |

A raw column's 11,300 cycles break down into tile stores (about 1,778),
`worldpack_visual_id_ready` with metatile expansion and the animation override
(about 1,748), validation (about 895), coordinate bounds (about 671), descriptor
tag restore (about 528), cell-cache misses and banked reads (about 1,250) and
the attribute copy (about 360): most of it is generic per-cell overhead, paid 30
times. Chunk reuse is already good: the RLE path decoded 8 chunks for 53
columns through its six tagged slots; the raw path decodes nothing, and its
64-entry cell cache missed 580 of 1,436 lookups.

| Vertical blank (CPU cycles) | Measured |
| --- | --- |
| Video-safe window (`NesFramePlan`) | 2,273, of which 192 NMI entry reserve |
| Column commit (58 PPU writes) | 1,023, starting about 78 after the NMI |
| NMI to the last PPU or OAM write | 1,836 with a column, 816 without |
| Left after a column | about 437: a second column at today's cost does not fit |

| Frame (CPU cycles, `frame_budget`, runner-lift NES) | Measured |
| --- | --- |
| Frame | 29,780 |
| Mean work | 14,851 |
| Heaviest frame | 25,096, a margin of 4,685 (41 lines) |

| Right-edge strip (the nametable at line 240, `NesStreamedBackgroundTests`) | Frames the entering column shows another | Longest, in frames the camera moves into it | Widest, in pixels |
| --- | --- | --- | --- |
| Run (right + B) | 84 | 2 | 3 |
| Zigzag | 66 | 3 | 5 |
| Walk | 99 | 4 | 5 |

Only the partly visible column the camera brings in at the right edge is ever
wrong, in tiles or palettes; no fully visible column is, and the waterfall's
CHR page always shows its current frame. While the camera stands still or
steps back a pixel with that column in view, the column stays wrong until the
camera moves on: up to a dozen frames in the run.

| ROM, runner-lift NES (bytes) | WorldPack segment | Index | All segments |
| --- | --- | --- | --- |
| Raw (today) | 5,908 | 2,468 | 60,935 |
| RLE visual | 4,549 | 2,348 | 59,456 |
| RLE visual and collision | 2,443 | 2,228 | 57,230 |

The world is 320 by 30 cells of 2x2 metatiles in 20 by 2 chunks, so every
column crosses two chunk rows; it uses 31 visual metatiles. RAM: the camera
staging takes 614 bytes at `$0400`-`$0665` (visual slots 0-5, collision slots
0-1, the edge slots at `$0600` and `$0633`); the 2 KB are fully partitioned,
with about 120 bytes of slack in user zero page and `$07FD`-`$07FF`.

## Budget and speeds planned

NES, raw pack, static column band (runner-lift):

| | Cycles | Source |
| --- | --- | --- |
| Specialised prepare per column, attributes included | at most 3,500 (target); 2,000 to 3,000 expected | estimate |
| Unrolled commit per column: 30 tiles at 8, one address pair, 8 attribute bytes at about 20 | about 450 | estimate |
| Vertical blank with two columns: 816 + 2 x 450 | about 1,716 of 2,273 | measured plus estimate |
| Edge lists of two columns in the vertical blank | 0: patched on the main thread | read |
| Animation commit: runner-lift selects a CHR page, on a vertical blank of its own today | 81; NMI to the last write at most 831 | measured |
| Free main-thread time on the heaviest frame | 4,685 | measured |
| Free main-thread time on a mean frame | about 14,900 | measured |

Speeds. The walk cap is the most a camera moves in one frame; the sustained
speed is what the fill keeps up with over many frames; a burst above the
sustained speed lasts until the lead runs out. Sustained figures for the NES
lead are estimates for runner-lift, whose animations take, by estimate, at
least one vertical blank in twelve.

| Machine and world | Walk cap | Sustained | Burst | Strip |
| --- | --- | --- | --- | --- |
| NES today, any packed world | 8 | about 2 (a column per four frames) | none | yes |
| NES raw static band, with the lead | 16 | about 14 to 16 on typical frames (two columns a blank, less the animation's and the drain's blanks); at least about 7 on a run of heaviest frames (one prepare a frame) | 16 until the 16-column lead runs out | no |
| NES RLE static band, with the lead | 8 | about 2 (sliced decode, worst column 31,835 cycles) | 8 from the lead | no |
| NES camera that streams rows | 8 | about 2 | none | yes, until step 10 |
| Game Boy unpacked, fixed bank, no rows streamed | 16 | 16 (two columns a blank) | none needed | no, after step 9 |
| Game Boy unpacked, switchable bank or collecting/setting tiles, no rows streamed | 16 | 8 (one column a blank) | 16 for about 8 frames from the lead | no, after step 9 |
| Game Boy unpacked, streaming rows (vertical scroll or repeating world) | 16 | 16 or 8, as above | none | a late edge for a frame (#1329) |
| Game Boy packed | 16 | to measure (step 9) | to measure | to measure |
| Master System | 8 | 8 | none | no |
| Game Gear | 8 | 8 | none | no |

Master System: a vertical blank holds about 15,900 T-states (70 lines,
estimate), so two 28-row columns (about 9,000 T) would fit and 16 pixels a frame
is possible later without a lead; Game Gear likewise with 18-row columns. It is
not part of this decision.

## Considered and not adopted

- **Decompression of the whole level into RAM.** runner-lift's
  metatile plane alone is about 2.4 KB and its tile plane 9.6 KB; the NES
  2 KB are fully used, so it needs cartridge PRG-RAM, a different board for
  every NES game, and a long decode while rendering is off. It does not make
  the commit cheaper or remove the per-column write, and the reference game itself kept the
  edge defects this decision removes. Raw ROM planes give the same cheap,
  stateless read with no RAM.
- **RLE with a chunk cache as the fast path.** Reuse already keeps the mean
  low (8 decodes for 53 columns), but one decode costs up to 13,912 cycles, a
  slice up to 16,469 and a column up to 31,835, more than a whole frame. Its ROM
  saving on runner-lift is about 1.4 KB of a 5.9 KB pack segment. RLE packs
  stay supported, not fast.
- **Keeping just-in-time columns and publishing the scroll only after the
  commit.** It removes the strip only by stopping the camera for a frame at
  every column, a visible stutter at running speed; it keeps one commit per
  vertical blank, the 8-pixel cap, and the reversal and retry states that
  caused #1334.
- **Animation commits across the whole window.** Counting the lead as
  displayed would keep lead columns current without re-preparing them, but it
  raises the animation commit's vertical-blank cost by every animated run in
  the lead and trail; refreshing the runs as they enter the screen keeps the
  commit to the runs on screen.
- **The drain writing into off-screen committed columns.** It would keep the
  lead whole after a change, but it adds vertical-blank writes for columns
  nobody sees yet; trimming the window lets the fill rewrite them.

## Results per migration step

1. **Check attribute blocks against today's window.** A NES test with a world
   whose attribute blocks 64 columns apart differ fills the #1334 window to 64
   columns, turns and walks back a screen, and compares the attribute bytes of
   every visible column with the world's. If it fails, the fold evicts the
   whole world block a commit repaints.
2. **Catch the strip and wrong attributes.** `NesStreamedBackgroundTests`
   checks the partly visible columns 0 and 32 too, the attribute bytes of every
   visible column against the world's attributes, and the animated cells: in
   runner-lift they hold fixed anchor tiles and animate through MMC3 CHR pages,
   so the test checks the page against the current animation frame. With the
   run, zigzag and walk scripts and the waterfall turn-back, it asserts that no
   fully visible column is wrong and that a wrong partly visible column is only
   ever the entering one, showing at most
   `EnteringColumnPixelsAllowed` (5) of its pixels, today's strip; step 7 turns
   that into zero.
3. **Pin the column costs.** A NES test over `benchmarks/runner-lift` measures
   on `NesTestCpu` the prepare of a column (mean and worst), the commit, the
   animation commit and the NMI-to-last-write time, from the scout's probe,
   with bounds at today's values and a 2% margin; later steps tighten them.
   runner-lift collects no tiles, so the edge-list patch is measured on its
   level with coins: 231 cycles on the main thread for a column with a taken
   coin (`NesPackedColumnCostTests`).
4. **Specialised raw column prepare.** For raw packs with a static band, one
   call prepares a column at no more than 3,500 cycles, attributes included;
   RLE packs and row-streaming cameras keep the generic sliced prepare. Guarded
   by step 3's bounds, the streamed-background tests, the #1334 turn tests and
   `frame_budget` on runner-lift. The first cut (#1544) covers one placed
   world with no Tiled animation or one that animates through CHR pages, as
   runner-lift does: about 1,480 cycles a column, without the cell cache.
   #1562 adds Tiled animation that rewrites tiles (runner), whose animated
   cells take their current frame from the compile-time list of animated
   columns, built from the runs once they cover exactly the cells whose visual
   id animates: about 2,530 cycles a 40-row column, up to 2,850 for the
   question blocks' columns, and runner's NES baseline lowered from a mean of
   17,212 to 14,013 cycles. It adds activated worlds that stream their packs
   too, reading the width, chunk columns, last chunk width and row of
   attribute blocks from the active world's descriptor: about 1,520 cycles a
   column, some 125 more than one world's, most of them the attribute walk.
5. **Unrolled commit, two columns a vertical blank, shared fairly.** The commit
   of a static band unrolls; `NesFramePlan` models it; the vertical blank
   follows the priority above, with a column beside the animation commit or the
   drain where the build proves it fits. Guarded by the cost-model tests for
   every combination, step 3's commit bound, and a test in which a camera keeps
   a column pending on every frame and a collected on-screen tile is still
   redrawn within 5 frames that commit no animation. Done in #1545: the main
   thread readies the column before the frame wait and the vertical blank
   writes it unrolled, about 480 cycles for runner-lift's 30 rows and 650 for
   runner's 40 (1,023 before); two of runner's columns and the OAM DMA end
   about 2,100 cycles after the NMI. The drain's wait counter takes `$07FD` and
   the ready slots `$07FE`. Until step 6 the camera readies one column a frame,
   so the drain runs when no column is ready instead of when the lead is full,
   and a second column commits only when a test readies one; #1589 gives it a
   producer, the lead's pair (step 6).
6. **Fill a lead.** For static bands, the fill cursor commits up to 16 columns
   ahead and keeps up to 12 behind under the attribute-block rule; changes
   trim the window; activation fills the lead with rendering
   off. The crossing keeps today's request path as a fallback, so the camera
   behaves as before when the lead is empty. Guarded by step 2's test, a test
   that sets and collects a tile in a committed off-screen lead column and then
   scrolls it into view, a test that collects a tile on screen, holds the
   drain back while the camera runs away at the walk cap past the window and
   comes back, including a frame that commits a column beside the drain and
   evicts the written column's attribute block, and checks that no other
   column took the write and the collected cell shows its replacement, a test
   that brings an animated run in from the lead after an animation advance,
   step 1's test with a lead, the #1334 turn tests and gameplay perception.
   Done in #1546 for static bands whose columns prepare in one call: before
   each frame wait, while no column is pending, the fill prepares the column
   past the window in the direction of the camera's last tile crossing, so the
   fill and the camera's request share the one pending column and ready one
   column a frame. #1589 adds the second column step 8 needs: where the frame
   plan proves two columns fit a vertical blank, the fill prepares the column
   after its first one too, on the same terms, into the other slot, the stage
   readies both, and a lead short of two columns or more refills two a frame,
   in half the vertical blanks (runner-lift with its animation frozen writes
   the 15 columns a trim leaves out in 8). The pair takes no RAM: the pending descriptor keeps the first
   column, slot 1's descriptor the second, and the settling after the vertical
   blank folds the first into the window and hands the descriptor to the
   second, which stays pending when the vertical blank had room for one column
   only, beside the animation commit or the drain, and then commits alone in the
   next one, so each such vertical blank costs a refill a column; the edge
   lists of both stay until their commit. Two of runner's columns and the OAM DMA end about 2,040
   cycles after the NMI, runner-lift's about 1,710, and the step work of both
   benchmarks stays within 1% of their baselines. The fill direction takes the row-phase byte,
   which a static band never uses, so RAM does not grow. The drop rule is a
   stage that flags the queued writes the drain skips, and the queue's stamp
   is the write's column. An animation advance at first trimmed the window at
   the first off-screen animated column and kept animated columns within two
   columns of the screen; #1588 replaces both with a refresh: the main
   thread's publication of a camera that brings a metatile column holding an
   animated cell onto the screen sets bit 7 of the animation's pending commit,
   and the next vertical blank's animation commit writes the runs the screen
   shows, so the lead reaches 16 columns over animated runs. A refresh does not
   hold the timeline back, writes the frozen frame while the animation is off,
   and takes no RAM: the bit shares the pending commit byte, and the
   publication's scratch the trim's bytes. runner's NES step work is about
   0.6% above its baseline on average and 1.9% on its heaviest step, slightly
   below what the two-column limit cost, and runner-lift's does not change. Cameras
   that prepare in slices, RLE packs among them, keep today's prefetch and no
   lead, and so do activated worlds whose animation rewrites tiles. A camera's
   init and a world's activation upload 64 columns, a full lead, and
   `Camera.Follow`'s unseen walk waits for frames, which fill the lead before
   the world shows. Step 1's test draws its world with 16x16 tiles, so it runs
   with a lead.
7. **Clamp the walk to the window.** The walk never shows a column outside the
   window; the reactive request, crossing rollback, `RetryAfterApply` and
   `PrefetchSlot1` go for static bands. Step 2's allowance for the entering
   column becomes zero for the run, zigzag and walk scripts. Done in #1547 for
   the cameras that keep a lead: each pixel of the walk checks the one column
   it would bring in, the column 32 past the camera's tile column on a step to
   the right from a multiple of 8 and the one before it on a step to the left
   from one, and a step the window does not cover ends the walk for the frame
   and turns the fill to its side. Such a camera keeps no prefetch, request,
   rollback or in-flight check; the fill never prepares a column past either
   end of the world, so the camera stops there. runner-lift counts as a static
   band: its four-screen nametables never stream rows. With a lead the strip
   was already gone in the step 2 scripts; the test now accepts no wrong
   column, and the order `wait; SetPosition; Apply` (#1581) shows none either.
8. **Raise the NES walk cap.** `CameraWalkStepsPerFrame` becomes 16 for raw
   static bands; a test drives a camera at 16 pixels a frame over a large world
   with nothing wrong on screen and checks that it falls back to the fill rate
   when the lead runs out; `docs/Portable2DSdk.md` lists the walk cap and
   sustained speed per target and world kind. Done in #1548 for the cameras
   that keep a lead (`NesFramePlan.MaximumLeadCameraWalkStepsPerFrame`); every
   other camera, and every vertical walk, keeps 8. Cameras that stream rows
   or prepare in slices would keep their speed with any cap, since their
   crossing waits for its column; a camera over a world kept whole in ROM
   would show unwritten columns at 16. The window check of step 7
   runs at both columns a 16-pixel walk brings in. With pairs that fit, the
   fill writes two columns a frame and runner-lift's camera keeps to a target
   running at 16 pixels a frame; with room for one column a vertical blank it
   keeps up while its lead lasts, 16 frames, then moves at 8 pixels a frame.
   On runner the vertical blanks the question blocks' animation takes cost the
   lead about two columns each, one of them the pair's second column written
   alone in the next blank (#1589), so the camera keeps up for about 1,300
   pixels and then trails by up to about 60 pixels going right and 130 going
   left. At that speed a column a run of vertical blanks without room keeps
   pending could lie far behind a camera that turned and, committed, repaint
   columns the screen shows, so before each frame wait the fill releases a
   pending column, and the rest of its pair, once it no longer lies within the
   lead: a vertical blank then commits only columns within the lead, and the
   commit's eviction stays at least 12 columns behind the screen, 10 behind
   the picture the one-frame scroll capture (#1566) shows. `Camera.Follow`'s
   unseen walk of the 45 columns after a far entry's jump (#1509) keeps pace
   with the fill's two columns a frame instead of one: runner-lift's entry
   2,200 pixels in shows after 46 frames instead of 59, its lead still full.
9. **Game Boy window and lead.** For unpacked cameras that stream no rows, the
   walk never shows a column its window does not hold, and a lead of up to 8
   columns fills spare vertical blanks; `World.SetTile` and `World.Collect`
   trim it. Measure the packed column copy and extend the lead there if it pays.
   Guarded by a Game Boy stale-column test over the partly visible column, run
   with a switchable-bank map and with collectibles.
10. **NES rows across the window.** A camera that streams rows writes them
    across the committed window, or limits the window to what its rows cover,
    so it takes the lead and the clamp and loses the strip. Guarded by step 2's
    test over a four-screen, variable-Y world with zero wrong columns.
    Not done: those cameras showed wrong tiles and palettes beyond the strip and,
    past world row 60, wrote the nametables while the screen was drawn, so the
    build refuses them (#1601) until a redesign (#1602), and with them a band
    that is not static in a world taller than the screen. A static band supports
    a camera only while it covers every world row the camera shows (#1605).
11. **Game Boy rows across the window**, the same for Game Boy cameras that
    stream rows.
12. **Only if step 4 misses its target: the column-major visual plane** for NES
    raw packs, with its ROM cost reported per world.
