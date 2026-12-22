# Generated Code CPU-Work Contract

Status: **accepted by GCP-0.2 / GitHub #389 and given an initial executable
report projection by GCP-3.1 / GitHub #402 on 2026-07-17.**

Acceptance policy: the CPU-work figures in this contract are diagnostic budgets
and upper bounds, not byte-exact or cycle-exact gates. Acceptance is judged by
observable gameplay fluidity. See "Gameplay
acceptance" in `docs/workflow/Gameplay.md`.

This document fixes the v1 contract for classifying compiler-known CPU work on
the Game Boy and NES targets. GCP-3.1 implements the first build-report
projection of the model as `SdkCpuWorkReport`, attached to the internal Game
Boy and NES ROM build reports. The target reports expose stable unknown
coverage, a backward-compatible whole-frame projection, ordered physical
windows, and the policy status; when the reachable SDK
stream uses retained sprite publication, they also expose the calibrated
`sprite.publish.transfer` detail. They intentionally stay `incomplete` until
remaining descriptors are calibrated, so they do not claim whole-program
cadence or available headroom. The existing `Sdk2DFrameBudget` tile/sprite
checks remain independent current behavior.

The contract deliberately estimates only work whose emitted multiplicity and
target instruction shape the compiler owns. It is not whole-program WCET, does
not assign invented cycle counts to arbitrary user loops, and does not replace
observed gameplay-cadence acceptance. The runtime multiply, divide and shift
loops of user expressions are priced per emitted loop instead, outside the
frame estimate; section 10 records that decision.

## 1. Accounting boundary

One CPU-work region is the work associated with one logical tick, from the
active completion of one frame boundary to entry into the next frame boundary.
Initialization before the first boundary is excluded. Busy waiting for the
next physical VBlank/NMI edge is idle slack and is also excluded; active work
performed by the frame-boundary runtime, such as an NMI handler, camera commit,
or retained OAM publication, is included.

Generated work that can occur on a later tick remains chargeable even if the
GCP-0.1 observation window happens to see a cheaper steady state. For example,
a consumed or currently resident spawn supplies a cheaper lower path, while an
eligible reactivation plus pool search supplies an upper path; pending-origin
checks and the retention margins are also bounded generated work. Work explicitly
staged over several physical frames is charged to the bounded phase that runs
in each frame, not as one impossible monolithic sum.

Startup, user work outside a frame-delimited main loop, and a logical tick with
no recognizable frame boundary are reported outside this v1 region rather
than forced into a per-frame number.

## 2. Target windows and native units

All numbers remain in target-native CPU units. A cross-target "work unit" is
not accepted because it would hide the different instruction and memory
costs.

| Target | Unit | Accepted physical-frame window | Blanket reserve | Evidence and assumption |
| --- | --- | ---: | ---: | --- |
| Game Boy | LR35902 T-cycles | 70,224 | 0 | `GameBoyTestCpu.DmgCyclesPerFrame`; normal-speed DMG execution. |
| NES | 6502 CPU cycles | 29,780 | 0 | Conservative whole-cycle floor of the NTSC frame model used by `NesTestCpu`; GCP-0.1 observes about 29,780.5 cycles per frame because rendered frame lengths alternate. |

`Blanket reserve = 0` does not mean runtime work is free or that user code owns
the whole frame. It means the contract does not invent a percentage margin and
then charge the same runtime again. Every emitted service is a contributor once:
input, frame-boundary active work, OAM publication, audio, camera/world
preparation or commit, collision lookup, and generated actor work. Unknown user
work stays explicitly unknown and is never treated as zero headroom.

For the GCP-0.1 fixture, the physical transfer subcomponent is known: 640
T-cycles for the Game Boy OAM DMA and 513..514 CPU cycles for NES DMA. That
supports a partial known lower bound for `sprite.publish`, but not a complete
publication price: call/setup, the Game Boy HRAM wait/return path, and the NES
instruction wrapper are not yet calibrated as one emitted boundary. Subtracting
only the transfer gives arithmetic remainders of 69,584 Game Boy T-cycles and
29,266..29,267 NES CPU cycles. They are **not available budget or headroom**;
the parent contributor still has an unknown upper bound and all other
uncalibrated contributors remain outstanding.

