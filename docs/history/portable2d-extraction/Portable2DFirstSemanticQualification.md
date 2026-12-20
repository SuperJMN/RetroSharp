# Portable2D first-semantic qualification (#769)

Status: investigation and executable baseline complete; production extraction is
specified but not implemented here.

Authority and baseline: live issues #769 and #767 plus the current tree at
`416cb5be965f7c112850dfc1d5e38c23f1ebc83f` (2026-09-06), after #768's host-owned
library-composition change. The work originally traced behavior at
`97040735c2cbad4c0e3b7191dbefa227337df91c`; the baseline was then rebased and
executed against the current tree. Its consumers explicitly supply Portable2D;
the default registry is empty and no longer discovers bundled SDK source.

## Decision

Select exactly **`Input.Poll`** as the first real Portable2D semantic to extract.
It is a small runtime statement with no operands or result, yet it is not a nop:
one call creates the current input snapshot, preserves the previous snapshot,
and updates eight saturating hold counters on both supported targets. It
therefore exercises source ownership, semantic validation, scheduling metadata,
a real target Adapter, hardware state and causal execution without pulling a
resource pipeline or frame scheduler across the boundary.

This decision does **not** say that the current byte-emitter hook is sufficient.
The existing Plugin Interface is infrastructure-demonstrated by plugin tests,
but the typed `Input.Poll` Seam described below is only a proposal until the
successor compiles and executes this fixture through an external descriptor.

## Current ownership ledger

| Semantic family | Current owner and executable contract | Coupling/frontier |
| --- | --- | --- |
| Source registration and metadata | `sdk/RetroSharp.Portable2D/retrosharp-library.json`, `SdkLibraryRegistry`, and `SdkLibrarySource.Merge` own target selection, source merge, resource-factory and requirement-effect metadata. Import validation is performed after parsing in `TargetFrontendPreparation.Prepare`. | Source composition is separable from semantic ownership. Since #768 the host explicitly supplies library paths and `SdkLibraryRegistry.Default` is empty. The baseline passes only Portable2D; frozen-artifact replacement remains #770's concern. |
| Runtime/value SDK operations and validation | Portable facades lower to target intrinsics; `Sdk2DOperationCollector.TryOperationFor` converts `poll_input` to `Sdk2DOperation.PollInput`; `Sdk2DOperationValidator.Validate` accepts it; GB/NES lowerer switches emit it. | The central operation union and switches are compiler-owned closed-world coupling. Plugin descriptors can express call shape and capability checks, but plugin calls are currently skipped by the frame-budget analysis (`Sdk2DOperationCollector`, lines 1653-1666). |
| Typed resources, assets and static setup | `SdkResourceBinder.Bind` creates handles/resources; `SdkStaticSetupPlanner.Create` orders static steps; target materializers enforce capabilities and create physical data. Plugin asset import preparation runs before parse, while typed resource binding and static setup run later. | These are different phases and Interfaces. A runtime lowering callback cannot replace them. Portable declarations/interpretation may move later; ROM/CHR/VRAM placement and target capability policy remain backend-owned. |
| World and audio preparation | World catalogs, requirement-lifetime analysis, world-activation collection, audio-operation collection/validation and target pack/runtime planning share source facts but end in target-owned layouts and schedulers. | Portable lifecycle rules may move behind later SDK Interfaces. WorldPack banks/offsets, PPU/VRAM/CHR residency, audio registers/channels and per-frame budgets remain target policy. No support is added by symmetry. |
| Actor Framework transformations | `ActorFrameworkLowerer.Analyze` runs after resource binding and before facade lowering; `Lower` can add generated program/tables. The exact order is fixed in `TargetFrontendPreparation.Prepare` (resource bind → Actor analyze/lower → facade lower/finalize → lifetime analysis → static setup/world activation). | This is a high-level compiler transformation, not a target byte hook. It needs a separately qualified, parser-free immutable model before external ownership; it is not part of the first slice. |

The ledger separates three things throughout: the Portable2D Module owns
portable source and semantic rules; a public Interface carries only immutable,
bounded authoring data; each target Adapter owns hardware policy and emission.
Depth comes from hiding the controller protocol and runtime layout behind the
small `Input.Poll` Interface, rather than publishing compiler internals.

