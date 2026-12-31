# ADR 0015: The camera moves only over columns written ahead of it

- Status: Accepted; implemented, except NES rows across the window (step 10)
- Date: 2026-10-13

## Context

Issue #1336 asks for fast horizontal scrolling (more than 8 pixels a frame),
large levels and little RAM at once, with no unwritten column and no column
showing another column's tiles at the edge of the screen.

The NES packed camera wrote its columns just in time: it published the scroll
that brought a column into view in the frame it queued that column, so the
partly visible column entering the screen could show the ring's previous
contents for a few frames (the right-edge strip). Its request, reversal and
retry state was fragile (#1334), and one commit per vertical blank with a
prepare spread over four frames held it to about 2 pixels a frame. The
measurements, the reference to a scrolling NES platformer, the planned budget and the
designs not adopted are in `docs/history/NesCameraLeadDesignRecord.md`.

Two facts constrain the design:

- **Attributes come in 4-column blocks.** A column's commit writes the whole
  attribute byte of its block. The nametable ring maps scene column `c` to ring
  column `c mod 64`, so one ring block holds scene blocks 64 columns apart.
- **One vertical blank, several claimants.** The Tiled animation commit, the
  collectible and tile-change queue's drain and the camera's columns share it.

## Decision

### The NES fills a lead in the nametable ring

1. **The ring is the buffer.** The ring columns that are not on screen hold
   columns written ahead of the camera in its direction of travel, up to a lead
   of 16 columns, and a trail of up to 12 behind it. The nametables hold the
   lead, the committed window (#1334) names it, and it costs no RAM beyond the
   fill direction.
2. **The window respects attribute blocks.** A commit into a ring block that
   holds another scene block evicts that whole scene block from the window, so
   the window never lists a column whose attributes belong to another block;
   full, it spans 61 to 64 columns, and an eviction stays at least 12 columns
   behind the screen.
3. **The camera moves only inside the committed window.** The walk stops where
   the next step would show a column, a partly visible one included, that the
   window does not hold, so no column is on screen before its tiles and
   attributes are in the nametables, in either direction.
4. **A column's attributes are committed with its tiles**, in the same vertical
   blank.
5. **The fill is bounded.** Before each frame wait the main thread prepares the
   column past the window in the camera's direction, and the one after it where
   two columns fit a vertical blank. A turn reverses the fill direction.
6. **Changes to committed columns trim the window.** `Scene.SetTile` and
   `Scene.Collect` on an off-screen committed column trim the window there, so
   the fill writes the column again with its edge list; a queued write is
   dropped once its column has left the window or a column the vertical blank
   commits evicts it. A Tiled animation that rewrites tiles commits only the
   runs on screen; a camera that brings an animated run in from the lead asks
   the next animation commit to write the runs the screen shows (#1588).
7. **The prepare is specialised.** A static band over a raw pack prepares a
   column in one call down the raw chunk planes, at most 3,500 cycles with its
   attributes; animated cells take their current frame from compile-time
   tables, per scene, of the columns that hold animated runs.
8. **The commit is unrolled**, at most 500 cycles a column, so two columns fit
   one vertical blank beside the OAM DMA.
9. **A raw column-major visual plane is the reserve lever** if the prepare
   misses its target. It has not been needed.

### How the NES shares the vertical blank

Each vertical blank does one of these, in this order of priority:

1. a Tiled animation commit, when an animation advanced or the camera brought
   an animated run in from the lead;
2. the drain of the collectible and tile-change queue, when no column is ready
   or the queue has waited 4 frame waits;
3. otherwise up to two ready columns.

One column also commits beside the animation commit or the drain when the
build proves that pair fits the video-safe window. `RequireVideoSafeBudget`
and `CollectibleVideoSafeCost` check every combination the frame can take.

### The NES camera paths

| Path | Who takes it | Columns | Status |
| --- | --- | --- | --- |
| Scene kept whole in ROM | Mapper 0, no packed camera | one per vertical blank, read from the scene map's row tables (`NesRawColumnCommit`) | kept |
| Static band with a lead | Every packed camera that streams columns: a band that starts at the scene's stream row, at most 60 rows tall, and that the program moves (runner, runner-lift, the phase-banked-frame sample and every tiled-hscroll scenario; a scene that fits the four-screen ring whole on MMC3, such as the tiled-animation sample's, streams none) | the lead and the window rule above, up to two a vertical blank | kept |
| Static band without a lead, whole columns | No program: a camera the program never moves streams no columns, and activated scenes whose Tiled animation rewrites tiles keep the lead | prefetched whole at fine X 2, one per vertical blank | retired (#1628) |
| Static band without a lead, slices | No program: the whole-column prepare serves every raw pack's metatile shape and id width, the runs alone define the animated cells, and a packed camera that streams columns takes MMC3; packs are raw | prepared in slices over four frames, one per vertical blank | retired (#1628) |
| Band at the camera's row | No program: a packed band is static from the scene's stream row, and a scene taller than the 60 rows of the nametables that moves horizontally is refused | none | retired (#1615) |
| Streamed activated scenes | Activated scenes that stream their packs: the only path that activated on the NES a scene wider than two nametables | whole columns, read from the active scene's descriptor | kept (#2267, #4572): the scenes are padded with empty cells to the widest and tallest one's shape in packs that share their tables, the camera counting round at the active scene's own width, each activation updates the active scene's pack-bank table and R6 table pointers in RAM while all scenes share the single pinned R7 bank, and the commit resets the column window to the scene's first column |

No packed camera streams rows. The build refuses one that would
(`RequireSupportedFourScreenPackedCamera`, #1601): a camera over a scene taller
than the 60 rows the nametables hold. A static
band supports a camera only while it covers every scene row the camera shows
(#1605).

### The other machines

- **Game Boy.** The unpacked camera once kept a window of written columns for a scene that streams no
  rows (#1549); #2153 retired it, and every unpacked camera keeps the queue that a crossing fills, so
  a late edge can show old tiles for a frame (#1329). Its commit is
  `GameBoySdkOperationLowerer.UnpackedCameraCommit`; the packed camera's is
  `GameBoySdkOperationLowerer.CameraPackedCommit`. The packed camera commits one
  column a vertical blank and walks at most 8 pixels a call, so the camera
  sprites are drawn against is the one the scroll shows (#1576).
- **Master System.** No lead is possible: one column is off screen and it is
  the one the step rewrites, written in the scroll's vertical blank, so no
  unwritten column shows.
- **Game Gear.** The same stateless write shows no unwritten column, and the
  vertical blank, not preparation, bounds the speed.

### The maximum speed is explicit

Each target's frame plan owns its walk cap, the most a camera moves in a frame
(`NesFramePlan`, `GameBoyFramePlan`, `MasterSystemCamera`). `Camera.Follow`,
`Camera.SetPosition` and `Camera.Apply` walk at most the cap per frame and,
where the target keeps a committed window, never past it, so a camera that
asks for more trails its target and catches up. `docs/Portable2DCamera.md` lists
the cap and the sustained speed per target and scene kind.

| Machine and camera | Walk cap | Sustained | Burst |
| --- | --- | --- | --- |
| NES static band with a lead | 16 | 16 where pairs fit, less the animation's and the drain's vertical blanks; 8 with room for one column | 16 until the 16-column lead runs out |
| NES scene kept whole in ROM | 8 | 8 | none |
| Game Boy unpacked, no rows streamed | 16 | 16 or 8 (one column a vertical blank) | 16 from the lead |
| Game Boy unpacked, streaming rows | 16 | 16 or 8 | none |
| Game Boy packed | 8 | 8 | none |
| Master System, Game Gear | 8 | 8 | none |

## Consequences

- No column reaches the screen before its tiles and attributes for every
  camera that keeps a committed window.
- A camera with a lead keeps no request, rollback, reversal or retry state; the
  two staging slots are the two columns a vertical blank can commit.
- RAM does not grow: the fill direction is `PackedCamera.FillDirection`, and
  the drain's wait counter and the ready columns take `$07FD` and `$07FE`.
- Scene activation and `Camera.Follow`'s unseen walk (#1507, #1509) fill the
  screen and the lead while rendering is off.
- `docs/NesTarget.md`, `docs/GameBoyTarget.md` and `docs/Portable2DCamera.md`
  describe the lead, the window rule, the walk cap and the sustained speed.

## Migration

Code and tests cite these steps. Their results and measurements are in
`docs/history/NesCameraLeadDesignRecord.md`.

1. Attribute blocks against the window: the fold evicts the whole scene block
   a commit repaints. Done (#1541).
2. The stale-column test checks partly visible columns, attribute bytes and
   animated cells (`NesStreamedBackgroundTests`). Done.
3. The column costs are pinned (`NesPackedColumnCostTests`). Done. The tests
   now bound each vertical blank's writes instead of each column's cost
   (#1681).
4. The one-call raw column prepare for static bands. Done (#1544, #1562).
5. The unrolled commit, two columns a vertical blank, shared by the priority
   above. Done (#1545).
6. The lead, its trims and its pairs. Done (#1546, #1589, #1588).
7. The walk clamped to the window. Done (#1547).
8. The NES walk cap of 16 for cameras with a lead. Done (#1548).
9. The Game Boy window and lead for unpacked cameras that stream no rows.
   Done (#1549); retired by #2153, which keeps the unpacked camera's queue.
10. NES rows across the window. Not done: the build refuses packed cameras that
    stream rows (#1601) until a redesign (#1602).
11. Game Boy rows across the window. No longer applies: #2153 retired the
    Game Boy window.
12. Only if step 4 misses its target: the column-major visual plane for NES raw
    packs. Not needed.
13. Every NES packed camera that streams columns takes the lead, activated
    scenes with a Tiled animation that rewrites tiles included; the sliced
    prepare and the prefetch of cameras without a lead are retired. Done
    (#1628).