The selected cartridge/runtime profile is part of every calibration key.
Mapper/MBC window switches, fixed-bank trampolines, sequential versus DMA OAM
publication, and packed versus raw scene paths may produce different bounds
for the same stable contributor id.

The accepted physical-frame window is the compatibility aggregate, not the
only legal interval. Each target physical frame policy may additionally declare
ordered windows such as `video-safe`, with a target-owned calibrated capacity
and contributor set. Shared code owns the ids, checked range arithmetic, and
status vocabulary plus portable unknown coverage; it does not name a target,
set a native unit/window, or calibrate a target-runtime contributor. The same
work may appear in a whole-frame compatibility projection and in its physical
window projection because those are alternate views, never additive siblings.
On NES, `NesPhysicalFrameScheduler` is the only production seam that consumes
that policy for both emitted work and this projection.

## 3. Cost representation

Every numeric contributor is a checked 64-bit inclusive range in the selected
target's native cycle unit:

- **Exact:** `lower == upper`; every accepted emitted path has the same cost.
- **Bounded:** finite `lower < upper`; branch paths or bounded runtime state
  change the cost, but both limits are calibrated from emitted target code.
- **Unknown:** no numeric upper bound is claimed. The report retains the known
  subtotal and a stable reason instead of substituting zero or infinity.

Each contributor records:

| Field | Contract |
| --- | --- |
| `id` | Stable semantic id from section 5; target implementation names are not ids. |
| `category` | `generated`, `sdk-runtime`, `target-runtime`, or `user`. |
| `basis` | Compiler-known multiplicity such as pool capacity, candidate count, hardware pieces, or one committed edge phase. |
| `count` | Literal/non-negative multiplicity after lowering. |
| `unit-lower` / `unit-upper` | Target/profile-calibrated per-item cycle range; upper is absent for unknown work. |
| `total-lower` / `total-upper` | Checked multiplication followed by checked composition; upper is absent for unknown work. |
| `calibration` | Stable target/profile calibration revision or emitted-code test that owns the numbers. |
| `detail-of` | Optional stable parent id. A detail explains a parent range and is never charged in addition to that parent. |
| `reason` | Required stable reason for unknown work. |

Ranges compose by summing work that may execute in the same physical frame.
Mutually exclusive branches use the minimum and maximum reachable path rather
than summing both. Fixed loops include initialization, condition, body,
increment, exit, helper/trampoline, and bank/window overhead. Hierarchical
breakdowns choose one charged accounting level. A child marked `detail-of`
explains the charged parent range and never enters the root total separately,
preventing a phase and its struct-addressing or transfer detail from being
charged twice. An incomplete parent may use a calibrated child as its known
lower bound while keeping its upper bound absent; later completing the parent
does not add the child a second time.

An unknown contributor does not erase known evidence. Reports retain the known
lower/upper subtotal and list unknown coverage separately. A dynamic user loop
or helper body with an unknown trip count is `user.dynamic-loop`; a target
runtime whose state-dependent bound has not yet been accepted is
`runtime.uncalibrated-state`. Inline helpers inherit the classification of
their expanded body rather than becoming unknown merely because source used a
helper call.

## 4. Composition with existing budgets and runtime systems

CPU cycles are orthogonal to current tile/sprite capacity checks. A 19-tile
Game Boy column remains 19 background writes for `Sdk2DFrameBudget`, while the
instructions that prepare and commit that column are charged once as CPU work.
Passing one axis must not create or subtract a second copy on the other axis.

The following composition rules are locked:

1. `Video.WaitVBlank()` idle polling is excluded. Active
   handler, commit, and publication paths are target-runtime contributors.
2. `Input.Poll()` is a bounded SDK-runtime contributor when it appears in the
   tick.