## Candidate comparison (three only)

| Candidate | Actual path and target behavior | Decision |
| --- | --- | --- |
| `Input.Poll` | `[intrinsic("poll_input")]` → `TargetIntrinsicOperation.PollInput` → `Sdk2DOperation.PollInput` → GB/NES `EmitPollInput`. Both targets snapshot current/previous state and update fixed hold counters. | **Selected.** Zero operands/result, real state change on both targets, and a narrow target port is sufficient. It also exposes one missing scheduling fact: this operation closes the collector's open frame-budget regions. |
| `Hud.SetTile` | `[resource("hud_set_tile")]` has an empty source body. It is parsed as `SdkStaticSetupStep.HudSetTile`, not emitted at its call site. The GB materializer applies only `HudMode.Window`; NES advertises `HudMode.None` and rejects it through `TargetCapabilityChecks.RequireHudMode`. | **Rejected for the first slice.** Constants do not make it a simple runtime operation. Correct extraction needs typed-resource/static-setup phase support and must preserve the NES unsupported diagnostic. |
| `Video.WaitVBlank` | A runtime statement, but GB may commit camera/OAM work at the wait; NES prepares animation and delegates to `NesPhysicalFrameScheduler.EmitFrameBoundary`. | **Rejected.** Its apparently small facade hides frame scheduling, VBlank safety, camera/world animation and OAM publication. Exposing that orchestration would make a shallow, policy-leaking Interface. |

## Demonstrated baseline

`validation/fixtures/portable2d-input-poll-v1/src/main.rcs` is the same unpacked
source for both targets. Each new test constructs
`SdkLibraryRegistry.FromDirectories` with only the repository's Portable2D
package, then compiles in `ExplicitOnly` mode. After #768 this is an actual
explicit-composition baseline: `SdkLibraryRegistry.Default` is empty and the
registry does not discover bundled defaults. It does not, by itself, prove
#770's frozen-artifact replacement property.

The CPU tests execute this causal sequence for A: up → newly down → held → up,
then an all-buttons-down worst-case sample. They observe the source-visible
`IsDown`, `WasPressed`, `WasReleased` and `HoldTicks` results and the target-owned
current/previous/eight-counter state. Thus a successful parse, descriptor count,
ROM hash or byte-pattern match cannot satisfy this baseline.

| Target | Demonstrated runtime state and resources | Safety and cost gate |
| --- | --- | --- |
| Game Boy | Fixed 10-byte input state at `$C0F0-$C0F9`; the selected call accesses JOYP `$FF00`, preserves previous/current masks and advances all eight hold counters. The hardware adapter performs four reads per JOYP row before accepting it and deselects both rows afterward. | During the traced all-held poll: no VRAM, OAM, OAM-DMA or non-JOYP I/O write; no unexpected reset. Hard bound: **1,204 SM83 T-cycles** from the load preceding the previous-state store through the last counter store. The complete current emitted path is statically no larger than that bound. |
| NES (unpacked fixture profile) | Fixed 10-byte input state at zero page `$F0-$F9`; the call strobes/reads controller port `$4016`, preserves masks and advances all eight counters. | During the traced all-held poll: no PPU, OAM or OAM-DMA write; every generic APU-range log entry is specifically controller port `$4016`, so no audio register changes; one expected boot reset only. Hard observed bound: **338 CPU cycles** over the same state-update window. |
| NES (packed-camera profile) | `src/packed.rcs` reuses the versioned `full-stage1-v1` world to activate the target policy. Stable polls take exactly two matching snapshots and increment the gameplay tick once. A controlled input change forces two mismatches followed by the stable third pair: exactly six snapshots, final `$FF` scratch/current state and all eight counters advanced. | The executed maximum-retry observation stays within **1,200 CPU cycles** from gameplay-tick increment through the last counter store. Within that interval there are no PPU/OAM/OAM-DMA or audio-register effects; `$4016` is the only generic APU-range address. |

The packed behavior is now a demonstrated pre-migration baseline, including
three attempts total: at most two retries, then the finite third pair. The 1,200 figure is a hard
executed gate around the current worst retry count, not proof of the proposed
external Seam.

