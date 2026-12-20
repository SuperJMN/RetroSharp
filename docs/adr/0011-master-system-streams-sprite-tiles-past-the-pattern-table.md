# ADR 0011: Master System streams sprite tiles past the pattern table

- Status: Superseded by per-actor double-buffered VBlank paged sprite assets (#4587; see `docs/MasterSystemTarget.md`, "Paged Sprite Assets")
- Date: 2026-10-03

> **Superseded (#4587):** Whole-program sprite tile streaming (128 buffer tiles
> for all hardware sprites, 512-tile single-bank cap, `RS2010` warnings, and
> isolated-with-fallback `if/else` slot sharing) has been retired and replaced
> by per-actor double-buffered VBlank paged sprite assets planned by
> `SpriteTilePlan` (`Portable2DMasterSystemPagedSprites`). Only assets promoted to
> `paged` residency pay VBlank tile uploads, while resident and per-scene
> sprites stay static in VRAM at zero per-frame upload cost, and paged frames
> pack across multiple 16 KiB Sega mapper ROM banks. The historical design and
> recorded `frost-arena` wait bounds (median 4, longest 18 frames on `sms`)
> remain below for reference.

## Context

The Master System VDP cannot flip sprites, so `sms` stores a mirrored copy of
every frame a draw may flip (see `MasterSystemTarget.md`). The sprite pattern
table at `$2000` holds 192 tiles before the name table at `$3800`. With the
explicit layout form, `benchmarks/frost-arena` needs 423 tiles. The game
draws enemies with a runtime `flipX` (facing) and `flipY` (state), so the demon
and snowball art need all four orientations. The `sms` build failed with
"sprite assets need 423 tiles … but the sprite pattern table holds 192"
(#1149, split from #1141).

The options were:

- **Another VRAM window.** Putting the sprite patterns at `$0000` gives 256
  tiles, with the background moved past them. That is not enough for 423.
- **A better diagnostic.** Keep the limit and suggest removing flips. That
  needs the game's source to change.
- **On-demand loading.** Keep the tiles in ROM, which already holds the mirrored
  copies, and upload the tiles of the frame and flip a draw shows when it
  changes. This needs room in VBlank.

## Decision

On `sms`, when the sprite assets' tiles, mirrored copies included, exceed the
pattern table, draws stream them, and the build says so with a warning.
Programs that fit keep today's code, so their ROMs do not change.

- **Two tiles per hardware sprite.** With 8x8 sprites, each hardware sprite
  owns tile `s` and tile `64 + s`. A draw shows one buffer while a new frame
  loads into the other. Streaming needs 128 tiles of VRAM, whatever the art.
- **One owner per sprite.** Every draw site keeps sprites of its own, even
  across the arms of an if, so a sprite's buffers belong to one draw.
- **A small, resumable upload.**
  - A draw that asks for another frame or flip queues it to load into its
    other buffer, unless a load is already in flight: that one finishes first.
  - Each frame end uploads queued tiles in VBlank, before the sprite table,
    and visits at most 3 queued draws. It serves them first come, first served,
    and resumes on the next VBlank. The budget is 2 tiles, or 6 when the VBlank
    has room (see Budget).
  - A frame whose tiles are all in becomes the shown one. The frame shown
    before stays in its buffer, now the other one. The sprite table uploaded in
    that VBlank still points at the old buffer, and the next loop draws the new
    one.
- **Reuse before loading.** Asking for the frame the other buffer still holds
  swaps the buffers at once, with no upload: an animation going back and forth,
  or a flip undone. A load in flight is never cancelled, so each draw is queued
  at most once and every load completes; a frame asked for meanwhile waits for
  it, and once both frames are loaded, a draw alternating between them swaps
  without loading. A frame without pieces needs no tiles, so it shows at once.
- **A whole frame, never a mix.** Until its new frame is in, a draw keeps
  showing its previous one, at its new position. Before its first frame is in,
  it shows nothing.

### Budget

The VBlank is shared. The frame end also uploads the sprite table, and after it
come a camera edge and animated tiles. Runtime tilemap writes come before it.

- **History.** A first version uploaded a draw's whole frame at once (up to 12
  tiles, about 36 lines). That pushed `frost-arena`'s camera writes into the
  picture, so the budget became 2 tiles.
- **Revision, from #1155.** A VBlank that writes no camera edge leaves its room
  to the upload. In `frost-arena`, the tightest VBlanks are always the ones
  with an edge (a row there costs about 19 lines). The upload takes more tiles
  when:
  - the program uses neither tile animation nor runtime `Tilemap.Set`, which
    also need the VBlank (a program with either keeps 2 tiles);
  - and the camera writes no edge in that VBlank. Since #1571 the camera is
    applied in two phases: `Camera.Apply` only steps the camera and marks the
    column and the row its step brought into view, and the frame wait writes
    them after the sprite table. So the upload reads the edges its VBlank
    writes; a program without a camera, or whose camera writes no edges, has
    nothing to read.
- **How many more tiles.** As many as the cheapest edge the camera may write
  pays for, counted on the emitted code:
  - a tile costs at most about 760 cycles;
  - a larger upload may visit 2 more queued draws, about 400 cycles each;
  - a row costs at least about 3,950 cycles (32 cells at 114, plus about 300
    to set it up), and a column 161 cycles a row.
  - So a row or a 25-row column makes room for 4 more tiles (6 in all, the
    most), and a 10-row column for 1 (3 in all). A program with no edges takes 6.
- **Two edges, from #1171.** A camera that steps on both axes at once writes a
  column and a row in the same VBlank. With 2 tiles uploaded as well, the Game
  Gear's `frost-arena`, whose window follows the hero on both axes, wrote its
  last name table cells on the first lines of the picture. A VBlank that writes
  both edges uploads no tile, and the queued frames wait one more frame.
  - Measured in `frost-arena`: a VBlank with 6 tiles and no edge ends its
    writes at least 16 lines before the picture, and one with an edge and 2
    tiles at least 12 lines before it. The frame end itself adds about 50
    cycles.
- **The edges known, from #1571.** Before the two-phase camera, `Camera.Apply`
  stepped the camera after the frame wait, in the same VBlank as the upload, so
  the frame wait asked the camera before it waited whether its step would cross
  a tile (`camera_edge_ahead`), and after a larger upload `Camera.Apply` wrote
  no edge: a camera moved since the frame wait took no step that frame, and a
  target set since was stepped toward on the next frame, so a loop that set its
  target after the wait saw its camera wait a frame as it set off and trail a
  frame behind until the next edge. With the edges marked before the frame
  wait, the guess, the camera's wait and the trailing are gone, and every step
  the upload sees is the one its VBlank writes.

### Considered for #1155 and not adopted

- **Assets kept resident.** The 64 tiles from 128 that streaming leaves free
  could hold small assets. In `frost-arena` those are the shot and status
  draws, which loaded only once or twice in 900 frames: the latency is in the
  hero and the enemies, whose art does not fit.
- **A generic priority (flips first, smaller first, or an SDK hint).** This was
  not measured. With the larger budget on every VBlank without an edge, the
  hero's longest wait drops from 96 to 18 frames. Every order rule would make
  some draw wait behind others for good.

## Consequences

- `frost-arena` compiles for `sms` from its unchanged source, and its streaming
  keeps every video write outside the picture.
- Game Boy and NES do not change, and neither do `sms` programs whose sprites
  fit the pattern table.
- Frame changes show late, and the cost is visible in `frost-arena`.
  - A 12-tile frame takes two VBlanks without a camera edge, six with edges.
  - Many draws changing at once share the queue.
  - A game whose loop overruns the frame reaches its frame end, and so its
    upload, only every other frame.
  - The 900-frame script of the `frost-arena` streaming test, with 2 tiles a
    VBlank:
    - the hero had a frame loading in 80% of its frames, with a median wait
      of 13 frames and up to 96;
    - the enemies waited a median of 20 to 23, up to 58.
  - The same script, with 6 tiles in VBlanks without an edge:
    - the hero has a frame loading in 36% of its frames, with a median wait
      of 4 and up to 18;
    - the enemies wait a median of 6 to 16, up to 27.
  - Gameplay and positions are never delayed: a waiting draw keeps moving with
    its previous frame. Animations faster than their frames load show fewer of
    their frames.
- A camera that scrolls both ways writes a column and a row in the same VBlank,
  besides the 2 streamed tiles. With three 24x32 streamed draws changing every
  frame, that already writes into the picture with 2 tiles, before and after
  this revision (#1160).
- A streaming program reserves the sum of its if/else arms' sprites rather than
  the larger arm, against the VDP's 64. `frost-arena` goes from 40 to 58.
- More than 512 streamed tiles, the 16 KiB bank the upload reads from, fail with
  a diagnostic.
- Streaming adds RAM state at `$C300-$C552`, about 500 bytes of routines, and
  two bytes per piece for each frame's tile offsets.

### Revision: fallback slot sharing across exclusive `if/else` arms (#4556, #4563)

Keeping one owner per draw prevents mutually exclusive `if/else` arms outside a
multi-pass counted loop from sharing hardware sprites. Multi-room games whose
single-frame sprite demand fits comfortably in 64 sprites fail with `RS1700`
once their sprite assets cross into tile streaming, even though the rooms never
draw on the same frame.

- **Single-walk placement with fallback (`SpritePlacementPlan`, #4563).**
  Hardware sprite placement walks `Main` once to build a placement tree and
  applies `SpriteSharingPolicy.IsolatedWithSharingFallback`: it first lays out
  the tree with one owner per draw outside same-loop multi-pass bands. Whenever
  that fits within 64 hardware sprites (such as `benchmarks/frost-arena`), the
  build keeps one owner per draw and emits identical code with zero extra RAM
  or runtime cost. Only when that layout exceeds 64 does it re-lay out the same
  tree sharing slots across mutually exclusive `if/else` arms (matching Game
  Boy and non-streaming Master System) and record the sharing branches by
  `Sdk2DBranchSite`. If the fallback still exceeds 64, `SpritePlacementPlan`
  reports the standard `RS1700` overflow error. Lowerers read slots directly
  from the plan instead of reserving during emission.
- **Per-`if` invalidation on arm switch.** For each non-constant `if/else`
  whose arms reserve overlapping slots outside a same-loop multi-pass band
  share, the compiler reserves one pinned byte of compiler-owned RAM (reported
  in `CompilerStorage`, cleared to `0` at boot) recording the last active arm
  (`1` for `then`, `2` for `else`). Same-loop multi-pass band shares are
  excluded because distinct passes of one frame run both arms on aligned slots
  without corruption.
  - At entry to each arm, `LD A,(region) / CP arm / JR Z,same` skips the reset
    in 32 T-states when the running arm has not changed.
  - When the arm changes, the arm records its id and calls
    `sprite_stream_reset` in the fixed region over the shared slot range
    `[lo, end)`, where `lo` is the lowest first sprite and `end` is the highest
    overlap end across all overlapping pairs between the two arms. Every
    overlapping slot — including misaligned layouts (such as a 16-sprite draw
    vs a 4x4 banded loop) and every overlapping band of an `ownsBands` loop —
    has its first sprite in `[lo, end)`.
  - `sprite_stream_reset` clears `ShownFrames` and `OtherFrames` for every slot
    in `[lo, end)` to `0` ("nothing loaded"), and points any slot with a
    non-zero `LoadingFrames` entry at `Z80FamilySpritePieces.EmptyFrameLabel`
    with `LoadProgress` zeroed so `EmitStreamUpload` drains that queued entry
    in zero tiles on its turn without modifying or disturbing `QueuePage`.
  - Nested sharing `if/else` statements compose because an outer arm switch
    leaves every overlapping inner slot in the valid "nothing loaded" state
    before the inner arm executes.
- **Warning.** Each sharing `if/else` emits an `RS2010` (`SpriteTileStreaming`)
  warning naming the branch and the draws sharing its range, advising against
  alternating arms every frame or running both arms in one frame.
- **Targets and guards.** Applies to `sms` and `gg`, guarded by
  `MasterSystemSpriteStreamingTests` (misaligned overlap and nested branches on
  both targets, mid-load arm switch while entries are in flight in `QueuePage`,
  `ownsBands` inside a shared arm, and the `RS2010` sharing warning and
  non-sharing zero-overhead boundary).