3. Camera/world preparation and commit are separate. A frame charges only the
   phases it can execute; a packed edge is not also charged as a raw edge.
4. Retained sprite draw preparation is generated/SDK work. The one OAM
   publication is target-runtime work and is charged once per publishing frame,
   not once per logical sprite.
5. Audio is charged from the selected asset/profile's maximum due per-frame
   body plus bank/window and channel-restore paths. Until that finite descriptor
   exists, it is reported separately as `runtime.uncalibrated-state`; it is not
   hidden in a blanket reserve.
6. Collision uses the selected raw/packed and resident/cold path range. Several
   queries multiply the per-query range only when they can occur in the same
   tick; a cache-fill path and an incompatible cache-hit path are alternative
   bounds, not additive work.
7. User branches whose bodies are finite and target-lowered can contribute
   bounds. A loop with an unknown trip count remains unknown even when its body
   contains known SDK calls.
8. Existing background-write, OAM-count, scanline, and palette diagnostics keep
   their current error policy. CPU-work reporting never weakens or replaces
   them.

## 5. Stable contributor vocabulary

GCP-3.1 may add detail below these ids, but it must not rename them based on a
C# method, partial file, register, or implementation strategy.

| Stable id | Owned work |
| --- | --- |
| `frame.boundary.active` | Non-idle target work at a frame boundary, excluding other named child contributors. |
| `input.poll` | One target input snapshot and held/edge-state update. |
| `camera.position` | Bounded target camera request/logical-position work. |
| `camera.apply` | Camera application excluding separately reported scene phase work. |
| `world.prepare` | One selected raw/packed edge preparation phase, including bank/window access. |
| `world.commit` | One selected visible edge commit phase. |
| `collision.aabb` | One camera-relative AABB flags query. |
| `collision.hit-top` | One camera-relative AABB hit-top query. |
| `audio.update` | One selected per-frame audio service path. |
| `sprite.draw` | One logical/metasprite draw preparation, multiplied by emitted hardware pieces when required. |
| `sprite.publish` | One complete retained OAM publication boundary, including call/setup, transfer/wait, and return. |
| `sprite.publish.transfer` | Non-additive physical DMA transfer detail below `sprite.publish`. |
| `target.struct-array-address` | Target-owned address materialization detail used below a generated phase subtotal. |
| `user.dynamic-loop` | User loop/helper expansion whose tick-local trip count is not statically bounded. |
| `runtime.uncalibrated-state` | Compiler/runtime-owned state-dependent work without an accepted finite descriptor. |

