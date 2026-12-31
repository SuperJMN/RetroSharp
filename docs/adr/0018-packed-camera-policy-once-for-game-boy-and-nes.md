# ADR 0018: The packed camera's policy is written once for Game Boy and NES

- Status: Accepted; D3 (step 3, closed as not planned) and NES packed row
  streaming (step 5) are not built
- Date: 2026-10-24
- Amends: ADR 0016 D5, "What is not unified" (its exclusion of the packed
  camera's window policy from the shared plan), for the packed camera only
- Revises: roadmap #1641, whose per-machine camera strategies this ADR moves,
  for the packed camera only

All line numbers and counts refer to master on 2026-10-24. Paths are under
`src/RetroSharp.GameBoy/` (GB), `src/RetroSharp.NES/` (NES),
`src/RetroSharp.Z80Family/Sdk/` and `src/RetroSharp.Sdk.CompilerModel/Sdk/`.
`GB.` stands for `GameBoySdkOperationLowerer.` and `N.` for
`NesSdkOperationLowerer.`.

## Note (#2153)

Issue #2153 retired the Game Boy unpacked camera's column window, as the owner decided on the census of
camera modes (#2151): the unpacked camera keeps the queue that a crossing fills, and the Game Boy has two
cameras, packed and unpacked. `GB.ColumnWindow.cs`, `LeadsColumns`, `LeadTarget`, `LeadLeft`, `LeadRight`,
`FillDirection`, `WalkCrossings` and the window's walk checks no longer exist. This text keeps the master of
2026-10-24 that it counted; wherever it says that the GB packed window reuses the bookkeeping of
`GB.ColumnWindow` (D3, step 3), step 3 writes that bookkeeping for the packed camera itself, and the
`LeadsColumns` rows of the census no longer count.

## Context

Issue #2138, under roadmap #2087. The packed camera is the camera that walks a
`WorldPack`. Game Boy and NES each implement it in full.

- ADR 0016 puts the semantics once (layer 1, immutable plans in
  `RetroSharp.Sdk.CompilerModel`), the emission per CPU family (layer 2) and the
  hardware per machine (layer 3). #1641 unified what the SDK promises but left
  "camera strategies, video writes and VBlank shares" per machine, and
  `Collision_and_streaming_lowerers_are_excluded_from_duplication_candidacy`
  keeps the sibling-duplication detector from flagging them.
- Already shared by both targets: `SdkCameraStreamPlan`, `SdkCameraStepPlan` /
  `SdkCameraStepTarget`, `PackedCameraSlotSchema`, `PackedCameraStateProtocol`,
  `SdkCameraInit`, `SdkVerticalRepeat`, `SdkCameraStreamingFeatures` and the
  WorldPack format files. They hold geometry, cursors and the stop rule. They
  hold no window, lead or restart policy.
- Already shared by both targets, as the migrated families `Scene.SetTile` and
  `Scene.Collect` of `SdkOperationFamilyLedger`: the layer-1 plans
  `WorldTileChanges`, `WorldTileChangePlan`, `WorldCollectibles`,
  `WorldCollectiblePlan`, `WorldRedrawTarget` (what a streamed column and a
  streamed row redraw beside their own writes), `WorldRedrawRing` and
  `WorldRedrawStaleness`, with `Z80FamilyTileChanges`, `Z80FamilyCollectibles`
  and `Z80FamilyRedrawQueue` on the Z80 side. The families name GB and NES roots,
  including the packed-column patch sites `EmitCollectiblePatchSlots` (GB) and
  `EmitCollectiblePackedPatch` (NES). Invalidation by tile change, collect and
  animation extends these plans. It gets no record of its own.
- Shared by GB and SMS/GG only, not by the NES: `Z80FamilyCameraEdges`,
  `Z80FamilyEdgeLists`, `Z80FamilyColumnLists`, `Z80FamilyRowLists`,
  `Z80FamilyCameraStep` and the emitters of the two families above. A step that
  edits one of them adds the criterion that the SMS and GG ROMs stay identical.
- The window and lead policy exists twice: in the NES packed camera (ADR 0015)
  and in the GB unpacked camera (#1549, `GB.ColumnWindow.cs`). The GB packed
  camera has neither (#1604). It has instead, on diagonal programs, a column
  prefetch with a slot rule of its own (`EmitPrefetchPackedDiagonalColumn`,
  #1714), and a walk capped at 8 px a call (`PackedCameraStepTarget`).
- The GB packed camera streams columns and rows with no window. The NES packed
  camera streams columns only: a static band of at most 40 rows, a ring of 64
  columns, a lead of 16. No packed NES camera streams rows
  (`NesPhysicalFrameScheduler.cs` 65, 74; the build refuses it in
  `RequireSupportedFourScreenPackedCamera`).
- The GB camera has three variants chosen in `EmitApplyCamera`: packed
  (`usesPackedCameraRuntime`), window (`LeadsColumns`, which requires
  `!usesPackedCameraRuntime`, `GB.ColumnWindow.cs` 45) and plain unpacked. The
  packed one has a diagonal variant (`ProgramQueuesDiagonalStreaming`).
- Out of this ADR's migration: the unpacked cameras, that is the GB window
  (#1549, `GB.ColumnWindow`) apart from the part step 3 shares,
  `GB.StreamingRuntime.cs` (the unpacked column and row streamer), the NES
  unpacked and four-screen camera and `NesRawColumnCommit` (its VBlank price,
  mapper 0).
- Master System and Game Gear do not use `WorldPack` (ADR 0007). They are out of
  scope.

## Decision

Rule for the whole ADR: a policy that decides what the SDK promises is written
once, in a layer-1 plan. What depends on an address, a cycle price, a ring size
or an instruction set stays per machine. A field enters a plan only when two
readers use it.

**D1. Invalidation goes through the existing plans.** What a `Scene.SetTile`, a
`Scene.Collect` or a tile animation does to a confirmed column is read from
`WorldRedrawStaleness`, `WorldRedrawTarget`, `WorldCollectiblePlan` and
`WorldTileChangePlan`. The animation event becomes a source of staleness, and
the choice between patching and redoing a column is read from the plan by both
targets. No new record. (Census piece 5, step 1.)

Step 1 (#2148) wrote the compile-time half: whether the packed camera patches
its queued edge lists in place (columns, and rows on the GB) is
`WorldRedrawTarget.PatchesQueuedColumns`, read through
`WorldCollectiblePlan.PatchesQueuedColumnsFor` by the GB and the NES. The run-time half (patch a column with an uncommitted list, else enqueue)
is emission and stays per machine. Animation stays out of
`WorldRedrawStaleness`: the GB animation rewrites tile patterns, not tilemap
cells, so no confirmed column goes stale and the NES is the only reader; the
NES keeps one definition of "rewrites tiles" (`NesTiledAnimationPlan.RewritesTiles`).
The lead's window decisions stay on the NES, since #2145 was closed as not
planned.

**D2. A run-time `Camera.Init` is a placement.** It is lowered as a placement
with a full redraw, through the placement of `SdkCameraInit` that already
prepares the camera before Main. There is no `SdkCameraRestart` record: the
addresses a restart clears stay per machine (the NES `EmitResetCommittedState`
and the GB `WorldActivationResetRanges`, whose one range also holds non-camera
state and is read by tests). (Piece 6, step 1.)

**D3. One column-window policy, `SdkColumnWindowPolicy`.** It holds the ring
columns, the visible columns and the lead, and the rule over them: write ahead
of the camera until a side holds `lead` columns past the visible ones, never
past the ring, and trim the opposite side. Each machine states ring, visible
columns and lead in a layer-1 facts record, as it does for `WorldRedrawTarget`
(the lead is 8 on GB and 16 on NES, so it is a fact and not a shared constant).
The record carries no attribute blocks, no staging size and no 40-row band;
those are hardware. Two readers land together: the NES packed camera and the GB
packed camera. (Piece 4, step 3.) The GB side follows these rules.

On the GB the window is the packed camera's single look-ahead and its single
walk rule, following ADR 0015: the camera moves only over columns written
ahead, or over the edge column it requests, as today. It therefore replaces two
paths of today's packed camera: the diagonal column prefetch with its slot
rule, and the horizontal walk cap of 8 px a call where the window bounds the
walk. Each goes only if the window meets the criteria of step 3; otherwise the step says
that it stays and why.

- **One predicate.** The GB window has one predicate, `LeadsColumns`. It keeps
  its shared clauses `StreamsColumns`, `ProgramMapWidth > 32`,
  `!RepeatsWorldVertically` and `!CollectStreamsRows`. The clause
  `!usesPackedCameraRuntime` and the row clause become one:
  `(usesPackedCameraRuntime || <today's row clause>)`. There is no second
  predicate `LeadsPackedColumns`: every gate of `GB.ColumnWindow` is keyed on
  `LeadsColumns` (the window initialization, the activation state, the walk
  checks and the collect trim), and a copy would have to be kept in step with
  it. A packed game that collects or sets tiles through a path that streams rows
  (`CollectStreamsRows`), or that repeats its scene vertically, gets no window.
  A packed game that collects and moves vertically therefore has no window,
  if step 3's criterion 4 shows the clause is needed for packed programs (the
  last bullet there); otherwise the clause is not applied to them.
  Runner and runner-lift pass the other clauses: they do not repeat vertically,
  they do not collect or set tiles, and their maps are wider than 32 columns.
- **Row requests collapse the window.** A packed row is only as wide as the
  screen (21 tiles, 23 on the diagonal), so a column written ahead would miss
  the rows written after it. At every row request in the packed case the window
  collapses to the visible columns (`EmitCollapseWindowToRowBody`: `LeadLeft`
  and `LeadRight` back to the visible columns), for a scene of any height. The
  lead columns then count as unwritten and the fill writes them again. The head
  start holds while the camera crosses no row and refills while it moves
  sideways. This costs no VBlank time and is safe by construction. It stays only
  if the step 3 criterion on runner and runner-lift is met.
- **The fill uses the column queue the crossing uses.** A lead column is a
  packed column. The fill requests it with `EmitRequestPackedColumn`, which
  prepares it into a packed slot on the main thread (about 4,600 T-cycles), and
  queues it with `EmitQueuePreparedPackedColumn` into the column queue that the
  crossing already fills (`ColumnQueueKind` and `ColumnQueueCount`,
  `GB.ColumnWindow.cs` 231-233): `PendingStreamKind`/`Count` on a program that
  streams one axis, and on a diagonal program `PendingDiagonalColumnKind`,
  `Count`, `Slot` and `Direction` with their `Second` entries. Runner and
  runner-lift are diagonal (`Camera.Follow` gives both axes):
  `EmitApplyPackedCamera` hands them to `EmitApplyPackedDiagonalCamera`, which
  commits the column queue and the row queue together (about 1,410 T-cycles for
  21 tiles). There is no second queue and no second commit. The fill is queued in
  `camera_apply` after the commit.
- **The queue order and the release.** Entries of the column queue commit in
  order, and the reverse cancel (`EmitTryCancelPackedReverse`) removes only the
  last entry. Three rules follow.
  1. A fill is always the last entry of its queue, and the queue holds the
     number of its trailing fills. A fill never commits before a pending edge.
  2. An edge that arrives while fills are queued drops them all first, before
     the reverse cancel runs and before the edge asks for a slot, so the cancel
     and the `held` branch (`GB.CameraMovement.cs` 566-567, which stops the
     camera for the frame) see edges only. The dropped fills are requested again
     later. The turn of the fill and the collapse of the window drop fills the
     same way; they no longer clear the whole queue (`EmitDropQueuedColumns`
     does today), which would also drop a pending edge and leave its slot held.
  3. One slot rule. A fill takes any free slot, and an edge request that finds
     no free slot releases a resident fill through the existing `EmitReleasePackedSlotIfMutable` (a slot that is
     `Resident`, not yet committed) and removes its queue entry as the reverse
     cancel does (`EmitReleasePackedQueuedSlot`). On a diagonal program a
     column, a row and a fill can all be due together, so a fill must never keep
     a slot an edge needs. This replaces the rule `EmitJumpUnlessBothSlotsFree`
     of the diagonal prefetch (#1714), which retires.
  A dropped fill that never committed needs no repair of the window: the window
  widens only after a column reaches the tilemap
  (`EmitColumnWindowCommitted`), and the next fill column is `LeadRight` or
  `LeadLeft` plus the number of columns queued (`EmitQueueLeadColumns`), so
  removing the queue entry is enough. This was chosen over switching fills off
  on diagonal programs, because runner and runner-lift stream both axes and
  would get no window at all.
- **One look-ahead.** The window fill is the only code that requests a column
  before a crossing needs it. The diagonal column prefetch
  (`EmitPrefetchPackedDiagonalColumn`, `DiagonalColumnPrefetchLatch` and the
  `DiagonalVerticalMotionCountdown` that arms it) folds into the fill: what is
  written ahead is what `LeadRight` and `LeadLeft` say, so no latch is kept. The
  prefetch only ran for a camera that had moved vertically a moment before; the
  fill has no such condition, and its cost is held by the one-prepare rule
  below. The diagonal row prefetch (`EmitPrefetchPackedDiagonalRow`)
  is not part of the window and stays. It decides whether X ends this frame
  from `CameraStep(config).Horizontal.MaxPixels` (`GB.CameraMovement.cs` 401,
  410); it keeps reading the walk's real reach this frame, 8 px when the
  window does not hold the next column, not the raised cap, so it does not
  prefetch a row a frame early.
- **The walk is bounded by the written window.** The packed walk's horizontal
  cap of one committed column per vertical blank, 8 px a call, goes where the
  window bounds the walk, and only there. `PackedCameraStepTarget`
  (`GB.CameraMovement.cs` 22-32; a target fact of layer 1 under ADR 0016 D5)
  carries three figures: `HorizontalEdgesPerFrame = 1`, `VerticalEdgesPerFrame = 1`
  and `CommitsColumnAndRowTogether = true`. `SdkCameraStepPlan` turns the edge
  counts into per-axis `MaxPixels` (`SdkCameraStepPlan.cs` 145-148) and
  `Z80FamilyCameraStep` emits them. Only the horizontal figure changes, to
  `LeadsColumns ? MaximumCrossingsPerApply : 1`. The other two stay, each for
  its reason: rows have no window, so a row walks one crossing a frame while one
  edge commits, or the camera that `Sprite.DrawWorld` subtracts runs ahead of
  the scroll (#1576); and `CommitsColumnAndRowTogether` records that a packed
  column and row fit one vertical blank (#1714) and decides `EdgesTakeTurns`.
  A packed program with no window (for example one whose scene repeats
  vertically) keeps 8 px a call. Where the window holds, the walk uses its reveal check and
  crossing check (`EmitRevealRightRoutine`, `EmitCrossingRoutine`): inside the
  written window a walk crosses up to `MaximumCrossingsPerApply` tiles a frame
  (2, that is 16 px, the unpacked camera's figure in `docs/GameBoyTarget.md`);
  a crossing the window does not hold asks for its column as an edge as today,
  at 8 px a frame, and the walk stops at the next one. The camera
  `Sprite.DrawWorld` reads stays on the scroll the screen shows (#1576).
- **At most one prepare per frame, counting the walk's.** Edge prepares run in
  the walk (`Camera.SetPosition`, then `EmitRequestPackedColumn`, then
  `worldpack_prepare_edge`, `GB.CameraPackedRequests.cs` 40), not in
  `camera_apply`. A diagonal walk can prepare a column edge and a row edge in one
  frame. The walk therefore sets a flag whenever it prepares, and the fill reads
  it: a frame whose walk prepared anything queues no fill. The fill is a spare
  prepare in a free frame, never an extra one. This ties the margin to the cost:
  the heaviest runner-lift frame has 1,292 T-cycles of margin and one prepare
  costs about 4,600, so a fill may not be added to a frame that already
  prepared.
- **A fill yields to animation.** A fill's commit takes the VBlank only after
  the pending edge and within the ADR 0017 share (`PackedEdgeCopyTCycleBound`),
  and it yields to an animation upload, so the lead refilling never delays an
  animation (the #1604 test).
- **A written lead column stays valid.** A tile change or a collect in a lead
  column trims the window as the unpacked camera does, and patches a resident
  slot through `EmitCollectiblePatchSlots`.
- **What of `GB.ColumnWindow` is reused.** The bookkeeping and its RAM
  (`LeadLeft`, `LeadRight`, `FillDirection`, `WalkCrossings`), `EmitWidenWindow`,
  the reveal and crossing walk checks, the collapse, the activation state, and
  the fill's arithmetic (which column comes next, the scene's ends, the wide
  cursor), factored out of `EmitQueueLeadColumns`. The unpacked sink
  (`EmitQueuePendingColumn`, `PendingStreamDouble`, `EmitCommitPendingStream`)
  stays for the unpacked camera.
- **Settled by measurement in the step:** (1) the heaviest runner-lift frame
  keeps at least the 2-line margin with the fill; (2) the GB lead value, the
  largest that the ADR 0017 share and the staging bytes allow, taken as a fact;
  (3) how often the lead is full on the runner and runner-lift walks given the
  collapses, reported as a figure. If (3) shows the lead empty most of the time
  on tall scenes, the step reports it, and the alternative of rows as wide as
  screen plus lead (about 40 T-cycles a tile and the staging bytes of a wider
  row) goes to a new issue.

How each rule is enforced and tested is in the criteria of step 3. The exact
emission is left to the step 3 sub-issue.

**D4. The stop rule and the seeded rows are written once.** The stop is where
the column's rows cover the scene or the named band, for the packed and the raw
camera, in `SdkCameraStepPlan`. It replaces the target flag
`StopsAtFullColumnBand` and `ColumnBandRows`. The seeded rows come from the
buffer height in `SdkCameraStreamPlan`, replacing the four copies of the rule.
No new record. (Pieces 7 and 9, step 2.)

**D5. `SdkCameraTurn`** (the order in which edges are served when more than one
is due) enters the plan only in step 5, when the NES packed camera streams rows
and is the second reader. Today only the GB reads it. (Piece 12.)

**D6. The `Wide` flags stay in `SdkCameraStreamPlan`.** Every site reads them
from it. Byte or word emission is a CPU fork on a shared value. (Piece 8.)

**D7. What stays per machine.**

- Slot addresses, wait loops, cycle prices and the VBlank share (ADR 0017).
- Staging layout addresses, PRG or WRAM placement and the structure of the
  caches.
- Byte or word emission, SM83 or 6502 code for the format.
- The NES restart stores and the GB `WorldActivationResetRanges`.
- Nametable mirroring, ring sizes, tilemap and four-screen sizes (32, 60), the
  40-row static band, attribute blocks, CHR banks, OAM.
- The corruption guards of rows 18 and 19, until their invariant is proven.
- The refusals that state a hardware limit, such as
  `RequireSupportedFourScreenPackedCamera` (the 40-row staging, four-screen
  nametables), inside the pinned `LegacyOwnTextErrors` count until step 5
  retires or moves them.

**D8. Amendment of ADR 0016 D5, and the brake.** The exclusion of the
streaming lowerers from duplication candidacy stays as it is. It belongs to the
sibling-duplication detector, which looks for similar-looking code and cannot
tell policy from emission. What changes is that the packed camera's window
policy is a plan in the ledger, so computing it in a lowerer is caught by the
table-builder ratchet. The brake uses the existing ledger
(`SdkOperationFamilyLedger`) and `SdkSemanticsBrakeArchitectureTests`, with no
new machinery.

- A migrated family does not fit: `ApplyCamera` and `map_stream_column` sit in
  the per-machine family "Camera commit and streaming", which SMS shares, and
  `A_migrated_family_names_a_root_on_every_target_and_its_emitters_and_ports`
  demands a root on every target, an emitter and a port of a migrated family.
- `SdkColumnWindowPolicy`, and any other new plan of this migration, joins the
  `Plans` of the family "Camera commit and streaming" (today only
  `SdkCameraStreamPlan`, `SdkOperationFamilyLedger.cs` 203). The existing
  `LegacyTableBuilders` ratchet reads every family's `Plans` and flags a target
  method that takes such a plan and returns what it computed from it. A target
  that computes the window from the plan fails with the message that says to
  compute it once in the plan.
- Refusals: `Target_lowerers_gain_no_error_text_of_their_own` already pins
  `LegacyOwnTextErrors` (gb 7, nes 12) over each target's whole SDK lowering,
  camera included. Nothing is added. Step 5 lowers the NES count if the
  remaining hardware refusal moves into the plan.
- A getter "read" check (the packed camera reads the plan at all) is kept only
  if it is one small test. Its limit is stated with it: a value copied into a
  local passes.
- Limits: a void emitter that takes the plan and computes inside is not flagged
  (the ratchet sees returns). A literal re-inlined in an emitter, for example
  `builder.CompareImmediate(16)`, is not caught, because 16 is also a hardware
  value. A new constant in a lowerer is not counted. Review and the step 3
  emulator tests carry those.

**D9. Mechanisms: invariant, guard, targets.**

- Window and lead: every column on screen was written before the camera reaches
  it; ADR 0015's tests and #1604's; GB, NES.
- One look-ahead on the GB: a fill is the last entry of its queue, an edge drops
  the queued fills before it asks for a slot, and a fill never commits before a
  pending edge; the edge-over-fill and reversal tests of step 3; GB.
- Invalidation: a confirmed column that a tile change or a collect touches is
  patched or redone before it shows; the Collect and SetTile tests on the frozen
  runner copies; GB, NES.
- Restart: an activation or a second `Camera.Init` leaves no slot, queue or
  cursor of the scene it replaces and shows the scene at the new position; an
  emulator test that activates a scene while a column is in flight and compares
  every visible cell with the new scene, and the cases of #1701 and #2124
  (`stage1`, `Camera.Init(312, 0, 40)`); GB, NES.
- Stop: the camera stops where the plan says and fills no edge past it, for the
  packed and the raw camera; the tests of #2110; GB, NES.
- Seeded rows: a short or repeating scene seeds the rows the buffer holds, the
  same on both targets; the existing preload and repeat tests; GB, NES.
- Streamed row: a row covers every column the screen shows, 33 with fine scroll
  (#2134's rule); the #2126 emulator test; NES.
- Reverse cancel (#1720): rows 18 and 19; the tests of #1720; GB, NES.

## Census

Verdict: S = SDK semantics, H = real hardware, M = mixed (the part is named),
K = keep per machine (a safety guard). An S part names the plan record that
carries it and the migration step that moves it; a part without both is not S.

| # | Piece | Game Boy | NES | Verdict | Evidence and plan record |
|---|-------|----------|-----|---------|--------------------------|
| 1 | Prepare and confirm (request, prepare, resident, release over two slots) | `GameBoyPackedCameraRuntime.cs` 7-316; `GB.CameraPackedCommit.cs` 9-355 (apply 9-88, prepare 174-290, validate 297-355); `GB.CameraPackedRequests.cs` 11-188; `GB.CameraMovement.cs` 534-547, 723-750 | `NesPackedCameraRuntime.cs` 158-830; `NesPhysicalFrameScheduler.cs` 92-120 (`NesPackedColumnCommit`) | M: the protocol is S and already shared (`PackedCameraStateProtocol`, `PackedCameraSlotSchema`); slot addresses and wait loops are H | Same states from the shared schema; they differ in addresses and in what the wait polls (LY vs the NMI flag). No new record, no step |
| 2 | Staging holes | `GameBoyRuntimeMemoryLayout.cs` 28, 572-575 (current 366, maximum 558 bytes; a Game Boy program with a camera allocates 558 since #2157); `GameBoyWorldPackRuntime.cs` 573-598 | `NesRuntimeMemoryLayout.cs` 26, 495-497 (current 360, maximum 616 bytes, start 0x0400) | H: the allocator is already one shared type (`WorldPackStagingLayoutAllocator`); base address and maximum are per machine | The 40-row cap of a NES column (`NesPackedCameraRuntime.MaximumColumnPayloadLength`, line 22) is this hardware limit. No record, no step |
| 3 | Chunk caches | `GameBoyWorldPackVisualLookupEmitter.cs` 105-341: 6 chunk slots (`VisualCacheSlotCount`, `GameBoyRuntimeMemoryLayout.cs` 465) with valid/chunk/age bytes (age at line 285) | `NesWorldPackVisualLookupEmitter.cs` 117-203 (`EmitDirectRawVisualRead`, banked per-cell cache); `NesWorldPackPrgHelpers.cs` | H: GB keeps chunk slots with ages, NES keeps a banked per-cell cache; the two structures share no rule | No record, no step |
| 4 | Window and lead (columns written ahead) | No window in the packed camera, but its one look-ahead: on diagonal programs the column prefetch `EmitPrefetchPackedDiagonalColumn` (`GB.CameraMovement.cs` 486-532, called at 209), armed by `DiagonalVerticalMotionCountdown` and latched by `DiagonalColumnPrefetchLatch`, with its slot rule `EmitJumpUnlessBothSlotsFree` (534-547, #1714; `docs/GameBoyTarget.md` 393-395), and a walk capped at 8 px a call (`PackedCameraStepTarget`, 22-32; `docs/GameBoyTarget.md` 388). Unpacked only: `GB.ColumnWindow.cs` 49-431, `LeadTarget = 8` (line 26), activation state at 90 | `N.ColumnLead.cs` 1-929, `LeadColumns = 16` (55), `LeadScreenColumns = 33` (58); `N.StreamingRuntime.cs` 339-362 and `N.HeldPlace.cs` 16-27, 138 (uses `LeadColumns` and `LeadScreenColumns`: the window of 61-64 from `RingColumns - AttributeBlockColumns + 1`); GB `GB.HeldPlace.cs` 19, 50 (`HeldPlaceWalkColumns = 21`); ADR 0015 | M. S: write ahead of the camera until a side holds `lead` columns past the visible ones, never past the ring; trim the opposite side. H: ring size (32 GB, 64 NES), visible columns (21, 33), attribute blocks of 4 (`NesPackedCameraRuntime.AttributeBlockColumns`, line 35), which is why the NES window is 61-64 | Lead is 8 on GB and 16 on NES, so the lead is a fact each machine states in a layer-1 facts record (as `WorldRedrawTarget`), not a shared constant. Plan record `SdkColumnWindowPolicy` {ring, visible, lead}, read by the NES packed camera and by the GB packed window. The GB packed window reuses the bookkeeping of `GB.ColumnWindow` (`LeadLeft`, `LeadRight`, `FillDirection`, the walk checks) and the packed queue and commit; `LeadsColumns` is false for runner and runner-lift even without `!usesPackedCameraRuntime` (they stream rows), so step 3 makes it one predicate with a packed clause (D3). The window fill also folds in and retires the GB prefetch, its latch, its countdown and its slot rule, and replaces the horizontal 8 px cap by the window's reveal check where the window bounds the walk (D3). Attribute blocks stay per machine. Step 3 |
| 5 | What invalidates a confirmed column (`Scene.SetTile`, `Scene.Collect`, animation) | `GB.Collectibles.cs` (`EmitCollectiblePatchSlots`, 233); `GB.TileChanges.cs` 184, 367-370 (packed slots, through `Z80FamilyColumnLists`/`Z80FamilyTileChanges`); `GB.CollectibleRows.cs`; `GB.AnimationCameraQueries.cs` 1-174; `GB.BackgroundAnimation.cs` 1-95 | `N.Collectibles.cs` (`PatchesPackedColumns` 290, `EmitCollectiblePackedPatch` 297, enqueue 824, `EmitEnqueueBesideColumnLead` 1062); `N.TileChanges.cs` 93, 160; `NesPackedWholeColumnAnimation.cs` 1-224; `NesTiledAnimationRuntime.cs` | M. S: which columns are patched or redone and when a full redraw replaces a patch. H: price of the patch in the VBlank (ADR 0017) | Layer 1 already has the plans (`WorldTileChanges`, `WorldTileChangePlan`, `WorldCollectibles`, `WorldCollectiblePlan`, `WorldRedrawTarget`, `WorldRedrawRing`, `WorldRedrawStaleness`), and the ledger families `Scene.SetTile` and `Scene.Collect` already name the GB and NES packed-patch roots. The two animation-stopped symptoms are different bugs (#1927 and #2055 are GB-only ADR 0017 VBlank-share defects). The S part left is what the NES hand-writes beside these plans: the animation event as a source of staleness and its choice between patching and redoing a column. It extends `WorldRedrawStaleness` and `WorldRedrawTarget`; no new record. Step 1 |
| 6 | What restarts an activation or a second `Camera.Init` | `GameBoyWorldActivationAdapter.cs` `EmitResetTargetState` (~1246) and `EmitResetTargetStateCompact` (~1079), both looping over `GameBoyRuntimeMemoryLayout.WorldActivationResetRanges` (43-51) | `NesWorldActivationRuntime.cs` 783-840 (`EmitResetCommittedState`, a hand list of stores); `NesWorldActivationAdapter.cs`; `NesStreamedWorlds.cs` | H for the stores; the one S fact, that a second `Camera.Init` redraws in full (#1701, #2124), already has an owner | Verified: the GB range "packed-world state before banking" runs from 0xC13A for 0xC0 bytes (to 0xC1F9) and covers all of `PackedCameraState` (0xC14D-0xC1EA): slots, `Pending*`, `SelectedSlot`, `VisualCacheValid`, and also `CollisionMemoState` and the WorldPack scalars. It cannot act on a subset of groups, tests read it (`GameBoyWorldActivationTests.cs` ~341, `GameBoyRuntimeMemoryLayoutTests.cs` ~60), and the NES clears `SelectedSlot` to `NoSlot` (0xFF) by hand: the sets are hardware mappings. There is no shared restart set, so no record (a `SdkCameraRestart` record would have one reader). A run-time `Camera.Init` only writes RAM and queues (GB `GB.CameraStreaming.cs` 58, 118-137; NES `EmitCameraInit` into `EmitCameraStart`); #1701 says to lower it as a placement with a full redraw, as `SdkCameraInit.Setup` already prepares the camera before Main. Step 1 |
| 7 | Band and scene edges | `GB.CameraMovement.cs` 34-41 (`CameraStep`), 216-283 (`EmitCameraCross`), 548-653 (packed cross column and row); `GB.CameraEdges.cs` 70-139 | `N.CameraMovement.cs` 462-474 (`CameraStep`: `ColumnBandRows`, `StopsAtFullColumnBand`); `NesPhysicalFrameScheduler.cs` 60-80 (`UsesStaticColumnBand`, `PackedColumnRows`) | M. S: where the camera stops and which edge it fills. H: the 40-row static band | `SdkCameraStepPlan` carries the stop but the NES sets the target flag `StopsAtFullColumnBand` (`SdkCameraStepPlan.cs` 25, 133) and `PackedColumnRows` ignores the named band (#2110). Replace both with one rule: the stop is where the column's rows cover the scene or the named band, for the packed and the raw camera. Existing record `SdkCameraStepPlan`. Step 2 |
| 8 | More than 255 rows or columns | `WideColumnCursor` 18 lines in 9 files; `WideRowCursor`, `WideScrollX/Y` 0 | `WideColumnCursor` 25 in 8 files; `WideRowCursor` 2 in 2; `WideScrollX` 5 in 3 and `WideScrollY` 4 in 2 | S: one flag per axis in `SdkCameraStreamPlan`, already shared; byte or word emission is CPU | Every use is an emission fork on a shared value. No record, no step |
| 9 | Scene shorter than the screen | `GameBoyBackgroundWorld.cs` 239 (`Math.Min(worldMap.Height, 32 - streamY)`); `SdkCameraStreamPlan.cs` 126-135 | `NesBackgroundWorld.cs` 147-155, 242-279; `NesPhysicalFrameScheduler.cs` 74-76 | M. S: rows under a short scene read as the empty tile or, if the scene repeats vertically, as the scene again; the camera stops at the scene's end. H: 32 and 60 are the tilemap and four-screen sizes | The stop rule lives in `SdkCameraStreamPlan`/`SdkCameraStepPlan`, but the seed-rows rule `RepeatsWorldVertically ? N - streamY : Math.Min(height, N - streamY)` is written in four places: `GameBoyBackgroundWorld.cs` 239 (N = 32), `NesBackgroundWorld.cs` 154-155 and 278-279 (`SeededRows`, N = 60) and `NesPhysicalFrameScheduler.cs` 60 (`Plan.Buffer.Height - StreamY`). N is the buffer height, which the plan has. Seeded rows from the buffer height go into `SdkCameraStreamPlan`; no new record. Step 2 |
| 10 | Vertical repetition | `RepeatsVertically` 4 lines and `RepeatsWorldVertically` 11 in the camera files; sites `GB.CameraCommitBudget.cs` 203, 213, `GB.StreamingRuntime.cs` 32, 122, `GB.CameraStreaming.cs` 101, 277, `GameBoyBackgroundWorld.cs` 35, 44, 85, 90, 239 | `RepeatsVertically` 10 and `RepeatsWorldVertically` 8; sites `NesPhysicalFrameScheduler.cs` 18, 34, 40, 50, `N.CameraMovement.cs` 118, 133, 233, 287, 392, 473, `NesBackgroundWorld.cs` 43, 78, 83, 155, 279 | M. S: the wrap rule, already `SdkVerticalRepeat`. H: ring size and row price | Counts are lines of the counted set (see Method). The branches are ring-size and cost forks. No record, no step |
| 11 | Which axes stream | `ProgramQueuesRowStreaming` (`GB.CameraMovement.cs` 42; 4 lines in 3 files) | `CanStreamRows` (`NesPhysicalFrameScheduler.cs` 44, `N.CameraStreaming.cs` 292; 13 lines in 5 files), `CanStreamColumns` (13 in 4) | M. S: follows from `SdkCameraStreamingFeatures` (shared). H: mirroring and four-screen nametables decide it | NES packed streams columns only because of the 40-row staging; see rows 24-26 for its row-axis code, which no accepted program reaches |
| 12 | Diagonal turn order | `ProgramQueuesDiagonalStreaming` (24 lines in 8 files); `GB.CameraPackedCommit.cs` 88-174; `GB.CameraMovement.cs` 373-547; the turn holds `EmitHoldCrossingUntilItsTurn` (77-133) | none in the packed camera | M, GB only. That a diagonal step serves one edge a frame by turns is S, but only the GB reads it | No record while one machine reads it. `SdkCameraTurn` joins the plan in step 5, when the NES packed camera streams rows and is the second reader |
| 13 | VBlank budget and publication | `GB.CameraCommitBudget.cs` 1-319; ADR 0017 | `NesPackedCameraBudget.cs` 1-26; `NesWorldActivationCommitBudget.cs` 1-59; `NesFramePlan.cs` 215 (`RequireVideoSafeBudget`) | H | Cycle prices of VRAM and PPU writes are per machine |
| 14 | Whole-column animation prepare | `GB.BackgroundAnimation.cs` 1-95; `GB.AnimationCameraQueries.cs` 1-174 | `NesPackedWholeColumnPrepareEmitter.cs` 1-928; `NesPackedWholeColumnAnimation.cs` 1-224; `N.ColumnLead.cs` 112-115 (`RefreshesEnteringAnimatedRuns`) | M. S: when an entering column holds animated tiles (part of the animation event that extends `WorldRedrawStaleness`). H: the staging of tile ids | Only the NES has a prepare pass of its own. Step 1 for the S part |
| 15 | Sprites retained across a commit | `CommitPublishesSprites` (3 lines in 2 files), `RetainsSprites` (2 in 2) | `N.Sprites.cs` 40 | H: OAM DMA vs OAM page | Different sprite hardware |
| 16 | Raw `map_stream_column` / `map_stream_row` | none in the packed camera. `GB.StreamingRuntime.cs` (720 lines) is the unpacked camera's column and row streamer | none in the packed camera. `NesRawColumnCommit.cs` (221 lines) is the VBlank price of the unpacked camera (mapper 0), used at `N.CameraMovement.cs` 138 and `NesPhysicalFrameScheduler.ConfigureRawColumnCommit`/`RawCommit`, checked by `NesFramePlan.RequireVideoSafeBudget` | Out of the packed camera. The raw SDK calls are read in `RetroSharp.Sdk.Frontend/Sdk2DOperationCollector.Traversal.cs` 264-273 and `OperandReaders.cs` 90-108 (plus tests); the targets lower the internal `StreamMapColumn`/`StreamMapRow` operations (`GB.CameraStreaming.cs` 29, `N.CameraStreaming.cs` 8-50) | #1420 removes the SDK calls and keeps the internal operations: a frontend retirement that does not bear on the packed camera. No step |
| 17 | WorldPack decode and lookup | `GameBoyWorldPack{Runtime, DecoderEmitter, VisualLookupEmitter, Sm83Helpers, CollisionLookupEmitter}.cs` (4,670 lines) | `NesWorldPack{Runtime, DecoderEmitter, VisualLookupEmitter, PrgHelpers, Placement, CollisionLookupEmitter}.cs` (2,521 lines) | H: SM83 and 6502 code for one shared format | The format is shared (`WorldPack*.cs`); the code that reads it is per CPU. Step 4's closing count includes the collision lookup emitters because step 1 edits their invalidation reads |

Totals: 17 pieces. S or M with an S part that moves: 4, 5, 6 (only the run-time `Camera.Init`), 7, 9 (seed
rows), 14 (and 12 from step 5). H: 2, 3, 13, 15, 17. Already shared or no S part left: 1, 8,
10, 11. Outside the packed camera: 16.

### Defences and invisible paths (#1720 and others)

One row per item of #1720 and of its closing comment, so that no migration step
drops a corruption guard. K = keep (safety), P = moves with the plan, R =
retire when its invariant is proven (with `diff_roms.py` output), O = not the
packed camera.

| # | Item | Game Boy | NES | Verdict |
|---|------|----------|-----|---------|
| 18 | Reverse cancel: a reversal drops what is prepared and leaves no stale slot | `GB.CameraMovement.cs` 654-720 (`EmitTryCancelPackedReverse`), 723-750 (`EmitReleasePackedQueuedSlot`, `EmitReleasePackedSlotIfMutable`) | `NesPackedCameraRuntime.cs` 214-254 (`EmitReleaseReversedEdges`, `EmitReleaseReversedSlot`) | K: the invariant is a rule, the code is slot memory. No plan field. The GB "hold" helpers at `GB.CameraMovement.cs` 77-133 are not defences; they are the turn rule of piece 12 |
| 19 | Slot and tag validation before a commit | `GB.CameraPackedCommit.cs` 297-355 (`EmitValidatePackedSlot`, called at 210, 222) | `NesPackedCameraRuntime.cs` `EmitLoadPendingExpectedTags` 642 (call 341), `EmitValidateSelectedSlot` 669 (call 342), `EmitValidatePayloadLength` 778 (calls 343, 728) | K: #1720 left them "until the invariant is proven"; none is proven here |
| 20 | Palette cell of a source tile, layer bit | none | `NesBackgroundWorld.cs` 368 (`PaletteCellAtSourceTile`) | O: a world-loader path with no visible effect per #1720. No step touches it; its verdict stays with a standalone issue |
| 21 | Pending-column fold in the window | none (no window yet) | `N.StreamingRuntime.cs` 170-171 and 280-330 (`PackedColumnWindowFoldSubroutineLabel`) | P: moves with the window and lead in step 3, where the GB packed camera gets the same fold. The skip of a still-pending column is a safety condition and stays |
| 22 | Release of the pending column outside the lead | none | `N.ColumnLead.cs` 217-219 and 678-706 (`EmitReleasePendingColumns`) | R: a safety net. Step 4 retires it only if the step 3 test shows the lead trim makes it unreachable; otherwise it stays with that reason |
| 23 | Activation slot and cache reset | the ranges of piece 6 | `NesWorldActivationRuntime.cs` 828-836 | K: both machines keep their stores (piece 6); no plan field |
| 23b | `worldpack_initialize`, `copySourceHigh`, `AudioTickCount`, `ValidateCameraLifecycle` | `UnpackedCameraCommit.cs` 145 (`copySourceHigh`, unpacked, #2127) | `NesWorldPackRuntime.cs` 714 (carries the #1729 fix: stays) | O: not the packed camera. #2127 and #2128 own them |
| 24 | NES packed row axis: `NextAxis` slot selection | none | `NesPackedCameraRuntime.cs` 580 (`SettleStaticColumn` stores `Row`), 624-628 (`EmitSelectSlotForCommit` reads it) | Invisible today: the build accepts no NES packed camera that streams rows, so nothing queues a row request and the stored `Row` is never acted on. Live again in step 5 |
| 25 | NES packed row axis: `TileRowAddress` | none | `NesPackedCameraRuntime.cs` 468, 588-593 | Live, but for columns: it addresses each tile of a four-screen column. Not row code |
| 26 | NES packed row axis: `usePackedCamera && Plan.WideRowCursor` | none | `N.CameraStreaming.cs` 738, inside `EmitPrepareDownStreamRow` (called at 338 only when `CanStreamRows`) | Invisible today: `CanStreamRows` with a packed camera is refused (`RequireSupportedFourScreenPackedCamera`, `N.StreamingRuntime.cs` 75-83, reached from 52 and from `N.CameraMovement.cs` 150-153). Measured by reading the refusal and its tests (`NesFourScreenPackedCameraTests`, first theory); not by a mutation. Live again in step 5 |

### Line totals and method

- Packed-camera lines per target = the line count (`len(splitlines())`,
  comments included) of the files below, which are also every file a migration
  step edits. The roadmap's closing count repeats this set. Unpacked files stay
  in it so that the before and after counts compare the same set.
  - GB core: `GB.{CameraCommitBudget, CameraEdges, CameraMovement,
    CameraPackedCommit, CameraPackedRequests, CameraStreaming, ColumnWindow,
    StreamingRuntime, UnpackedCameraCommit, ActiveWorldColumns,
    AnimationCameraQueries, BackgroundAnimation, Collectibles, CollectibleRows,
    TileChanges, HeldPlace}.cs`, `GameBoyPackedCameraRuntime.cs`,
    `GameBoyBackgroundWorld.cs`.
  - GB activation: `GameBoyWorldActivationAdapter.cs`.
  - GB WorldPack: `GameBoyWorldPack{Runtime, DecoderEmitter,
    VisualLookupEmitter, Sm83Helpers, CollisionLookupEmitter}.cs`.
  - NES core: `N.{CameraMovement, CameraStreaming, ColumnLead, StreamingRuntime,
    BackgroundAnimation, Collectibles, TileChanges, HeldPlace}.cs`, `NesPackedCameraRuntime.cs`,
    `NesPackedCameraBudget.cs`, `NesPackedWholeColumn{Animation, PrepareEmitter}.cs`,
    `NesRawColumnCommit.cs`, `NesTiledAnimationRuntime.cs`,
    `NesTileAnimationTimers.cs`, `NesPhysicalFrameScheduler.cs`, `NesBackgroundWorld.cs`.
  - NES activation: `NesWorldActivation{Runtime, Adapter, CommitBudget, Placement}.cs`,
    `NesStreamedWorlds.cs`, `NesStreamedWorldRuntime.cs`.
  - NES WorldPack: `NesWorldPack{Runtime, DecoderEmitter, VisualLookupEmitter,
    PrgHelpers, Placement, CollisionLookupEmitter}.cs`.
  - Shared, counted apart (the steps edit them; the Z80 family files also build
    SMS and GG): `Z80Family{CameraEdges, EdgeLists, RowLists, ColumnLists,
    CameraStep, TileChanges, Collectibles, RedrawQueue}.cs`, `Sdk{CameraStreamPlan,
    CameraStepPlan, CameraInit, CameraStreamingFeatures, VerticalRepeat}.cs`,
    `PackedCameraSlotSchema.cs`, `PackedCameraStateProtocol.cs` and the layer-1
    plans `Scene{TileChanges, TileChangePlan, Collectibles, CollectiblePlan,
    RedrawTarget, RedrawStaleness}.cs` (`WorldRedrawRing` sits in
    `WorldRedrawTarget.cs`).
  - Checked against every file a step edits: step 1 (activation, collectible,
    tile-change and animation files, and the layer-1 plans above), 2
    (`SdkCameraStepPlan`, `SdkCameraStreamPlan`, both `BackgroundWorld` files, the
    scheduler), 3 (the window files, both `HeldPlace` files, the packed
    runtimes), 4 (the leftovers it names), 5 (`N.StreamingRuntime`,
    `N.CameraStreaming`, the scheduler). The ledger and the
    architecture tests that step 3 edits are not packed-camera lines. A step that touches a
    file outside the set adds it to the set before it starts.

| Target | Core | Activation | WorldPack decode and lookup | Total |
|--------|-----:|-----------:|----------------------------:|------:|
| Game Boy | 6,624 | 1,453 | 4,670 | 12,747 |
| NES | 12,048 | 1,774 | 2,521 | 16,343 |
| Shared files, counted apart | | | | 6,614 |

The set above is the one the closing
count reuses. The script is in the appendix.

### Branch counts per mode

Method: lines (comment lines excluded) of the core and activation files above
that contain the flag as a whole word. A line is one branch or one value passed
to a branch; a line with two flags counts under each, so the sum is higher than
the distinct lines (GB 161 against 153, NES 270 against 241).

| Mode | Game Boy (lines / files) | NES (lines / files) | Under one policy |
|------|--------------------------|---------------------|------------------|
| Packed vs other camera | `usesPackedCameraRuntime` 22 / 8 | `usePackedCamera` 82 / 7 | Stays: it picks an emitter. NES breakdown: 40 are in `NesTiledAnimationRuntime.cs` (parameter forwarding and cost); of the other 42, about 5 pick a band or span value (`N.CameraMovement.cs` 470-471, `N.Collectibles.cs` 64, 132, 353) and the rest pick the emitter or the hold state (`N.CameraStreaming.cs` 14, `N.CameraMovement.cs` 13, `N.Collectibles.cs` 9, `N.StreamingRuntime.cs` 4, `N.ColumnLead.cs` 1, `N.TileChanges.cs` 1). |
| Cursor wider than a byte | `WideColumnCursor` 18 / 9 | `WideColumnCursor` 25 / 8, `WideRowCursor` 2 / 2, `WideScrollX` 5 / 3, `WideScrollY` 4 / 2 | Stays as an emission fork; the decision that it is wide is read from the plan |
| Activated scene | `WorldActivationPlan` 29 / 9; `CameraWalksActiveWorld` 19 / 10 | `WorldActivationPlan` 28 / 9 | Stays: restart stores are hardware, and a run-time `Camera.Init` becomes a placement (step 1) |
| Window and lead | `LeadsColumns` 11 / 5 | `KeepsColumnLead` 16 / 7; `UsesStaticColumnBand` 4 / 2 | Become reads of plan data; branches that choose an emitter stay |
| Vertical repeat | `RepeatsVertically` 4 / 3, `RepeatsWorldVertically` 11 / 6 | `RepeatsVertically` 10 / 4, `RepeatsWorldVertically` 8 / 3 | Remains for ring size and cost (hardware) |
| Diagonal and row streaming | `ProgramQueuesDiagonalStreaming` 24 / 8, `ProgramQueuesRowStreaming` 4 / 3 | `CanStreamRows` 13 / 5, `CanStreamColumns` 13 / 4, `StreamsRows` 5 / 2, `ColumnsFollowCamera` 8 / 5 | Remains (hardware: slack rows, mirroring) |
| Animation | `TileAnimationOn` 6 / 1 | `HasAnimations` 5 / 4, `RefreshesEnteringAnimatedRuns` 4 / 3, `RewritesAnimatedTiles` 2 / 1 | Which entering columns refresh moves to `WorldRedrawStaleness`; the VBlank price remains |
| Hardware only | `PublishesCameraScroll` 8 / 4, `CommitPublishesSprites` 3 / 2, `RetainsSprites` 2 / 2 | `UsesChrBanks` 9 / 4, `UseFourScreenNametables` 9 / 3, `StagesColumns` 6 / 3, `RawColumnRows` 12 / 5 | Remains |

Honest reading: a policy written once removes duplicated values and duplicated
restart and invalidation lists more than it removes branches, because most
flagged lines choose an emitter. Estimate for orientation: the lines in the
window and lead, band, restart and animation-refresh rows go (about 30 on GB
and about 55 on NES, out of 153 and 241); the rest stays. The script gives the
measure at the end.

### What was measured

- Line counts and flag counts: by the appendix script, on master 2026-10-24.
- Piece 6 on the Game Boy: by the layout addresses. `WorldActivationResetRanges`
  holds the range 0xC13A + 0xC0 = 0xC1FA (exclusive), and `PackedCameraState` is
  0xC14D + 0x9E = 0xC1EB (exclusive); both adapters loop over the ranges
  (`GameBoyWorldActivationAdapter.cs` 1079, 1246). Not run on a program.
- The brake (D8): by reading `SdkOperationFamilyLedger` (the family
  "Camera commit and streaming", line 203, lists `SdkCameraStreamPlan` only) and
  the tests named in D8 (`LegacyTableBuilders`, `LegacyOwnTextErrors`
  with gb 7 and nes 12). Not run.
- Pieces 24 and 26 (NES row axis): by reading the refusal, the scheduler's
  comments (lines 65, 74) and the four-screen packed camera tests; not mutated.
- The D3 queue and walk claims: by reading `EmitTryCancelPackedReverse`,
  `EmitPackedCameraCrossColumn`, `ColumnQueueKind`, `EmitColumnWindowCommitted`,
  `EmitQueueLeadColumns`, `EmitApplyPackedDiagonalCamera` and
  `MaximumCrossingsPerApply` (2, which with 8 px a tile is the 16 px that
  `docs/GameBoyTarget.md` gives for the unpacked camera). Not run.
- Shared against per-target: reading the symbols in the tables, and comparing
  the two sides' branches one to one for pieces 4, 5, 6, 7 and 18-19.

## Migration

Each step becomes a sub-issue of #2087. Removed-line figures are estimates for
orientation, each with its source; the measure is the appendix script. Every step names its
`diff_roms.py` output. Every step that changes camera behaviour also passes the
runner and runner-lift emulator tests on GB and NES: no stale or repeated tile,
no stopped animation, no video write outside VBlank. A step that edits a Z80
family file also shows the SMS and GG ROMs identical. A step retires the path it
replaces in the same change (AGENTS.md), which is why step 4 only retires
leftovers. The steps wait for #2049 (emulator tests on the frozen benchmark
copies).

**Step 1 (#2143). Invalidation through the plans, and a run-time `Camera.Init` as a
placement.** Absorbs #1701 and #2124.

- Retires: the NES routines in `N.Collectibles` that choose between patching a
  column and queueing a write (`EmitCollectEnqueueRoutine`,
  `EmitCollectiblePackedPatch`, `EmitCollectiblePackedRelease`), as far as the
  plan decides it, and the bodies of a run-time
  `Camera.Init` that only write RAM and queues (`GB.CameraStreaming.cs` 58,
  118-137; NES `EmitCameraInit` into `EmitCameraStart`, `N.CameraMovement.cs`
  71, 157).
- Lines: about 20 for the GB `Camera.Init` bodies (the 20 lines of
  `GB.CameraStreaming.cs` 118-137). On the NES, #2148 measured the part the
  plan takes over: the one-line predicate that chooses patching moved to the
  plan, and the two wrappers `EmitCollectiblePackedPatch` and
  `EmitCollectiblePackedRelease` were inlined at their one call site, about 13
  lines less. `EmitCollectEnqueueRoutine` and the lead's
  `EmitEnqueueBesideColumnLead` stay as emission, the lead part because #2145
  was closed as not planned. The edge-list storage routines (278 lines) are
  hardware and stay.
- Criteria: an emulator test activates a scene while a column is in flight and
  shows every visible cell as the new scene. The cases of #1701 and #2124
  (`stage1`, `Camera.Init(312, 0, 40)`, walk to x 1200, call again) show every
  visible cell as the scene at (0, 0), and the mutation that removes the redraw
  fails them. No video write outside the VBlank. The runner and runner-lift
  criterion. `diff_roms.py` lists the programs that change (those with a second
  `Camera.Init`) and shows the rest identical, SMS and GG included.

**Step 2 (#2144). One stop rule and one seed-rows rule.** Absorbs #2110, including its
third comment (the same stop rule on the NES raw camera).

- Retires: `StopsAtFullColumnBand` and `ColumnBandRows` (`N.CameraMovement.cs`
  470-471, `SdkCameraStepPlan.cs` 25, 133), the `PackedColumnRows` that ignores
  the band, and the four copies of the seed-rows rule (`GameBoyBackgroundWorld.cs`
  239, `NesBackgroundWorld.cs` 154-155 and 278-279, `NesPhysicalFrameScheduler.cs`
  60).
- Lines (estimate): about 40, counted at the sites: the two properties and
  their docs in `SdkCameraStepPlan.cs` 14-25 (12), the band clause of the stop
  condition and its comment (about 6), the NES band expressions and comment in
  `N.CameraMovement.cs` 456-471 (about 6) and `N.Collectibles.cs` 132 (1),
  `PackedColumnRows` with its doc in the scheduler 72-78 (7), and the four seed
  copies (about 8).
- Criteria: the #2110 tests, including the test that shows whether the raw
  four-screen camera over 44 rows passes Y 240. `Camera.VerticalScrollMax()` on
  NES ends at the band or the scene in the `tiled-hscroll` samples. The
  seed-rows rule has one definition (a grep of the four sites finds none) and
  the preload and repeat tests pass on both targets. `diff_roms.py` shows
  changes only in NES programs whose band is shorter than the staging, and GB
  and SMS/GG identical.

**Step 3 (#2145). Window and lead through `SdkColumnWindowPolicy`, and the brake.**
Absorbs #1604. The rules are in D3 and D8.

- Retires: the NES local constants `LeadColumns` and `LeadScreenColumns`
  (`N.ColumnLead.cs` 55, 58, and their reads), the GB `LeadTarget = 8` constant
  (it becomes the GB's value in its facts record) and the lead's duplicate
  window arithmetic. On the GB packed camera, once the window fill replaces them
  and the criteria below hold:
  - the diagonal column prefetch: `EmitPrefetchPackedDiagonalColumn`
    (`GB.CameraMovement.cs` 486-532, called at 209), `DiagonalColumnPrefetchLatch`
    with its reads in `EmitPackedCameraCrossColumn` (560-562, 586-588),
    `DiagonalVerticalMotionCountdown` with `DiagonalVerticalMotionFrames` and
    `DiagonalColumnPrefetchFineOffset` (`GB.CameraStreaming.cs`), and its slot
    rule `EmitJumpUnlessBothSlotsFree` (534-547, #1714; the sentence of
    `docs/GameBoyTarget.md` 393-395);
  - the horizontal walk cap of 8 px a call, only where the window bounds the
    walk: `HorizontalEdgesPerFrame = 1` of `PackedCameraStepTarget`
    (`GB.CameraMovement.cs` 22-32) becomes `LeadsColumns ? MaximumCrossingsPerApply : 1`
    (the target is then adjusted where `CameraStep` picks it). The vertical
    `VerticalEdgesPerFrame = 1` and `CommitsColumnAndRowTogether` stay with their
    reasons (#1576, #1714), and windowless packed programs keep 8 px. The
    sentences of `docs/GameBoyTarget.md` 388-395 are rewritten, and its camera
    rows (23, 346; this change leaves that file unchanged, since behaviour does
    not change yet) say "16 px horizontally inside the window, otherwise 8 px"
    for a packed scene's camera.
  Each of these goes only if the criteria below hold with the window. When one
  does not, it stays and the step states which criterion failed. The diagonal
  row prefetch stays. The brake retires nothing; it closes the window policy's
  exemption by adding `SdkColumnWindowPolicy` (and any later new plan of this
  migration) to the `Plans` of the ledger family "Camera commit and streaming".
- Lines (estimate): about 100 on the GB for the prefetch, counted by the sites
  (the function 47, its slot rule with comment 17, the constants and comments 8,
  the countdown's aging 9 and set 3, the latch reads 9, the call 4, the layout
  and resets 4) and about 4 for the cap's target (the horizontal figure, its comment and the
  adjustment in `CameraStep`); the window adds the new code,
  so the net on the GB is not estimated. On the NES the two constants with their
  docs are about 10 lines, and their 20 or so reads change in place.
- Criteria:
  1. Those of #1604: a test with an animated tile and a camera that stops shows
     that animation uploads are not delayed while the lead refills. A
     stale-column test on the GB packed camera shows nothing wrong, including a
     vertical crossing while the lead is filling. The heaviest runner-lift frame
     keeps the 2-line margin.
  2. On runner and runner-lift at 4 px per frame, the documented camera speed
     guarantee, including right after vertical crossings, no edge is late, stale
     or repeated, and no frame is held on a diagonal step where a column, a row
     and a fill are due together (#1714). The collapse on row requests stays only
     if it meets this. Above 4 px the camera must be safe and correct;
     smoothness is not guaranteed.
  3. The criterion must fail without the fill. Without it D3 serves the crossing
     as an edge at 8 px a frame, which works today with no stalled frame
     (`docs/GameBoyTarget.md` 388-395), so safety checks alone pass under the
     mutation and prove nothing. The criterion measures what the fill changes:
     after the lead has filled, in a burst of 16 px a frame (2 crossings,
     `MaximumCrossingsPerApply`, the unpacked camera's figure) the published
     scroll (SCX) advances 16 px in each frame for as many frames as the lead
     lasts, and the test reports that frame count. Beside it stay the safety
     checks: no late, stale or repeated edge, no held frame, and a sprite bound
     to the scene keeps its screen position (#1576). A mutation that removes the
     fill makes SCX advance 8 px a frame and the test fails. A second test shows
     that a windowless packed program (one whose scene repeats vertically) and
     the vertical axis stay at 8 px a frame; it fails under a mutation
     that raises the cap for them. The lead-full measure of setting (3) in D3 on
     the runner and runner-lift walks is reported as a figure, with the runs that
     produced it; it has no threshold.
  4. The rules of D3 each have a test that a mutation fails:
     - An edge request with both slots taken by a fill and a pending edge does
       not stop the camera (mutation: the release removed), and the #1714 case,
       a column and a row crossed in one frame, finds its slots (mutation: the
       release removed, or a fill allowed to keep both).
     - An edge that arrives behind a queued fill is committed in the next
       vertical blank, and a reversal while a fill is queued shows no stale
       column (mutation: the fills not dropped before the edge, so the fill
       commits first or the cancel takes it).
     - A turn of the fill or a collapse leaves a pending edge and its slot
       intact (mutation: the whole queue cleared, as `EmitDropQueuedColumns` does
       today).
     - A frame whose walk prepared two edges queues no fill (mutation: the flag
       ignored; the margin test fails).
     - A packed program that collects and moves vertically: collecting a tile
       in a column on screen during a vertical walk leaves no stale tile
       (mutation: the `!CollectStreamsRows` clause not applied to packed
       programs). D3 already collapses at every row request and trims and
       patches on a collect in a lead column, so the mutation may leave no stale
       tile. Then the clause is not applied to packed programs and this bullet
       goes. Otherwise the step names the path that goes stale, for example a
       column written from the old top row that a row redraw then misses, and
       keeps the clause with that test.
  5. The GB commit cost stays within the ADR 0017 share
     (`GB.CameraCommitBudget`). The runner and runner-lift criterion on GB and
     NES. `diff_roms.py` identical on NES, changed on GB packed programs only
     (listed), and unpacked GB and SMS/GG identical. `docs/GameBoyTarget.md`
     says what the walk and the look-ahead do now.
  6. The brake: with `SdkColumnWindowPolicy` listed, a mutation that adds to a GB
     or NES lowerer a method taking the plan and returning a value computed from
     it fails the `LegacyTableBuilders` ratchet. No new test class and no new
     helper; at most one small test that a target reads the facts record, with
     its limit stated (D8).

**Step 4 (#2146). Retire the leftovers.** The packed part of #1798.

- Retires: the NES `0x3F` ring masks in `N.StreamingRuntime`, `N.Collectibles`,
  `NesWorldActivationRuntime` and `NesWorldPackVisualLookupEmitter`,
  `CollectResidentColumns = 33`, `WorldRedrawRing(NesPackedCameraRuntime.RingColumns, …)`
  (`N.TileChanges.cs` 160) and the packed `EmitAbsoluteCameraRowModulo(…, 60, …)`
  (`N.CameraStreaming.cs` 1102). On the GB, `HeldPlaceWalkColumns = 21`
  (`GB.HeldPlace.cs` 19, 50), `CollectResidentColumns` and
  `WorldRedrawRing(BackgroundTileMapWidth, …)` (`GB.TileChanges.cs` 115). Each
  reads the existing `SdkCameraStreamPlan` instead. Also row 22
  (`EmitReleasePendingColumns`) when its proof exists: only if the step 3 test
  shows the lead trim makes it unreachable. Otherwise it stays, with that reason.
- Lines (estimate): about 24 lines change in place (counted at the sites, 11 on
  the NES: five `0x3F` masks, five `CollectResidentColumns` lines with the ring,
  one row modulo; 13 on the GB: two `HeldPlaceWalkColumns`, nine
  `CollectResidentColumns` in `GB.Collectibles.cs`, two in `GB.TileChanges.cs`),
  about 5 go (the constants and their comments), and 29 more
  (`EmitReleasePendingColumns`, `N.ColumnLead.cs` 678-706) only if row 22
  retires.
- Criteria: `diff_roms.py` identical on every target. The camera, collectible
  and activation tests pass. The pinned `LegacyOwnTextErrors` and
  `LegacyTableBuilders` counts did not rise. Closing record of #2087: the line
  count per target with the appendix script, before and after.

**Step 5 (#2126). NES packed row streaming, after #2134.**

- Plan rule: a streamed row covers every column the screen shows, 33 with fine
  scroll (#2134's rule, written once in `SdkCameraStreamPlan`). `SdkCameraTurn`
  enters the plan here, with the NES as second reader.
- Retires: the `CanStreamRows` refusal in `RequireSupportedFourScreenPackedCamera`
  for scenes taller than 40 rows and the 40-row stop it implies for them. This
  lowers the pinned `LegacyOwnTextErrors` count of the NES if the remaining
  hardware refusal moves into the plan. Rows 24 and 26 become live code or are
  deleted.
- Lines (estimate): about 10 go: the `CanStreamRows` branch of the refusal
  (`N.StreamingRuntime.cs` 82-85, 4 lines) and the part of its summary that says
  so (about 6). The step mostly adds code, which this ADR does not estimate.
- Criteria: an NES emulator test walks a packed scene of more than 40 rows to its
  last row with no stale, empty or repeated tile. The compiler names every case
  that does not fit and what to write instead. The refusal cases of
  `NesFourScreenPackedCameraTests` are updated to the new rule. The runner and
  runner-lift criterion. `diff_roms.py` changes only in NES packed programs
  taller than 40 rows.

## Existing #2087 sub-issues

Classification: step N = absorbed by that step; standalone or later = outside
the packed camera or independent of the plan, with the reason.

- #2126 NES packed camera reaches all rows of a scene taller than 40: step 5. The
  40-row staging limit is hardware; the mechanism is packed row streaming under
  the rule "a streamed row covers every column the screen shows, 33 with fine
  scroll". Today the build refuses it ("rows would be written 32 columns wide",
  `NesFourScreenPackedCameraTests`), which is #2134's rule, so #2126 depends on
  #2134.
- #2110 stop at the end of the named band: step 2, including the same stop rule
  on the raw camera.
- #1701 (NES) and #2124 (GB) second `Camera.Init`: step 1, with the emulator
  cases in its criteria.
- #1798 literals: split. The packed part is step 4 (NES `0x3F` masks,
  `CollectResidentColumns`, the packed ring and `60` row modulo; GB
  `HeldPlaceWalkColumns`, `CollectResidentColumns`, tilemap ring). It stays in
  #1798: the SMS ring (`WorldRedrawRing(NameTableColumns…)`,
  `MasterSystemCollectibles.cs` 88, 91) and the NES unpacked four-screen
  `EmitCameraRowModulo(60, …)` (`N.CameraStreaming.cs` 1108).
- #2134 NES streamed row covers 32 of 33 columns: standalone or later; it is the
  unpacked four-screen camera. Its rule is a prerequisite of step 5, so it goes
  before it.
- #2135 NES diagonal over 60 rows with sprites: standalone or later; unpacked
  four-screen, and a VBlank cost.
- #2132 NES repeating scene with a horizontal camera does not compile:
  standalone or later; its error says "a scene kept whole in ROM", the unpacked
  camera.
- #2136 two paths to enqueue the NES left column: standalone or later; it is the
  unpacked NES camera (`StagesColumns => !usePackedCamera && …`,
  `N.CameraStreaming.cs` 148).
- #2130 leftovers of #1909: standalone, after #2129. `RoundBias` is in
  `NesStreamedWorldRuntime.cs` 27-59 and `N.StreamingRuntime.cs` 204-242, not in
  the lead; item 1 is a Collectibles test gap.
- #2122 scene activation leftovers: standalone, can go now (a documentation fix
  and gating the `Activating` writes on `HasAnimations`).
- #2125 SMS and GG second `Camera.Init`: standalone or later; no `WorldPack`
  (ADR 0007).
- #1420 raw `map_stream_column` / `map_stream_row`: standalone; a frontend
  retirement (row 16) that does not bear on the packed camera. It is no step.
- #1720 (closed): its items are rows 18 to 23b.
- #1604 GB window and lead in the packed camera: step 3, with its three criteria
  (animation uploads not delayed while the lead refills, a stale-column test on
  the GB packed camera, the 2-line margin). It joins #2087 as a sub-issue
  closed by step 3.
- No existing sub-issue closes because its path disappears.

## Consequences

- One policy, two emitters: a defect in the rule is fixed once; a defect in an
  emitter stays on its machine.
- The GB packed camera does more work per frame with the window, so the VBlank
  cost rises. The roadmap accepts a performance drop in the transition, never a
  loss of safety or correctness.
- The camera speed guarantee is 4 px per frame on GB, NES and SMS/GG. Above it
  the camera is safe and correct, and smoothness is not guaranteed. The GB
  packed camera already walks 8 px a frame with no stalled frame, so that is not
  what the window buys. It buys a horizontal walk bounded by the written window
  instead of a fixed 8 px: with the lead full, a burst of 16 px a frame advances
  the published scroll 16 px a frame for as many frames as the lead lasts, with
  no late edge and no held frame. Rows and windowless packed programs stay at
  8 px. It also leaves one look-ahead and one slot rule, where
  there were a diagonal prefetch with a rule of its own and a window that did
  not exist.
- On tall GB scenes the head start exists only while the camera moves sideways,
  because a row request collapses the window. This is a technical choice, kept
  only if step 3's criteria hold.
- The plan could grow into a catch-all. A field enters the plan only when two
  readers use it, and no record carries hardware (attribute blocks, staging size,
  the 40-row band, addresses). `SdkColumnWindowPolicy` has two readers in step 3,
  `SdkCameraTurn` waits for step 5, and the extensions of `WorldRedrawStaleness`
  and `WorldRedrawTarget` are read by both targets already.
- Step 1 may expose a real defect on a machine whose restart list was
  incomplete. That is a fix, not a regression. The GB restart was verified
  complete for the packed state (piece 6), so a change is expected on the NES
  side only, if any.
- The NES packed camera is column only and the GB one is two axis until step 5;
  the plan states the rule and each emitter says which axes it serves.
- Two choices are the agents', settled by measurement in the steps: the GB lead
  value (set by the ADR 0017 budget), and whether row 22 retires or stays (set by
  the step 3 test).

## Appendix: counting script

Run `python3 -I count.py <repo root>`. It prints the line totals and the flag
counts above; the closing count reruns it on the same file set.

```python
import re, sys, os, collections
os.chdir(sys.argv[1] + "/src")
def gb(names): return ["GameBoySdkOperationLowerer." + n + ".cs" for n in names.split()]
def nes(names): return ["NesSdkOperationLowerer." + n + ".cs" for n in names.split()]
SETS = {
 "GB": ("RetroSharp.GameBoy", {
  "core": gb("CameraCommitBudget CameraEdges CameraMovement CameraPackedCommit CameraPackedRequests CameraStreaming StreamingRuntime UnpackedCameraCommit ActiveWorldColumns AnimationCameraQueries BackgroundAnimation Collectibles CollectibleRows TileChanges HeldPlace")
          + ["GameBoyPackedCameraRuntime.cs", "GameBoyBackgroundWorld.cs"],
  "activation": ["GameBoyWorldActivationAdapter.cs"],
  "worldpack": ["GameBoyWorldPackRuntime.cs", "GameBoyWorldPackDecoderEmitter.cs", "GameBoyWorldPackVisualLookupEmitter.cs", "GameBoyWorldPackSm83Helpers.cs", "GameBoyWorldPackCollisionLookupEmitter.cs"]}),
 "NES": ("RetroSharp.NES", {
  "core": nes("CameraMovement CameraStreaming ColumnLead StreamingRuntime BackgroundAnimation Collectibles TileChanges HeldPlace")
          + ["NesPackedCameraRuntime.cs", "NesPackedCameraBudget.cs", "NesPackedWholeColumnAnimation.cs", "NesPackedWholeColumnPrepareEmitter.cs", "NesRawColumnCommit.cs", "NesTiledAnimationRuntime.cs", "NesTileAnimationTimers.cs", "NesPhysicalFrameScheduler.cs", "NesBackgroundWorld.cs"],
  "activation": ["NesWorldActivationRuntime.cs", "NesWorldActivationAdapter.cs", "NesWorldActivationCommitBudget.cs", "NesWorldActivationPlacement.cs", "NesStreamedWorlds.cs", "NesStreamedWorldRuntime.cs"],
  "worldpack": ["NesWorldPackRuntime.cs", "NesWorldPackDecoderEmitter.cs", "NesWorldPackVisualLookupEmitter.cs", "NesWorldPackPrgHelpers.cs", "NesWorldPackPlacement.cs", "NesWorldPackCollisionLookupEmitter.cs"]}),
}
SHARED = ["RetroSharp.Z80Family/Sdk/Z80Family" + n + ".cs" for n in "CameraEdges EdgeLists RowLists ColumnLists CameraStep TileChanges Collectibles RedrawQueue".split()] + \
         ["RetroSharp.Sdk.CompilerModel/Sdk/" + n + ".cs" for n in "SdkCameraStreamPlan SdkCameraStepPlan SdkCameraInit SdkCameraStreamingFeatures SdkVerticalRepeat PackedCameraSlotSchema PackedCameraStateProtocol WorldTileChanges WorldTileChangePlan WorldCollectibles WorldCollectiblePlan WorldRedrawTarget WorldRedrawStaleness".split()]
FLAGS = {
 "GB": "usesPackedCameraRuntime ProgramQueuesDiagonalStreaming ProgramQueuesRowStreaming LeadsColumns CameraWalksActiveWorld WorldActivationPlan CommitPublishesSprites RetainsSprites PublishesCameraScroll WideColumnCursor WideRowCursor WideScrollX WideScrollY RepeatsVertically RepeatsWorldVertically TileAnimationOn".split(),
 "NES": "usePackedCamera KeepsColumnLead UsesStaticColumnBand UseFourScreenNametables RepeatsVertically RepeatsWorldVertically ColumnsFollowCamera CanStreamRows CanStreamColumns WideColumnCursor WideRowCursor WideScrollX WideScrollY WorldActivationPlan RefreshesEnteringAnimatedRuns RewritesAnimatedTiles StagesColumns HasAnimations UsesChrBanks StreamsRows RawColumnRows".split(),
}
short = lambda f: f.replace("GameBoySdkOperationLowerer.", "GB.").replace("NesSdkOperationLowerer.", "N.")
lines = lambda p: open(p).read().splitlines()
for t, (d, sets) in SETS.items():
    parts = {k: sum(len(lines(d + "/" + f)) for f in fs) for k, fs in sets.items()}
    print(t, parts, "total", sum(parts.values()))
print("shared:", sum(len(lines(f)) for f in SHARED))
for t, (d, sets) in SETS.items():
    files = sets["core"] + sets["activation"]
    total = 0
    for p in FLAGS[t]:
        rx = re.compile(r"\b" + p + r"\b"); n = 0; fl = collections.Counter()
        for f in files:
            for l in lines(d + "/" + f):
                if not l.strip().startswith("//") and rx.search(l):
                    n += 1; fl[short(f)] += 1
        total += n
        print(t, "%-32s %4d lines in %2d files" % (p, n, len(fl)),
              dict(fl) if p in ("usePackedCamera", "usesPackedCameraRuntime") else "")
    print(t, "sum of per-flag lines", total)
for t, (d, sets) in SETS.items():
    seen = set()
    for f in sets["core"] + sets["activation"]:
        for i, l in enumerate(lines(d + "/" + f)):
            if not l.strip().startswith("//") and any(re.search(r"\b" + p + r"\b", l) for p in FLAGS[t]):
                seen.add((f, i))
    print(t, "distinct flagged lines", len(seen))
```