No ROM or ABI artifact is regenerated: the new fixture is source-only and no
existing generator input changed.

## Proposed small vertical extraction

### Public Interface (expand)

Add only the facts that this semantic proves necessary:

1. An immutable operation scheduling/effect value on
   `SdkPluginOperationDescriptor` that can express **closes open frame-budget
   regions**. The collector must consume this value for plugin calls instead of
   returning unchanged state. Execution remains at the authored call site; no
   general pass scheduler is introduced.
2. A bounded `Input.Poll` target port in `SdkPluginTargetLoweringContext`, with
   one operation such as `EmitPoll()`. The external descriptor calls that port;
   it does not receive a parser AST, mutable program/compiler object, target
   builder, target memory addresses, or service locator. The existing raw byte
   emitter remains only as compatibility for already supported plugins and is
   forbidden for this migrated operation.
3. An external Portable2D descriptor that owns the facade source, operation ID,
   `Statement`/`Void` shape, zero runtime operands, zero compile-time operands,
   target-support declaration and portable validation. GB and NES explicitly
   construct their target-port Adapters.

The target ports are intentionally SDK-semantic-specific. General expression
emission, result storage, resources, static setup, arbitrary services and a
universal target IR are non-goals until another semantic demonstrates a need.

### Target-owned policy

The GB Adapter keeps JOYP row selection, settling reads, bit layout, `$C0F0`
storage and saturating-counter code. The NES Adapter keeps `$4016` serial order,
zero-page layout, packed-camera gameplay tick, bounded stable-snapshot retries
and cycle calibration. Both targets keep instruction selection, labels, ABI,
memory allocation, physical scheduling and safety enforcement. The external
Module sees none of these details.

### Migrate, prove, contract

1. **Expand:** add scheduling metadata and the bounded target port with unit
   guards; retain all legacy paths. Explicitly compose the external Portable2D
   library/descriptor in new test consumers.
2. **Migrate:** register `poll_input` only from the external descriptor and route
   its GB/NES hook through the typed port. Execute the unchanged fixture on both
   targets. Preserve the packed-NES retry/cost/safety case; compare behavior,
   not ROM identity.
3. **Contract:** delete `TargetIntrinsicOperation.PollInput`,
   `Sdk2DOperation.PollInput`, the collector conversion and both legacy lowerer
   switch arms. Remove any compatibility registration used only during the
   migration.
4. **Guard:** an architecture test must fail if `poll_input` returns to the
   compiler-owned intrinsic catalog/operation union/switches, if its external
   hook uses `SdkPluginTargetEmitter`, or if a consumer relies on default SDK
   libraries. A replacement-against-frozen-compiler test must make an observable
   descriptor-owned source/validation change without rebuilding compiler
   artifacts.

### Behavioral acceptance

- Both focused causal baseline tests remain green with the identical fixture.
- GB retains the JOYP settling/deselect protocol, 10-byte state, zero
  video/OAM/audio side effects and 1,204-T-cycle cap.
- NES retains serial button ordering, 10-byte base state, no PPU/OAM/audio side
  effects, 338-cycle unpacked cap, and the executed six-snapshot packed-profile
  cap no larger than 1,200 cycles.
- Unsupported target IDs and missing target ports fail deterministically before
  emission. No supported GB/NES mode becomes unsupported.
- No heap allocation, runtime metadata/dispatch, boxing, delegates, closure,
  virtual call or hidden identity is emitted into a cartridge.

## Non-goals and blockers

This slice does not migrate input query value operations, `Video.WaitVBlank`,
HUD/resources, worlds, audio, Actor Framework, runner/gameplay, package-feed
distribution or the remaining SDK families. It adds no target support by
symmetry and does not redesign the compiler's general IR.

There is no research blocker. The native production chain is #768 → #770 →
#772: #768 is integrated, #770 remains the next dependency, and #772 is natively
blocked by #770 because it must extend that frozen-compiler isolation/replacement
harness. Inside #772, the small expand step remains necessary before migration: plugin operations need
frame-budget effect metadata and a typed input-poll target port before the
legacy branch can be safely deleted.
