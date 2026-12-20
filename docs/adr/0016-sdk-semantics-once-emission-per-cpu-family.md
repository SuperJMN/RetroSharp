# ADR 0016: SDK semantics once, emission per CPU family, hardware per machine

- Status: Accepted; amended by ADR 0018 (D5, the packed camera's window policy)
  and ADR 0019 (D1 and D6: layer 1 moves to the SDK library, and the targets
  offer their hardware work named as hardware; with them the homes that D2.1
  and D3.1 name)
- Date: 2026-10-14
- Amends: ADR 0004 (SDK operation lowerers, and seam 3's
  `GameBoySdkLoweringContext` for migrated operations) and ADR 0001 (the
  observable contract of the frame boundary only)

## Context

ADR 0004 keeps the SDK operation lowerers target-specific, so every SDK
function is written once per machine. The census of #1636 (`wc -l` of each
target project on `master` before #1615) counts about 87,000 lines of
per-target code: Game Boy about 30,500, NES about 42,200 and the Master System
with the Game Gear about 14,400, against about 8,200 in the Z80-family layer.
`Scene.SetTile` and `Scene.Collect` are 80-95% semantics. Game Boy and NES
mirror them method by method, and the Game Boy and Master System core routines
match 65-100%, differing only in register choices and the SM83/Z80 encoding.

The same semantic defect therefore ships once per target: #1521, #1522 and
#1557 (tile changes); #1021, #1491 and #1165 (undrawn sprites); #1183, #1566
and #1571 (sprites a frame behind the scroll). The same refusal text is
spelled three times: "draws tile number ..." in
`GameBoySdkOperationLowerer.TileChanges`, `NesSdkOperationLowerer.TileChanges`
and `MasterSystemTileChanges`.

Semantics also hides inside writers. The collect drain's staleness rule is one
formula written twice with a different ring width (Game Boy
`CollectQueueDrift = BackgroundTileMapWidth - CollectResidentColumns - 1`, NES
`64 - CollectResidentColumns - 1`). The Master System's overflow rule for
runtime `Tilemap.Set` (a write that finds the queue full waits for the next
frame interrupt) lives in the doc comment of a VDP writer
(`MasterSystemTilemapWrites`; #1806 moved it to the shared
`Z80FamilyTilemapWrites`, which the Game Boy uses too, and the NES's
`NesSdkOperationLowerer.TilemapWrites`).

Today's guard does not see this. `SiblingLogicDuplicationArchitectureTests`
compares only Game Boy with NES and exempts any code that touches a builder or
a memory layout, so semantics written inside a lowerer is never a candidate
(`Collision_and_streaming_lowerers_are_excluded_from_duplication_candidacy`).

Some code already follows the layering this ADR names. In the SDK layer:
`WorldTileChanges`, `WorldCollectibles`, `SpritePlacementPlan`,
`SdkAabbQueryPlan` and `SdkAabbProbePlan`, `SdkCameraStreamPlan`,
`SpriteScanlineBudget`, `SdkSpriteBudget` and `Sdk2DOperationCategories`
(`docs/SdkArchitecture.md`, "Target-neutral runtime plans"), and
`SdkStaticSetupPlan` in `RetroSharp.Sdk.Frontend`. In the Z80 family:
`Z80FamilySpriteAnimation` and `Z80FamilyScrollSet`.

The owner's decisions for roadmap #1641 frame the migration: maintainability
comes before performance during the transition, and no per-target fast path is
added during the roadmap. Resets, corruption, unsafe video writes and
correctness defects are never accepted; performance losses are (#1638), and
they are recovered at the end (#1640).

## Decision

### D1. Three layers

ADR 0019 amends this section: layer 1 lives in the SDK library, its layer-2
emitters are the library's, and layer 3's primitives are the target's offer.
The table below is the code as it stands until roadmap #3341 moves it.

| Layer | Owns | Lives in | Targets |
|---|---|---|---|
| 1. Common semantics | what to write, where and when: tables, queues, cursors, capacities, budgets, refusals, ordered jobs, observable runtime rules | `RetroSharp.Sdk.CompilerModel`; `RetroSharp.Sdk.Frontend` for the plans it already builds (`SdkStaticSetupPlan`) | all three, once |
| 2. Emission per CPU family | the code that carries out a layer-1 plan with small primitives, and the family's choice of mechanism where the rule leaves one | `RetroSharp.Z80Family` (Game Boy, Master System, Game Gear); `RetroSharp.NES` (6502) | once per family |
| 3. Hardware per machine | how video is written and when it may be, VBlank, memory placement, banking, sprite entry formats, input poll | each target project | per machine |

A rule belongs to layer 1 when stating it needs no hardware fact beyond the
target facts record (D2.2); to layer 2 when it needs an instruction or a
register; to layer 3 when it needs a port, a video address or a VBlank timing.
A rule that two machines would state alike is layer 1 even when only one
machine implements it today. The brake (#1639, D8) and the conformance
cases of each migrated operation family guard the split.

### D2. Layer 1: common semantics

1. **Plans are immutable data.** Each SDK operation family has one plan type,
   as `WorldTileChanges` and `SdkAabbQueryPlan` do: records the emitters read,
   with no new IR (`Sdk2DOperation` stays the operation IR). A plan holds no
   address, register, opcode or cycle count. A field's type cannot tell an
   address from a count, so the brake cannot check this and review does.
   `CompilerModelArchitectureTests` pins the homes: CompilerModel references
   only `RetroSharp.Core` and `RetroSharp.Sdk.Plugin.Abstractions`, and
   `Sdk_frontend_is_the_parser_aware_bridge_to_the_compiler_model` pins
   `RetroSharp.Sdk.Frontend`, the other layer-1 home, as the bridge from the
   parser to the compiler model. Plan unit tests live in
   `RetroSharp.Sdk.CompilerModel.Tests` (for example
   `WorldCollectiblesTests`). All targets. ADR 0019 moves these homes into
   the SDK library and keeps this point's rules.
2. **Target facts are the only input that varies.** A target passes one facts
   record (sizes, limits, cell geometry), as `SdkAabbQueryTarget`,
   `SdkCameraInitRules` and `SdkSpriteBudgetTarget` do today, and supplies its
   resource numbering (logical tile to hardware tile) as a function. Two facts
   are named here so that the migrations keep their rules in layer 1:
   - the tilemap ring width (Game Boy `BackgroundTileMapWidth`, 32; NES 64),
     which the drift rule of D2.6 reads;
   - the camera walk cap per frame, as the tile edges a target's commit
     crosses on each axis in a frame (`SdkCameraStepTarget`; ADR 0015, still
     Proposed, names the NES lead's two columns), which the camera step plan
     of #1650 (`SdkCameraStepPlan`) turns into pixels with its direction rule
     (the sign of the target minus the position, both signed words, #1790),
     each axis's largest position (255 for a position kept in a byte, the
     NES band's bottom) and the order of a column and a row that one vertical
     blank does not write together: they take turns, the column first when
     both wait and the edge that waited on the next vertical blank, while a
     crossing whose turn it is not waits at its tile's edge (#1791). The Game Boy, the Master System and the Game Gear
     walk it with one emitter (`Z80FamilyCameraStep`).

   A plan's only target-varying inputs are the facts record and the numbering
   function. `CompilerModelArchitectureTests` keeps CompilerModel from
   referencing any target, so a plan learns a target only through its
   arguments, and each migrated family gets one set of conformance cases in
   `RetroSharp.TestSupport` run on the three targets (as
   `AabbQueryConformanceCases` and `SpriteBudgetConformanceCases` do). All
   targets.
3. **Tables are built once.** Change tables, replacement tiles, collectible
   indexes and row orders are layer 1; #1620 moves `ChangeTable`,
   `ReplacementTiles` and `BuildCollectWorlds` there. A target emits the bytes
   of a table it did not compute. #1620's identical ROMs under `diff_roms.py`
   guard the move, and brake R2 guards it once the family migrates. All
   targets.
4. **Layer 1 sizes the plan's state; the emitter names its scratch.** A plan
   sizes only the fields its rules need (`WorldTileChanges.Capacity`,
   `EntryBytes`, and `StateBytes`, the count plus the entries: 25 bytes).
   Emitter scratch (box, probe, mask, mode and cursor bytes, and the rows
   the changes cover; today 26 more bytes on Game Boy, whose rows take 4
   bytes of high RAM, 30 on the Master System and 13 on the NES) is named by the layer-2
   emitter, one set per family once migrated. Each target's runtime-memory
   layout places both and stays the one authority for addresses
   (`docs/AgentContext.md`). The layout constant `TileChanges.BlockBytes`
   (Game Boy 51, Master System 55, NES 38) is plan state plus scratch, and
   `StateBytes` means only the plan's span. In
   each target layout the plan's span (`Count` through the last entry byte) is
   exactly the plan's `StateBytes`, and the family emitter's scratch follows
   it. Brake R6 and `RuntimeMemoryOwnershipArchitectureTests` guard it. All
   targets.
5. **Compile-time refusals live in the plan.** Every compile-time refusal of an
   SDK operation (capacity, unnamed tile, repeating scene, no scene to
   change) has its check and its text in layer 1, as
   `WorldTileChanges.WorldlessRefusal` does; "draws tile number ..." is
   today spelled by Game Boy, NES and the Master System. For a migrated family
   a target forwards the plan's refusal and composes none of its own; it may
   still refuse a hardware limit it states as a target fact, the reason it
   passes to a plan's refusal (`WorldTileChanges.Undrawn`). Brake R2 guards
   it, with one refusal conformance case per refusal run on the three targets
   beside `SetTileDiagnosticTests` and `CollectibleDiagnosticTests`. All
   targets.
6. **Runtime rules are described once.** The observable contract of what runs
   on the cartridge is layer 1:
   - Queue order: writes reach the screen in the order the program made them.
   - The full-queue rule, per SDK call as each call's documented contract
     states it. `Scene.SetTile` returns `false` and `Scene.Collect` leaves the
     collectible untaken for this frame, with the state unchanged, so a later
     call retries (`docs/Portable2DSdk.md`, "Changing tiles" and
     "Collectibles"; today each target's "no room for its redraw this frame"
     check). Runtime `Tilemap.Set` waits for the next frame boundary, so the
     loop takes an extra frame and never writes in the picture, on every
     target (#1806: `Z80FamilyTilemapWrites` for the Game Boy and the Master
     System, `NesSdkOperationLowerer.TilemapWrites` for the NES).
   - The refusal while a scene activation is pending, which only the NES makes
     today (`Scene.SetTile` returns `false` and `Scene.Collect` takes nothing;
     `NesSdkOperationLowerer.TileChanges`, `docs/NesTarget.md`): #1647 makes it
     a rule of all targets or of none.
   - The drift rule: a queued write is dropped when the camera has scrolled far
     enough that its tilemap cell may hold another scene cell, computed from
     the ring width fact; the cell is redrawn when it streams back in.
   - When a change reaches the screen (D2.7), and the redraw rule of
     `Scene.SetTile` and collectibles (#1647): from the boundary that publishes
     it, a changed cell shows its new tile whenever it is on screen, including
     after the camera rewrites its column or row. `docs/Portable2DSdk.md`
     ("Collectibles" and "Changing tiles") owns the rule, and #1647 settles it
     with the pending-activation refusal above.
   - An undrawn sprite is hidden; clipping is word-wide; the camera steps toward
     its target within the walk cap; row and column cursors wrap modulo the
     scene; tile-animation timers; button state (#1651, Portable2D source over
     each target's `pad_read` since #3347).

   Each rule has one description, and family emitters implement it without
   choosing it. The redraw mechanism (edge lists, a patch after the camera
   commit, where the drain sits against the commit) is layer 2: chosen once for
   the Z80 family, while the NES keeps its own because of its column lead
   (`NesSdkOperationLowerer.ColumnLead`, `KeepsColumnLead`; ADR 0015). The
   defect tests each migration issue lists pass on the three targets (#1646,
   #1647, #1648 with `AabbQueryConformanceCases`, #1650, #1651, #1652, #1653).
   All targets.
7. **The frame-boundary contract is shared** (#1649; this amends ADR 0001 for
   this contract only). Its observable guarantees:
   - Sprites are published against the same scroll as the background they are
     drawn over.
   - A change made before frame wait N reaches the screen at the first boundary
     that admits it: the boundary after wait N, unless the call's own rule
     (D2.6) or the target's VBlank admission and declared staging (ADR 0001)
     defer it. It is never written while the picture is drawn. The guarantee is
     this weak on purpose: the Game Boy collect drain writes only what a late
     VBlank holds (`EmitWritesWithRoomToA`), and ADR 0001
     lets work cross boundaries under a finite staging deadline. Of the calls
     in D2.6 only runtime `Tilemap.Set` moves its own boundary; a refused
     `Scene.SetTile` or an untaken collectible made no change.
   - The step counter advances at one moment on every target that keeps it:
     in the frame boundary after its publication, so it counts the steps
     the program has finished and changes before the next step's code runs,
     whether or not that step polls its input (#1803). No program code reads
     it, only the tools and tests that follow a game step by step, so a program
     keeps one when it waits for frames and the target's packed camera runtime
     streams its scene (`SdkFrameBoundaryPlan.CountsSteps`): the NES and the
     Game Boy, and not the Master System, which has no such runtime.
   - The retained-screen rule: what the program draws and changes between two
     frame waits appears together at a frame boundary, and until then the
     screen keeps what the last boundary published (retained OAM and
     background; `docs/GameBoyTarget.md`, `docs/NesTarget.md`, ADR 0001). No
     video memory is written while the picture is drawn, except during a
     display-off transition such as scene activation (the Game Boy writes VRAM
     with the LCD held off, #1507).

   The contract is shared: `SdkFrameBoundaryPlan` in
   `RetroSharp.Sdk.CompilerModel` computes it from the program's SDK
   operations (whether frames wait, sprites are retained, scroll_set and the
   camera publish their scroll, whether it counts steps and the boundary's
   mandatory work), and the three targets read it. The physical plan (windows, budgets, admission,
   staging) and the placement of jobs whose order no program can observe stay
   with the target or the family mechanism (ADR 0001): the Game Boy, for
   example, drains collect writes after the OAM transfer and before the camera
   commit, and the Master System drains after the camera when
   `DrainsAfterCamera`. `SdkFrameBoundaryPlanTests`, the frame-boundary
   behaviour tests on the three targets and each target's scheduler and
   CPU-work tests guard it. All targets.
8. **Static-setup steps are walked once** (#1653). One walk of
   `SdkStaticSetupStep` beside `SdkStaticSetupPlan` in `RetroSharp.Sdk.Frontend`
   (`SdkStaticSetupWalk`) replaced the two near-copies, the Game Boy and NES
   static-setup materializers; each target materializes the steps into its own
   video program through `ISdkStaticSetupTarget`. It crosses CPU families because it is compile-time
   data, not emission. The step order and step semantics are walked once; a
   target supplies only what a step becomes on its machine. #1653 (identical
   ROMs under `diff_roms.py`, or the difference explained) and
   `CompilerModelArchitectureTests`
   (`Sdk_frontend_is_the_parser_aware_bridge_to_the_compiler_model`) guard it.
   Game Boy and NES; the Master System keeps building its VDP image
   (`MasterSystemVideoImage`) unless the same walk serves it at no cost.

### D3. Layer 2: emission per CPU family

1. **The Z80 family has shared SDK emitters**, one per migrated family, in a
   namespace of their own inside `RetroSharp.Z80Family`, over
   `Z80FamilyBuilder`, called by Game Boy and by Master System and Game Gear.
   No new assembly is added and the dependency direction does not change. Queue
   walks live here (such as the collect drain's loop in today's
   `EmitCollectDrainRoutine`), and so does the family's redraw mechanism (D2.6).
   ADR 0019 moves these emitters into the SDK library's own assembly, still
   one per CPU family.
   Game Boy and the Master System emit no instruction for a migrated family
   outside their D4 primitives; they call the family emitter. Brake R3
   guards it, and each migrated family's per-target tests run on Game Boy,
   Master System and Game Gear.
2. **A small Z80 SDK lowering context.** One interface hands an emitter the
   builder, a layout projection record (the addresses of the plan's fields and
   of the emitter's scratch), the language core's operand services and the
   layer-3 primitives port. For migrated families it replaces today's split
   between `GameBoySdkLoweringContext` (which ADR 0004's seam 3 keeps with the
   target) and the `Z80FamilyLanguageCompiler core` that the Master System
   passes. The interface and the primitives port exist only at compile time:
   the generated code calls fixed routines or inlines fixed code, with no
   runtime dispatch. An emitter reaches a target only through this interface.
   Brake R4 and `Z80_family_library_references_only_the_language_model` guard
   it. Game Boy, Master System and Game Gear. The `Scene.SetTile` queries are
   the first family emitted this way (#1668): `IZ80FamilyTileChangePrimitives`
   in `RetroSharp.Z80Family.Sdk` is their context and primitives port in one
   interface, which a small class in each target implements, and
   `Z80FamilyTileChanges` emits them once, up to the redraw boundary that #1647
   moves. `Scene.Collect`'s per-cell routines follow through the same port
   (#1669): `Z80FamilyCollectibles` emits them once, up to the enqueue of the
   redraw. The edge lists of the columns a camera queues follow (#1695):
   `Z80FamilyColumnLists`, over `IZ80FamilyColumnListPrimitives`, emits once
   the routines that find a column's list, add a write to it, take and fill
   it with the column's collected and changed cells, write it at the commit,
   free it and copy it into a packed camera's staged column; the target
   answers where the lists live, which columns its camera queues and stages,
   and how a tile reaches its tilemap. A packed camera's slots and staging come
   through a sub-port of their own, `IZ80FamilyPackedColumnListPrimitives`,
   which only the Game Boy implements, and a camera that names no queued
   columns, the Master System's, which commits each column before it queues
   the next, keeps one list (#1696). The edge lists of the rows a camera
   queues over a tall scene follow (#1697): `Z80FamilyRowLists`, over
   `IZ80FamilyRowListPrimitives`, emits once the routines that take and fill a
   row's list in the span of columns the row streams, add a write to it,
   write it at the commit, free it and copy it into a packed camera's staged
   row, and the cross-join of a diagonal stream, which adds a waiting row's
   cells to each waiting column's list and the reverse. Both axes share
   `Z80FamilyEdgeLists`, one family of edge lists described as data: a list
   is a header of its source edge (a byte or a word), its tilemap place and
   its count, then its writes, so one routine writes a list at the commit,
   one frees and takes it, one copies it into a staged slot and one adds a
   scene's origin; each axis supplies its fill. The target answers where the
   row lists live, which rows its camera queues and how a cell reaches its
   tilemap, and keeps the tilemap's wrap in its own slot computation. The
   Game Boy uses the row lists (#1728), two lists whose writes also join the
   lists of the columns that wait.
   The Master System and the Game Gear have no row lists: their cameras refuse
   a scene taller than the screen that collects or changes tiles (#2178).
   The camera's cursor step and edge queue follow (#1789):
   `Z80FamilyCameraEdges`, over `IZ80FamilyCameraEdgePrimitives`, emits once
   the step that moves each cursor of an axis one cell, wrapping its ring and
   scene cursors in the plan's cells and stepping a scene cursor as a word
   only when the plan says the axis passes cell 255, the enqueue of the edge
   a crossing brings into view with its fields, and the hold of a crossing
   whose queue has no room, where a queue holding the other axis's edges has
   none either. The target answers where each axis's cursors and queue live
   and how many edges a queue holds, its own fact: two with a count on the
   Game Boy, one on the Master System and the Game Gear, whose commit at the
   frame wait empties it before the next step.
   The placement and clipping of sprite pieces
   follow (#1686): `Z80FamilySpritePieces`, over
   `IZ80FamilySpritePiecePrimitives` (which shares the sprite table's port
   with `Z80FamilySpriteTable`, which takes a pass's table entries as it runs
   and ends each publication's period, #4516), emits once a draw's frame and band, the routines that
   place each piece, clip it
   by the target's facts for each axis (the bias its table adds and the range
   it shows) and write as many entries as the draw reserves, a hidden piece, the
   spare sprites and a frame past the last written hidden, and the frames
   they read; the target answers the bytes a piece carries, the tiles a draw
   selects or the palette it sets before its call, and the store of one table
   entry. The Master System, the Game Gear and the Game Boy (#1725) use it; the
   Game Boy's pieces carry their flip bits, one frame table per orientation.
   Because SM83 lacks the Z80's alternate register set (`EXX`, `EX AF,AF'`) and
   block copy (`LDI`) and uses an interleaved OAM shadow rather than split
   page-aligned tables, `IZ80FamilySpritePiecePrimitives` lets a Z80 target
   supply its own register-resident unsigned draw body and on-screen piece loop
   over the same frame format, axis facts, `Z80FamilySpriteTable` reservation
   and spare-hiding tail (#4787); the Master System and Game Gear use this to
   meet Emberwick's frame budget without slowing down the Game Boy.
3. **Dialect gaps are closed in the dialect** (ADR 0004, seam 1): a loop-counter
   operation (`DJNZ` on Z80, `DEC B` and `JR NZ` on SM83) and the 16-bit
   absolute `HL` load and store, which the dialect offers as
   `DecrementBJumpIfNotZero`, `LoadHlAbsolute` and `StoreHlAbsolute`. Shared emitters ask for the
   operation, not the instruction. `Z80FamilyDialectArchitectureTests` and the
   dialect tests in `RetroSharp.Z80Family.Tests` guard it. Game Boy, Master
   System and Game Gear.
4. **NES emitters stay in `RetroSharp.NES`** and read the same plans. No 6502
   family assembly is made until a second 6502 target exists. NES emission
   goes through `NesPhysicalFrameScheduler` as today (ADR 0001) and keeps its
   redraw mechanism for the column lead (D2.6). NES and Z80 emission share
   plans, never code; the conformance cases (D2.2) and brake R2 guard it.
5. **Emitters choose only code shape**: registers, loop form, unrolling, size
   against speed. Changing an emitter never changes what a program observes.
   The conformance cases, the perception tests and the benchmarks (#1638)
   guard it. All targets.
6. **The language core stays apart.** `Z80FamilyLanguageCompiler` does not
   reference the SDK emitters; a call travels from the core through
   `IZ80FamilyTargetLowering` to the target and then to the family emitter.
   ADR 0004's port stays a call-routing port, not an SDK emitter. Brake R5 and
   `Z80FamilyTargetLoweringPortArchitectureTests` guard it. Game Boy, Master
   System and Game Gear.

### D4. Layer 3: hardware per machine

Each machine supplies the primitives the family emitters call: write a cell, a
row or a column to video and admit that write to the VBlank (as Game Boy's
`EmitRequireVBlankRoom` does); wait for VBlank and its budget; publish sprites
(OAM DMA, shadow, SAT upload) and encode an OAM or SAT entry; upload tile
patterns and rewrite the nametable for tile animation (#1652); page sprite
tiles past the pattern table on the Master System (#4587,
`Portable2DMasterSystemPagedSprites` since #4917, superseding ADR 0011); read a scene tile from banked data; poll
input; place memory; select banks. On the Z80 family, a primitive emits
through the `Z80FamilyBuilder` helpers.

A primitive does what the hardware needs and decides no SDK behaviour: no
queue walk, no staleness or overflow rule, no order. Each target's
runtime-memory layout stays the one authority for addresses. Each target's
video-write-safety and perception tests guard it, with brake R3 (primitives are
the only target types allowed instruction emission for a migrated family, and
no method of the primitives port takes a layer-1 plan type as a parameter) and
R4. The Game Gear stays a profile of the Master System (ADR 0013).

### D5. What is not unified

- **Camera strategies per machine**: the NES lead in the nametable ring
  (ADR 0015), the Game Boy and Master System commits, the scroll registers,
  `NesPackedCameraRuntime` and `GameBoyPackedCameraRuntime`, and what
  `camera_init` sets up. The camera step, its walk cap as a target fact, and
  the cursors are layer 1 (#1650); so are `camera_init`'s rules and refusals,
  its need of a scene among them, and `Camera.VerticalScrollMax`'s answer and
  refusals over each target's visible rows (`SdkCameraInit`, #1850).
- **VBlank allotments and physical frame plans** (ADR 0001). The frame-boundary
  contract is shared (D2.7).
- **Scene collision queries' emission**: the Game Boy probes inline, the
  Master System runs a routine over tables (#1648). Its plan is layer 1
  (`SdkAabbQueryPlan`), and so are its refusals: one text on every target,
  with each target's limits as facts (#1849).
- **Emission between the NES and the Z80 family**, including the redraw
  mechanism of `Scene.SetTile` and collectibles: one for the Z80 family and
  its own for the NES (decision 2 of #1637; D2.6).
- **The drain and commit writers' video access**: only their VRAM, VDP or PPU
  write and its VBlank admission (D4). Their drift rule, overflow and
  order are layer 1 (D2.6), and the Z80 queue walk is layer 2 (D3.1).
- **Master System paged sprite slots and multi-instance claims**
  (#4587, superseding ADR 0011): `Portable2DMasterSystemPagedSprites` (#4917) owns the per-slot
  double-buffer state and VBlank upload routine, while `SpriteTilePlan` owns
  which assets are promoted to paged residency.
- **The Master System's VDP image for static setup** (`MasterSystemVideoImage`),
  unless #1653 finds the shared walk serves it at no cost.
- `MasterSystemScrollSet`, NES attributes, WorldPack decoder banking, scene
  activation (mostly hardware), audio, colour encoding, OAM and SAT formats,
  importers, ROM layout, linking and banking.
- **The language core**: shared in the Z80 family, separate on the NES
  (ADR 0004).

### D6. Fit with the target-neutral compiler

ADR 0019 amends this section: layer 1 is no longer the SDK host, which
becomes generic, and the targets reference no library assembly.

The language (`RetroSharp.Core`, `RetroSharp.Parser`,
`RetroSharp.Language.Frontend`) gains nothing: layer 1 is the SDK layer that
already exists (`docs/ArchitectureOverview.md`, "Layer Boundary and Golden
Rule"). `RetroSharp.Z80Family` stays a target backend library; it gains SDK
emitters, never a target or plugin reference. The dependency direction does
not change (`docs/SdkArchitecture.md`, "Dependency Direction") and no assembly
is added. `ArchitectureBoundaryTests`, `CompilerModelArchitectureTests` and
`LanguageFrontendArchitectureTests` guard it.

### D7. Migration rules

1. One SDK operation family moves per change. The pilot is #1620 (data),
   #1658 (preparations) and #1667 to #1669 (emission), then #1646 to #1653 in
   the roadmap's order; #1647 and the camera (#1650) come after #1628.
2. A migration that moves tables or refusals does so first in a pure-data
   step, for which `diff_roms.py` reports identical ROMs. That report is a
   diagnostic: any difference is explained or fixed before publishing.
   Migrations with no tables or refusals to move skip the step.
3. The emission step may change bytes. Performance losses are tolerated and
   recorded (#1638); resets, corruption, unsafe video writes and correctness
   defects fail as always. This supersedes the condition of #1620's step 2
   that Game Boy and the Master System share emission only if no target's ROMs
   get worse (the owner's tolerance, #1641).
4. A replacing path retires the old one in the same change (AGENTS.md), and the
   family then enters the migrated part of the brake's ledger (R1).
5. No per-target fast path is added during the roadmap. Optimisations wait for
   #1640 and go into a family emitter or a primitive; none forks a plan.

### D8. The brake (#1639)

The test lives in #1639; this ADR fixes the rules it enforces. The
architecture tests already read method IL (`ArchitectureSymbolAssertions`,
`SiblingLogicDuplicationArchitectureTests`), which R2 and R3 need.

- **R1, the ledger.** The unit is an *SDK operation family*: its plan type; its
  entry points, which are the `Sdk2DOperation` kinds it lowers and the SDK
  calls or intrinsics routed through `IZ80FamilyTargetLowering.TryEmitCall`
  and the plugin ports (such as the sprite port's `EmitDraw`);
  each target's entry method for it (such as the `Sdk2DOperation.SetWorldTile`
  case of `GameBoySdkOperationLowerer`, `MasterSystemTileChanges.EmitSetTile`
  and the case of `NesSdkOperationLowerer`); and its emitters. Every family,
  input, static setup, the frame boundary and tile-animation timers included,
  is migrated, legacy (in a list that can only shrink) or, for an area D5
  keeps in each machine, per machine. A new family starts migrated, or per
  machine when D5 keeps its area there.
- **Terms for R2 and R3.** A *target method that handles a migrated family* is
  a ledger entry method of that family and every target method it reaches that
  is not a D4 primitive of any migrated family, an instruction builder or the
  expression compiler, where the walk stops (see the paragraph after the
  rules). The *plan side* is every
  layer-1 type, in `RetroSharp.Sdk.CompilerModel` and in
  `RetroSharp.Sdk.Frontend` (D1; for
  example `SdkStaticSetupPlan` and the static-setup walk of D2.8). A *table
  builder* is a method returning a table type a plan defines; the plan side's
  public factory methods are the only ones allowed. A *D4 primitive* is a
  method of a target type implementing the D3.2 primitives port.
- **R2, no target semantics.** A target method that handles a migrated family
  constructs no exception or diagnostic with text of its own, and no method
  outside the plan side returns a table type a plan defines. The first half
  reads every target method the family's roots reach, in whatever type, up to
  where the walk stops, and every member of the family's emitters: a hardware
  limit the target states (D2.5) is passed as its reason to a plan's refusal,
  which builds the error, and an invariant that reports a compiler defect
  throws `InternalCompilerError`.
- **R3, no Z80 twins.** For a migrated family, a Game Boy or Master System
  entry method calls only the family emitter and argument plumbing: D4
  primitives, constructors, property getters, auto-property setters (a setter
  with a body could hide logic) and factories that return the family's emitter
  or port. Within
  Game Boy and Master System code reached from a migrated family's entry
  method, only D4 primitives call the `Z80FamilyBuilder` instruction helpers
  (the family emitters in `RetroSharp.Z80Family` call them too). No method of
  the D3.2 primitives port takes a layer-1 plan type as a parameter, so
  semantics cannot hide in a primitive; this is a signature check.
- **R4, family emitters reach targets through the context.**
  `RetroSharp.Z80Family` references no target (already pinned), and emitters
  depend on primitives only through the D3.2 interface.
- **R5, the language core is isolated.** No type of the language core
  references a family SDK emitter.
- **R6, the plan span.** For each migrated plan, each target's layout block
  puts the plan's span (`Count` plus `Entries`, or the plan's equivalent
  fields) first and makes it exactly the plan's `StateBytes`; the scratch is
  the family emitter's named set. The ledger names the span's fields and
  their bytes, which add up to `StateBytes`, and the block of each target:
  the fields follow each other from the first, no other address of the block
  lies in the span or before it, and the block's next address follows the
  span right after it. An address outside the span that a block shares with
  another block of its layout is scratch it borrows and is not its own.

#1639 wrote R1 in `SdkSemanticsBrakeArchitectureTests`, with the ledger in
`SdkOperationFamilyLedger`: each family's name, status, migrating issue, plan
types and entry points. The entry points are the `Sdk2DOperation` kinds, the
target intrinsics, the plugin lowering hooks, the resource declaration and
tilemap setup kinds, and the calls a Z80-family target routes by name in its
`TryEmit...Call` methods. R2 to R5 were written with the first family that
migrated, sprite drawing (#1687), and generalized from that real case: a
migrated family's ledger entry also names its roots (its entry methods on every
target), its family emitters and its primitives port, and R2 and R3 walk from
the roots. R2's second half, that no method outside the plan side returns a
plan's table type, is the existing `Target_lowerers_gain_no_table_builder`
fact, which covers every family. The walk does not enter instruction
builders (`Z80FamilyBuilder` and the NES `PrgBuilder`), which encode
instructions and check operand ranges but decide no SDK behaviour; nor the
primitives of any migrated family, such as the collectible edge lists the
camera's step enqueues into (#1845): D4 counts every method of a type that
implements a port as hardware, and R3's signature check keeps the plans out of
the port's methods; nor the expression compiler a root evaluates the family's
arguments with. The Z80 family's is the language core, outside the target,
which the root passes to the emitter. The NES's is reached through the entry
point the brake names, `EmitExpressionToA` of `NesRuntimeCompiler`, and the
brake fails when that name no longer exists; the boolean and conditional
evaluation now happens in `Expressions` (Sdk.Frontend) and the constant read in
`OperandTypes` (Language.Frontend), where the assembly boundary already stops
the walk; any other method of `NesRuntimeCompiler`, one that
checks an SDK call's expression argument included, is walked.
R6 was written with the first migrated family whose plan keeps runtime
state, tile changes (#1699); sprite drawing's plan keeps none. Collecting migrated with the redraw runtime both families share
(#1779): its ledger entry names the queue, column, row and edge list emitters
and their ports, and the roots the camera's code reaches them through, and R2's
first half then also read the family emitters, where a limit a program can
reach became a refusal of `WorldCollectiblePlan`. `Z80FamilyRedrawQueue`
emits the queue's enqueue once for the Game Boy, the Master System and
the Game Gear (#1778), in one order: a write joins the list of the row that
waits for its cell's row and that of the column that waits for its column
when the column holds the row, and only a write no list takes asks the
target whether and where the tilemap holds its cell, then joins the queue.
`SiblingLogicDuplicationArchitectureTests` gains no rules, since R3 owns the
migrated families.

Until a family migrates, two ratchets pin what the legacy target lowerers
hold, and both only go down:

- **Tables.** The target methods that take a layer-1 plan and return what they
  computed from it, or take an `Sdk2DOperation` kind and return bytes or a
  collection, listed by name per target.
- **Errors.** One total per target of the exceptions built from text of their
  own (a literal with a space) in every member, lambda and local function of
  its SDK lowering: the target types that have a method taking an
  `Sdk2DOperation` and that another type holds in a field, such as
  `GameBoySdkOperationLowerer`, `NesSdkOperationLowerer` and the Master System
  camera, collectibles, collision and sprite drawing. An error built from a
  plan's refusal does not count, nor does the target fact passed to it as its
  reason; a target's own hardware limit goes in its hardware code outside
  those types, or throws `InternalCompilerError` when it reports a compiler
  defect (D2.5).

## Consequences

- A semantic defect is fixed once for the three targets.
- A new SDK operation is written as a plan, one Z80 emitter, one NES emitter
  and the primitives it lacks.
- A new Z80-family target writes primitives only. A second 6502 target would
  start the 6502 family library.
- Performance drops for a while, until #1640 recovers it.
- The SDK operation lowerers leave ADR 0004's target-specific list, and
  `GameBoySdkLoweringContext` stops serving migrated families. Video, audio,
  input poll, ROM header and layout, WorldPack emitters and physical frame
  plans stay target-specific.
- ADR 0001 shares the frame-boundary contract (D2.7); physical frame plans stay
  target-private.
- The capacity report quotes the plan's 25 bytes for `Scene.SetTile` among
  the target's `BlockBytes` with its scratch (D2.4).
- #1639 updates step 3 of `docs/workflow/AddingATarget.md`, which gives a new
  target its lowering hooks, when it adds the brake.

## Considered alternatives

### Keep the lowerers per target

ADR 0004 as written: the status quo, which ships each defect three times.
Rejected.

### Shared plans only, emission per target

This removes the semantic drift between the NES and the Z80 family but keeps
the Game Boy and Master System twins, whose routines match 65-100%. Kept for the
NES only.

### A neutral IR or abstract machine emitting both 6502 and Z80

The broad, shallow module that ADR 0001 rejected for frame plans, with hidden
cost in the generated code. Rejected.

### A 6502 family library now

There is one 6502 target, and least code says to wait. Rejected.

### A project of its own for the Z80 SDK emitters

More references to pin for no gain. Rejected (decision 3 of #1637).
