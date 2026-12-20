# Portable2D next-operation qualification (#787)

Status: implemented by #800. `Animation.Frame` is externally described by
`RetroSharp.Portable2D.AnimationFrame`; GB and NES retain clip storage and emission.

## Decision

Select exactly **`Animation.Frame`**. The integrated `AnimationClip` descriptor
already supplies a canonical compile-time handle and immutable duration facts,
but that fact alone is not the decision: `Animation.Frame` is selected because
the current operation has one resource operand, one runtime tick, one unsigned
byte result widened to `i16`, no operation stream, no physical planning, and no
hardware side effect. Both targets implement the same lookup behind target-owned
instruction emission.

| Candidate | Phases, support, coupling and evidence | Decision |
| --- | --- | --- |
| `Camera.SetPosition` + `Camera.Apply` | Both targets support the pair, but collection creates `SetCameraPosition`/`ApplyCamera` operations consumed by ROM planning. SetPosition updates word camera state and may stream map rows/columns; Apply commits scroll/OAM work at target frame boundaries. Camera runtime/streaming and vertical-scroll suites cover it. | Deferred. The two calls are an inseparable state/commit cut tied to active-world dimensions, NES frame scheduling and GB streaming budgets. |
| `Animation.Frame` | Facade lowering leaves a value intrinsic; binding resolves an external `AnimationClip`; lifetime analysis records immutable affinity; the 2D collector records no operation; GB/NES lower directly in the authored expression. Existing animation-lowering and typed-resource tests plus the two explicit-composition baselines cover it. | **Selected.** It requires one bounded runtime-value port extension, not a resource, scheduler or runtime-engine migration. |
| `Sfx.Stop` | Both targets support it. Package metadata and the integrated external SFX policy own its persistent close meaning, but `SdkAudioOperationCollector`, `SdkAudioOperationValidator`, the audio stream and target runtimes still coordinate physical termination and possible music restoration/bank state. GB/NES explicit-stop and direct-versus-scoped cost tests cover it. | Deferred. It is smaller syntactically, not architecturally: a complete cut crosses the audio stream and restoration state. No audio runtime or SFX policy is migrated here. |

## Current complete trace

1. `sdk/RetroSharp.Portable2D/src/animation.rcs` contributes `Animation.Frame`
   and extern `animation_frame`; the explicitly composed Portable2D plugin
   contributes the already-external `AnimationClip` factory contract.
2. The parser and language frontend apply generic expression rules. The
   `SdkResourceBinder` creates and erases the clip handle before runtime; its
   descriptor validates first frame, durations, final frame and total duration.
3. Facade lowering expands the call to the extern at the same expression
   position. `TargetIntrinsicResolver` checks `i16` return, arity two, compile-time
   `AssetRef` slot 0 and resource kind. Slot 1 remains one runtime expression.
4. The manifest's `immutableAffinity` binding associates parameter `name` with
   the clip. Requirement-lifetime analysis follows contextual helpers and records
   the logical dependency. It adds no residency, bank, address or frame work.
5. Static setup preserves binder order and both target materializers register
   the immutable clip. `Sdk2DOperationCollector` merely recognizes the value
   call: there is no `Sdk2DOperation`, validator case or planned runtime item.
6. The GB/NES runtime compiler switches resolve the handle, evaluate a dynamic
   tick once into the target accumulator, perform modulo/boundary selection and
   return the frame byte. GB zero-extends it into `HL`; NES clears `X`. Constant
   ticks retain the current target fast path. Wider tick interpretation is not
   changed by this qualification: the executed contract uses a `u8` tick and the
   runtime path consumes the existing low-byte target expression result.

Diagnostics remain ordered by the existing phases: generic extern return/arity,
resource-handle kind/existence, then target lookup. There is no current
operation-specific tick diagnostic and no GB/NES unsupported mode. A missing
external operation, hook, capability or actual animation port in the successor
must fail during catalog/preflight before ROM emission; source-only fallback to
the built-in intrinsic is forbidden.