The `actor.spawn.*` and `actor.phase.*` ids belonged to the code the V1 actor
pool generated and went with it (#1438). `ActorSlots` pools and their Tiled
spawns are source the game compiles like its own, so their work is reported as
user work; the sections below that name those ids record the GCP history of the
V1 pool.

Stable report order is source execution order for root contributors, then
stable id for contributors sharing the same source position. Target-specific
children use the same ordering rule. Tests may assert ids, counts, ranges,
status, and calibration revision; they must not assert private C# symbol names.

## 6. Diagnostic and report policy

GCP-3.1 implements this policy in the shared `SdkCpuWorkReport` model and
attaches it to Game Boy and NES build reports. The current target compilers do
not yet have a complete bounded descriptor whose finite range crosses or
exceeds the frame window, so current production samples compile with status
`incomplete` rather than warning or erroring. There is still no public
RetroSharp source syntax for cycle counts and no public CLI cycle flag; the
report is compiler/tooling metadata.

Let `window` be the capacity of the projection being classified and let `known-lower` and
`known-upper` be the composed numeric subtotal of calibrated coverage. An
unknown remainder is excluded, but an accepted numeric subcomponent of an
incomplete parent is projected exactly once into that known subtotal. Thus the
known range is not a bound for the whole tick whenever `unknown[]` is non-empty:

| Condition | Compilation/report behavior | Report status |
| --- | --- | --- |
| `known-lower > window` | Error `GCP1001`: the compiler-known work cannot fit even on its cheapest accepted path. | `exceeds` |
| `known-lower <= window < known-upper` | Warning `GCP1002`: at least one accepted compiler-known path can exceed the frame. | `crosses` |
| `known-upper <= window`, no unknowns | No CPU-work diagnostic. | `fits` |
| `known-upper <= window`, unknowns present | No default warning; the explicit report names incomplete coverage and must not claim cadence. | `incomplete` |

The error uses only a lower-bound proof, avoiding rejection from an overly
conservative upper bound. The warning exposes a possible generated-work miss
without pretending it is inevitable. Unknown user work alone does not warn on
every ordinary program, but every requested report states that the numeric
headroom is not a whole-program guarantee. A current observed cadence failure
remains authoritative even when a static report says `fits`.

The deterministic report schema is:

```text
target
profile
unit
frame-window
known-lower
known-upper
status
contributors[] { id, category, basis, count, unit-lower, unit-upper,
                 total-lower, total-upper, calibration, detail-of }
unknown[]      { id, reason }
windows[]      { id, capacity, known-lower, known-upper, status,
                 contributors[], unknown[] }
```

An `unknown[]` entry may reference a contributor that still has a numeric
lower bound; it records the absent upper coverage and is not a second charge.

Diagnostic text must name target, selected profile, native unit, window,
known range, and the contributors that make the range cross/exceed it. The
report is tooling/compiler metadata only; there is no public RetroSharp source
syntax for cycles.

`frame-window`, the top-level known range/status, contributors, and unknowns
remain the stable whole-frame compatibility view. `windows[]` is additive and
ordered by the selected target plan. `GCP1001` and `GCP1002` apply independently
to every accepted window using the same lower-bound and crossing rules; an
unknown window remains `incomplete` and never claims physical headroom.

The initial GCP-3.1 report uses that schema directly. Game Boy reports
`target=gb`, unit `t-cycles`, and frame window `70,224`; NES reports
`target=nes`, unit `cpu-cycles`, and frame window `29,780`. If the reachable
SDK stream can publish retained sprites, Game Boy adds
`sprite.publish.transfer` at `640..640` below `sprite.publish`, while NES adds
the same stable contributor at `513..514` for DMA profiles. The NES MMC3
sequential profile instead projects the complete root `sprite.publish` from
the same `NesOamPublicationSchedule` that emits the loop. Its cost is
`13 * retained-bytes + 7` plus the exact `LDA abs,X` page-crossing penalties;
the current shadow bias crosses on every retained byte, yielding 1,071 cycles
at 76 bytes and 2,135 at the accepted 152-byte maximum. The profile removes
the inapplicable DMA detail and closes that publication unknown. Programs with
no retained sprite publication do not claim either cost. Both reports
currently publish the whole-frame view again as the single `frame` entry in
`windows[]`; target frame
plans add narrower physical windows only with calibrated target evidence. Both
reports keep the rest of section 5's generated, SDK-runtime, target-runtime,
and user-loop coverage as explicit `unknown[]` entries.

## 7. Current calibration evidence

The v1 representation is calibrated from emitted ROMs and target test CPUs,
not AST node counts. These existing gates are evidence and starting
descriptors; GCP-3.1 starts their executable projection in the report model.

| Evidence | Accepted fact used by this contract |
| --- | --- |
| `GameBoyTestCpu.DmgCyclesPerFrame` | Exact 70,224 T-cycle frame window. |
| `GameBoyTestCpu` OAM DMA model and `ActorProjectileFunctionalAcceptanceTests` | The model timestamps a 640 T-cycle physical DMA interval from the `$FF46` write. It does not include pre-write `CALL`/page setup or post-transfer return, and it does not independently price the HRAM wait instructions that execute during that interval. |
| `GameBoyWorldPackReaderTests` complete-stage collision gate | Cold lookup <= 70,224; resident <= 2,300; repeated cell <= 300; memo hit <= 900 T-cycles for that emitted profile. |
| `NesTestCpu` frame model | NTSC physical observations average about 29,780.5 CPU cycles; v1 uses the conservative 29,780 whole-cycle floor. |
| `NesTestCpu` OAM DMA model | The physical mapper-0 DMA transfer costs 513 cycles in the model and 513..514 on hardware; the emitted immediate load and `$4014` store wrapper are not included. |
| NES packed-world benchmarks in `FrozenBenchmarkTests` | The pack reader's lookups and the packed camera's column preparation and commit fit the frame budgets of the frozen benchmarks that stream large scenes; no per-routine cycle gate is kept. |
| NES GCP-2.3 struct-array emitted-code/runtime tests | A direct zero-page index at Actor stride 13 materializes X in 15 bytes / 24 CPU cycles, down from 41 / 68. The accepted one-byte-offset domain is bounded by 33 bytes / 57 cycles at stride 255. A shared `Sprite.Draw` slot cursor charges one materialization for matching runtime fields. |
| `validation/generated-code-performance/baseline.tsv` | Diagnostic ROM/profile/hash data plus a directional 20-warm-up/100-frame cadence budget for the 13 canonical cases per target. Hashes, byte sizes, profiles, CPU models, and exact cycle totals are not gates. |

`baseline.tsv` is the refreshable current snapshot. Since #1472 the fixture
is written on `ActorSlots` instead of the V1 actor pool, and the snapshot holds
that program's results. The pre-GCP-1.1 equality counts and cadence
observations retained in section 9 remain frozen GCP-0.2 calibration evidence
of the V1 program rather than a description of the current code.

Thresholds owned by a particular packed-world or cartridge profile must not be
silently reused for another profile. New descriptors require a focused
emitted-code/runtime test that measures the exact production bytes and records
the calibration revision.

## 8. Calibration completeness and representative subtotals

The current GCP-3.1 executable report does not pretend that every contributor
already has a numeric cycle descriptor. On the exact GCP-0.1 profiles, the only
reusable per-frame numeric subcomponent currently isolated by both emitted
behavior and a target CPU test is the physical OAM transfer. It is non-additive
detail under the still-incomplete `sprite.publish` parent:

| Target/profile | Numeric non-additive detail | Partial transfer-only known lower | Arithmetic remainder after transfer only (not headroom) |
| --- | --- | ---: | ---: |
| `gb` / `gb-rom-only-current` | `sprite.publish.transfer` = one 640 T-cycle DMA | `sprite.publish` >= 640 T-cycles, upper unknown | 69,584 T-cycles |
| `nes` / `nes-mapper-0-current` | `sprite.publish.transfer` = one 513..514-cycle DMA | `sprite.publish` >= 513 CPU cycles, upper unknown | 29,266..29,267 CPU cycles |

Those transfer-only lower bounds are reported and deliberately classified
`incomplete`: they omit the
rest of the publication boundary as well as generated spawn/phase instructions,
input, camera, collision, and logical draw preparation. They prove only the
partial arithmetic and cannot classify either ROM as statically fitting or
state usable remaining budget. The observed gameplay-cadence result remains the
classification evidence until later descriptors complete the report.

The boundary between the initial GCP-3.1 report and remaining calibration is:

| Contributor family | What is exact or numeric now | Remaining descriptor needed | Why no complete cycle number is claimed here |
| --- | --- | --- | --- |
| `input.poll` | Exactly one call in every canonical tick. | One target-owned finite emitted-path range for the complete input snapshot/update. | Current tests validate values and hardware reads, but do not isolate total operation cycles as a reusable descriptor. |
| `camera.position` / `camera.apply` | Exactly one call each; the GCP-0.1 no-input trace requests no edge. | Separate no-edge and reachable raw/packed prepare/commit ranges for the selected profile. | State, axis, and selected scene path change the emitted runtime work; one generic number would double-charge `world.prepare`/`world.commit`. |
| `collision.*` | At most two query call sites per active visible actor in this fixture. Existing complete-stage profile gates provide the section 7 bounds. | Bounds for the canonical fixture's selected raw/packed/profile path, composed by reachable cache state. | Complete-stage MMC3/MBC1 thresholds cannot be silently assigned to the smaller ROM-only/mapper-0 fixture. |
| `sprite.draw` | At most one stable logical draw call site per pool slot and one-piece geometry. | Target/profile inactive/visible draw-preparation range, excluding `sprite.publish`. | Kind zero in an unused slot reaches no draw branch; OAM preparation for a populated slot is inline and is distinct from the calibrated publication-transfer detail. |
| `sprite.publish` | Only child detail `sprite.publish.transfer` is numeric: 640 GB T-cycles or 513..514 NES CPU cycles for these profiles. The parent has that partial lower bound and an unknown upper bound. | Calibrate the complete emitted boundary: call/setup, register write, transfer-overlapped wait where applicable, and return, counting overlap once; add a distinct MMC3 sequential-publication descriptor when selected. | The CPU tests timestamp the DMA transfer itself, not all instructions surrounding publication. The child remains non-additive once the full parent is known. |
| `audio.update` | Count zero in every GCP-0.1 case. | Selected-asset maximum due-body plus bank/channel-restore range when audio is present. | No audio work belongs in the canonical fixture subtotal, and no blanket reserve may stand in for a future asset-specific descriptor. |

This table closes policy without hiding calibration debt: every absent
descriptor enters the GCP-3.1 report as `runtime.uncalibrated-state` or the
matching stable generated/user unknown, keeping status `incomplete`. Adding
the emitted-code timing seams and populating complete target ranges remains
future calibration work. It does not change the accepted unit, range algebra,
stable ids, composition rules, or `GCP1001`/`GCP1002` thresholds.

## 9. GCP-0.1 pre-optimization fixture classification

The canonical source executes `WaitVBlank`, `Input.Poll`, camera position/apply,
spawn activation, `Update`, `TouchTiles`, `LandOnTiles`, and `Draw` in that
order. Let `S` be authored spawn count and `P` pool capacity.

- `wide-spawn-S`: `actor.spawn.scan` had literal count `S`; the then-current
  `actor.spawn.record-read` performed 13 field lookups for each unused record;
  pending rearm, recycle, and each actor phase are bounded by `P = 2`. No spawn
  is close enough to claim a slot during the observation window.
- `active-pool-P`: pending rearm, recycle, and all four generated phases are bounded by `P`;
  `P` actors are active after warm-up, so touch/land/draw reach their bounded
  collision/sprite paths. The spawn upper path still includes unused-record
  reads and slot search because that path can occur on a valid later tick.

The pre-GCP-1.1 generated lookup shape frozen by GCP-0.2 also gives an exact
target-neutral work calculation. A non-uniform field is a conditional chain
with `S - 1` equality nodes. Evaluating it for every authored index performs
`(S - 1) * (S + 2) / 2` equality checks. Wide-spawn has two non-uniform fields
(`x` and `xHi`), so its upper equality subtotal is
`(S - 1) * (S + 2)`. Active-pool has only non-uniform `x`, so its corresponding
upper subtotal is `(P - 1) * (P + 2) / 2`. These are named generated-work
units; target branch/load cycles remain the descriptor work above.

Every case also has one `input.poll`, one `camera.position`, one
`camera.apply`, zero `audio.update`, one `sprite.publish`, and at most `P`
stable `sprite.draw` call sites per logical tick. The no-input GCP-0.1 trace
requests zero scene edges; the static camera descriptor must still represent
its reachable no-edge/edge range.

| Case | Spawn scan visits | Record field materializations (upper) | Lookup equality checks (upper) | Slot-search visits (upper) | Pending + recycle + four phase slot visits | Collision query call sites (upper) | Logical draw call sites (upper) |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| `wide-spawn-3` | 3 | 39 | 10 | 2 | 12 | 4 | 2 |
| `wide-spawn-8` | 8 | 104 | 70 | 2 | 12 | 4 | 2 |
| `wide-spawn-16` | 16 | 208 | 270 | 2 | 12 | 4 | 2 |
| `wide-spawn-24` | 24 | 312 | 598 | 2 | 12 | 4 | 2 |
| `wide-spawn-32` | 32 | 416 | 1,054 | 2 | 12 | 4 | 2 |
| `wide-spawn-48` | 48 | 624 | 2,350 | 2 | 12 | 4 | 2 |
| `wide-spawn-64` | 64 | 832 | 4,158 | 2 | 12 | 4 | 2 |
| `wide-spawn-96` | 96 | 1,248 | 9,310 | 2 | 12 | 4 | 2 |
| `wide-spawn-128` | 128 | 1,664 | 16,510 | 2 | 12 | 4 | 2 |
| `active-pool-1` | 1 | 13 | 0 | 1 | 6 | 2 | 1 |
| `active-pool-2` | 2 | 26 | 2 | 4 | 12 | 4 | 2 |
| `active-pool-4` | 4 | 52 | 9 | 16 | 24 | 8 | 4 |
| `active-pool-8` | 8 | 104 | 35 | 64 | 48 | 16 | 8 |

The wide-spawn slot-search upper is two visits because its authored records are
200 pixels apart, the activation window is 160 pixels, and at most one record
can be eligible before the fixed two-slot loop. The active-pool upper is
`P * P`: all `P` authored records can be eligible and each assignment loop
visits the complete capacity even after finding a slot. Record materialization,
slot-search, collision, and active branch columns are upper paths; their lower
bound is zero when all spawns are used or all slots are inactive/off-window.
Spawn scan and pool traversal counts remain exact; stable draw call-site counts
retain their literal upper bound regardless of those states.

The final two columns are observed scheduling intervals (`100 / logical ticks`)
from the pre-GCP-1.1 GCP-0.1 snapshot, not static instruction-cost estimates.
`fit` means 100/100; `overrun` means the executed scenario missed at least one
physical-frame cadence gate.

| Case | Compiler-known classification basis | GB observation | NES observation |
| --- | --- | --- | --- |
| `wide-spawn-3` | bounded `S=3`, `P=2`, no unknown generated loop | fit, 1.00 frames/tick | fit, 1.00 frames/tick |
| `wide-spawn-8` | bounded `S=8`, `P=2`, no unknown generated loop | fit, 1.00 | fit, 1.00 |
| `wide-spawn-16` | bounded `S=16`, `P=2`, no unknown generated loop | fit, 1.00 | fit, 1.00 |
| `wide-spawn-24` | bounded `S=24`, `P=2`, no unknown generated loop | fit, 1.00 | fit, 1.00 |
| `wide-spawn-32` | bounded `S=32`, `P=2`, no unknown generated loop | overrun, 2.00 | fit, 1.00 |
| `wide-spawn-48` | bounded `S=48`, `P=2`, no unknown generated loop | overrun, 2.00 | fit, 1.00 |
| `wide-spawn-64` | bounded `S=64`, `P=2`, no unknown generated loop | overrun, 4.00 | overrun, 2.00 |
| `wide-spawn-96` | bounded `S=96`, `P=2`, no unknown generated loop | overrun, 7.14 | overrun, 4.00 |
| `wide-spawn-128` | bounded `S=128`, `P=2`, no unknown generated loop | overrun, 11.11 | overrun, 5.88 |
| `active-pool-1` | bounded `S=P=1`, four phase traversals, one active actor | fit, 1.00 | fit, 1.00 |
| `active-pool-2` | bounded `S=P=2`, four phase traversals, two active actors | fit, 1.00 | fit, 1.00 |
| `active-pool-4` | bounded `S=P=4`, four phase traversals, four active actors | fit, 1.00 | fit, 1.00 |
| `active-pool-8` | bounded `S=P=8`, four phase traversals, eight active actors | overrun, 2.00 | overrun, 2.00 |

Representative calculations anchor the target windows without conflating
scheduling time with emitted work. `wide-spawn-32` on Game Boy observes
7,022,400 / 50 = 140,448 T-cycles per completed tick, while the NES image
observes about 2,978,050 / 100 = 29,780.5 CPU cycles and retains 1:1 cadence.
At `wide-spawn-64`, the intervals are 280,896 Game Boy T-cycles and about
59,560.96 NES CPU cycles. `active-pool-8` similarly takes about two physical
frames per completed tick on both targets. These measurements prove that the
stable contributors need target-owned calibration; they do not become static
whole-program cycle claims.

The table exercises every contract outcome the GCP-3.1 report model needs:
known literal multiplicities, target-specific windows, finite branch ranges,
fixture-specific runtime contributors, and runtime evidence that can disagree
with an incomplete static report. GCP-3.1 therefore implements the model and
policy above without reopening representation or diagnostic policy.

## 10. Runtime arithmetic loops

Runtime `*`, `/`, `%`, and shifts by a runtime count lower to loops the
compiler emits inline (`RetroSharp.Language.md` section 5). Their shape is
compiler-owned and their trip count is fixed (8 iterations for bytes, 16 for
words), so the cost of one execution has a calibrated upper bound that varies
only slightly with the operands. How many times such a loop runs in a tick is
not compiler-owned: it is decided by the user statement around it, by its
branches and by the trip count of any user loop that contains it. The loops
therefore fit this contract per execution and not per tick:

- Every build report, on every target, lists them in a `runtimeArithmetic`
  section beside `cpuWork`: `unit`, `count`, `worstCaseTotal`, and
  `functions[] { function, count, worstCaseTotal, operations[] { operation,
  operator, count, worstCase, worstCaseTotal } }`, ordered by function name,
  then operation, then operator. A loop belongs to the innermost authored
  function whose body holds it, never to a compiler-generated function or a
  source line; a helper expanded at each call site lists one loop per
  expansion, and a helper the target emits once lists its loops once. The CLI
  prints the totals as one summary line when it writes the report. Forms that lower to
  direct code (constant shifts, multiplication by a constant, division by a
  power of two) are not listed.
- The operation ids are `multiply-8`, `divide-8`, `signed-divide-8`,
  `multiply-16`, `divide-16`, `signed-divide-16`, `shift-8`, and `shift-16`;
  `/` and `%` share a division id and the operator tells them apart. They are
  not section 5 contributor ids and never enter `contributors[]`,
  `known-lower`, `known-upper`, a window, a status, or `GCP1001`/`GCP1002`.
  A total prices each emitted loop once; it is not a per-frame figure.
- `worstCase` is in the target's native unit (Game Boy T-cycles, NES CPU
  cycles, Master System and Game Gear T-states) and comes from a target-owned
  table: `GameBoyRuntimeArithmeticCosts`, `NesRuntimeArithmeticCosts`, and
  `MasterSystemRuntimeArithmeticCosts`. Shared code owns only the ids, the
  recording, and the report shape. The price covers what `r = x op y` over
  variables of the destination's width costs beyond `r = x`: the loop and
  moving the second operand into place. Widening a narrower or computed
  operand is operand work outside the price. The NES price adds one cycle for
  every branch the loop can take, because a taken branch that crosses a page
  costs one more cycle and the linker decides which ones do; the Z80-family
  relative jumps have no such penalty.
- Each target's `*RuntimeArithmeticCostTests` measures every price on the
  target test CPU, running each operation with the operands that drive its
  longest path, and requires the price to bound every measurement and to stay
  within 5% (or 10 units) of the slowest one plus the NES branch allowance. A
  NES sweep also slides every loop across a 256-byte page and checks that no
  placement exceeds the price. The same tests require the
  section 5 table of `RetroSharp.Language.md` to print each target's table
  exactly, so the specification and the report cannot drift apart.

A later descriptor may charge `count x worstCase` into the frame estimate for
loops whose per-tick multiplicity is compiler-known, such as straight-line code
in the frame loop. Until then, user work in the tick, these loops included,
stays outside the known subtotal, and the report keeps their price visible
instead of hiding it.
