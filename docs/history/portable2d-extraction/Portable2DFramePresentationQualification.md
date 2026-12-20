# Portable2D frame/presentation qualification (#818)

Status: **qualified for exactly one successor**. Baseline: `origin/master`
`c52a103497fbfb49056ef0a112fda0bebd77ce73` (2026-09-09). This is an
ownership decision, not runner-loop design or a production migration.

## Decision

Select **`BackgroundAnimation.SetEnabled(bool enabled)` only**. It is the
smallest authored PRODUCT statement: it changes whether an already materialized
background animation advances and may request its next visual commit. It does
not select a boundary or present a game object. The sole successor is
**PRODUCT: externalize `BackgroundAnimation.SetEnabled` through a typed
animation target port**.

| Candidate | Evidence | Result |
| --- | --- | --- |
| `Video.Init` | GB ignores its static setup calls; NES classifies init/present as `VideoLifecycle`. Both retain startup registers, uploads and ABI. | Deferred. |
| `Video.WaitVBlank` / `WaitFrame` | NES prepares animation, waits for NMI/VBlank, restores camera scroll and publishes OAM. GB may prepare/commit animation, reuse a safe window, publish shadow OAM and synchronize packed camera. | Disqualified as an independent first cut. |
| `Video.Present` | Static lifecycle marker, not one uniform runtime effect: ignored on GB and lifecycle-processed on NES. | Deferred. |
| `BackgroundAnimation.SetEnabled` | One evaluated bool/byte, one collected operation, one target state update; it is separate from later frame preparation/commit. | **Selected.** |

This differs from #586: that runner investigation asks whether game code merits
a deeper player/camera/actor/input/audio module. This ticket only assigns the
meaning of an existing SDK call. It creates no runner helper, callback, generic
loop or scheduler.

## Trace and ownership

`background_animation.rcs` inlines `SetEnabled(bool)` to
`background_animation_set_enabled`. The catalog defines a void, arity-one
intrinsic. `Sdk2DOperationCollector.CollectSetBackgroundAnimationEnabled`
requires exactly one parameter, reads an `SdkByteExpression`, and appends
`Sdk2DOperation.SetBackgroundAnimationEnabled(Enabled)` in source order. There
is no resource operand, asset id, compile-time operand, result or generic
frame-budget effect.

After generic evaluation/order, GB writes `TiledAnimation.Enabled`. Its `JP NZ`
skips the `PendingCommit` store when the value is nonzero/enabled; zero/disabled
falls through and clears `PendingCommit`. The existing animation-aware boundary
then safely publishes only the target-owned pending work. NES writes `Enabled`;
its existing prepare/physical scheduler
later decides whether a pending commit owns a VBlank. The call must precede the
next intended `WaitVBlank`; it never waits, commits camera, uploads patterns,
or writes LCD/PPU/OAM/DMA. Empty animation plans remain a safe target-owned
no-op, not an unsupported portable mode.

Diagnostics retain this precedence: binding/arity, portable byte expression,
operation-stream consumption, target animation/lowering, then physical safety.
Both targets support the current call. GB/NES retain VBlank/NMI, animation
prepare/commit, camera, registers, runtime memory, ABI, instruction emission,
OAM/DMA and safety.

Charged work excludes idle VBlank wait. For V1's witness variable operand, GB's
complete enabled path is at most **56 T-cycles** (load/evaluate, `Enabled`
store, zero test and taken branch); its disabled path is at most **68
T-cycles** (the fall-through `PendingCommit` clear). NES's complete path is at
most **7 CPU cycles** (load/evaluate plus absolute `Enabled` store). These are
target-native active-operation upper bounds, not a claim about the later
animation/NMI work. The successor must retain or tighten them for every
admitted operand form, without charging the later wait, animation commit,
camera or OAM work.

## Same-source witness

`validation/fixtures/portable2d-background-animation-v1/src/main.rcs` is shared
explicit-Portable2D source. It loads an animated Tiled world, disables at
checkpoint 1, proves stable animation state and no new pattern writes at 2,
enables at 3, and proves advance at 4. GB/NES baselines observe native state
and VBlank progress. GB uses cycle-accurate LCD checks and requires applied
VRAM writes with zero resets. NES requires PPUDATA only in VBlank, no
additional OAM DMA while frozen, and one boot reset. This makes animation/frame state,
VRAM/PPU/OAM/DMA safety and reset behavior causal without ROM/cycle identity.

## Parser-free successor and frozen proof

PRODUCT V1 provides immutable descriptor
`RetroSharp.Portable2D.BackgroundAnimationSetEnabled`: void statement, one
opaque bool/byte operand, capability
`RetroSharp.Portable2D.BackgroundAnimationControl`, and a port exposing only
`EmitSetEnabled(operand)`. PRODUCT owns identity, arity, operand role and
portable validation; the compiler owns evaluation/order/dispatch/diagnostics;
target adapters retain natural lowerers and physical policy. PRODUCT receives
no AST, parser, compiler, builder/emitter, registers, runtime memory,
scheduler, callback or delegate.

Preflight requires both capability and actual animation port before ROM output.
Freeze compiler/CLI hashes and invoke with cleared imports,
`--no-default-libraries`, explicit `--lib-path` and `--sdk-plugin-path`; verify
productive PRODUCT provenance with PE metadata. V1 accepts the witness. V2
changes only PRODUCT's descriptor/port semantic (for example, deterministic
toggle rejection); unchanged source must differ only for that replacement.
Negative controls reject missing effect capability, actual port, operand, and a
forged alternate built-in fallback before lowering.

The successor removes only the built-in catalog descriptor/operation member,
collector reader, dispatch arms and facade intrinsic binding for this call. It
retains generic stream machinery until hook replacement, both target lowerers,
tiled planner/runtime, schedulers, diagnostics/capability assembly and physical
tests. It excludes `Video.Init`, `WaitVBlank`, `Present`, camera/world policy,
runner code, runtime/ABI changes and all scheduler migration.