The Actor frontend currently generates three calls through the literal
`animation_frame`. The successor must migrate only that consumer spelling to the
namespaced operation. It does not move Actor analysis, generation or behavior,
and creates no dependency on #790.

## Executed baseline

`validation/fixtures/portable2d-animation-clip-v1` remains the same-source
GB/NES behavior witness: dynamic ticks produce frames
`1,1,2,2,2,3,3,3,3,1`, with zero unsafe VRAM/PPU/OAM writes and no unexpected
reset. Its existing complete bounds remain 800,000 GB T-cycles and 400,000 NES
CPU cycles for ten frame-paced observations.

The added `validation/fixtures/portable2d-animation-frame-v1` isolates the
operation without video/audio initialization. It supplies explicit Portable2D
source and descriptor composition, evaluates runtime `tick = 255` against clip
durations `2,3,4`, and causally observes frame `2`. The interval from the
immediately preceding `started` write through the immediately following `done`
write is bounded by **1,396 GB T-cycles** and **341 NES CPU cycles**. The same
interval has no VRAM/PPU, OAM/DMA or APU writes; GB has zero resets and NES only
its expected boot reset. These are conservative complete-call bounds including
the surrounding marker stores, not byte-identity gates. No ROM/ABI artifact is
regenerated because no tracked generator input changed.

## Smallest production interface

Portable2D adds one namespaced `AnimationFrame` value descriptor:

- `ReturnKind=I16`, `CallKind=Value`, `RuntimeArity=1`;
- compile-time slot 0 is `AssetRef` to
  `RetroSharp.Portable2D.AnimationClip`;
- immutable effect metadata binds `name` to that resource; add only
  `ImmutableAffinity` to the finite plugin requirement-effect enum/adapter;
- a capability per target and a portable validator enforce the exact operand
  shape.

Extend the existing immutable `SdkPluginI16LoweringContext` only with its opaque
runtime-operand tokens and an optional `SdkPluginAnimationTargetPort`. Its sole
method is equivalent to
`EmitFrame(string clipSymbol, SdkPluginRuntimeOperand tick)`. The plugin cannot
inspect syntax or request expression evaluation; each target adapter maps that
one token back to the already-resolved expression and invokes its existing
animation lowerer. The port exposes no builder, bytes, clip dictionary, memory,
banking, OAM or compiler callback. Hook requirements and the actual port are
preflighted before any lowering.

The target keeps tick evaluation, constant folding, clip lookup storage,
modulo/boundary instruction selection, accumulator convention and I16 widening.
The compiler keeps parsing, handle identity/erasure, generic call resolution,
requirement traversal, static order and diagnostic precedence.

## Production cut and proof

The successor removes `TargetIntrinsicOperation.ReadAnimationFrame`,
`TargetIntrinsicDescriptor.ReadAnimationFrame`, both built-in target catalog
entries, the collector's built-in recognition branch, both runtime-compiler
dispatch arms, and manifest ownership of the `animation_frame` effect. It
replaces the source/Actor consumer intrinsic with the namespaced descriptor and
routes both adapters through the typed port. The target `SpriteAnimationClip`
state and GB/NES emission algorithms remain.

Frozen-product proof reuses compiler-only artifacts and fixes source, arguments
and fixture. V1 supplies external Portable2D with the new descriptor and runs the
frame-2 GB/NES observation using `--no-default-libraries`, explicit `--lib-path`
and `--sdk-plugin-path`. V2 changes only the external operation validator to
reject `Animation.Frame` with an author-owned diagnostic before ROM output.
Compiler inventory and hashes remain unchanged. Guards reject legacy catalog or
dispatch ownership, raw-emitter use, missing plugin/port/capability and an
alternate built-in fallback.

The single native #767 successor, #800,
owns only that cut.
It must preserve both fixtures, authored expression contexts (assignment,
cast, argument, condition and contextual helper), diagnostics, cost/safety and
zero-cost output. Non-goals are resource migration, changes to `AnimationClip`,
Actor transformation, camera/world/audio work, runtime allocation, a universal
value/resource IR or compiler callbacks. The integrated #796 resource slice is
its only architectural prerequisite; #790 and the completed SFX policy work do
not overlap.
