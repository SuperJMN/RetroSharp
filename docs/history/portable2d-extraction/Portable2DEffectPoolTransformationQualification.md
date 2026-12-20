# Portable2D fixed effect-pool transformation qualification

Issue #790 asks for the
first Actor source transformation that could be owned by an external Portable2D
SDK.  This is a qualification, not an extraction or a new runtime ABI.

## Decision

Select the fixed effect-pool lifecycle:

```text
Effects.Pool + Effects.Def
  -> pool.Request -> pool.ProcessRequests -> pool.Update -> pool.Draw
```

It is the smallest complete current transformation.  It has one fixed state
shape (`Effect`) and one fixed request shape (`EffectSpawnRequest`), bounded
literal capacities, direct branches and array loops, and a complete causal
GB/NES witness.  The chosen boundary is source-backed generation from immutable
Portable2D descriptors; it is not a public AST, IR, callback, compiler service,
or raw target-emission interface.

The alternative, `Actors.Pool` plus `Enemies.Def` with used metadata lookup,
is deliberately deferred.  Its analysis is coupled to Actor behavior, optional
SpriteAsset and AnimationClip handles, per-target metasprite budgets, custom
publication, capture and spawn policy.  It additionally produces spawn ROM
tables and world-activation contributions.  Its `enemy_*` helper pruning is
useful evidence, but not a complete independently replaceable cut.

Package-role recognition is already separate from this decision: it identifies
facades but does not own this domain transformation or replace the frontend
analysis/generation performed today.

## Current ordered trace

1. Resource binding resolves the legacy `Sprite.Asset(spark_sprite, ...)`
   compatibility form to its canonical SpriteAsset handle; the pre-Actor
   canonical resource guard validates that bound program.
2. `ActorFrameworkLowerer.Analyze` walks the prepared `ProgramSyntax`, resolves
   facade roles, validates literal pool/definition facts, and retains its
   AST-bearing single-use plan.
3. `Lower` creates `Effect` / `EffectSpawnRequest`, fixed arrays, constants,
   initialization, and direct source statements for all five lifecycle calls.
4. Facade lowering and `FinalizeGeneratedProgram` validate the generated
   language; the distinct post-generation canonical guard then runs before
   lifetime analysis.
5. Static setup materializes only the existing SpriteAsset.  No effect resource,
   table, target ABI field, or target emission hook is introduced.
6. GB/NES collect the ordinary generated `Sprite.Draw` operation and retain
   their respective OAM/DMA, capacity, scheduling, and safety policy.

## Proposed parser-free transformation ABI

The external PRODUCT SDK owns these immutable DTOs only:

```text
EffectPoolDefinition { canonicalPoolName, capacity: u8, requestCapacity: u8 }
EffectDefinition { canonicalKindName, canonicalSpriteHandle, lifetime: u8 }
EffectLifecycleCall { ordinal, lifecycle, poolHandle?, kindHandle?, operands: RuntimeOperand[] }
EffectPoolTransformation { generatedSource, orderedReplacements, generatedNames }
```

`RuntimeOperand` is an immutable `Plugin.Abstractions` value, not an opaque
reference: its resolved arity, value type and ordered position (`x`, `y`, or no
operand) are copied into the DTO before the PRODUCT SDK receives it. It never
contains an `ExpressionSyntax`, AST node, parser service, visitor, callback,
compiler instance, evaluator or a back-reference to any of those. The SDK
places named parameter slots into uniquely named inline helpers in one complete
syntactic source program; the host parses and seals that program, then
substitutes the retained authored expressions through the language frontend's
normal helper expansion rules. `orderedReplacements` exactly covers the
canonical calls: Pool, Definition, Request, ProcessRequests, Update, then Draw.
It cannot insert before a
bound resource declaration, reorder authored statements, edit another function,
create a target operation, or schedule another pass.

The compiler constructs DTOs after the existing canonical-resource guard and
before Actor transformation. It retains facade-role recognition, parsing,
source identity, expression ownership, viewport/camera facts, capability checks
(`supportsUpdate`, `supportsDraw`, screen dimensions), ordered insertion,
finalization, the post-generation canonical guard, lifetime analysis, static
setup, collectors and target emission. `Draw` gets an immutable
viewport/camera projection descriptor, not a target emitter, and returns a
named portable `Sprite.Draw` source contribution only. The compiler reserves
every returned `generatedName`, including `Effect`, `EffectSpawnRequest`, pool
and request-array names, kind/lifetime constants, and replacement helpers
before insertion; helper-local names are freshly owned by language expansion.
It rejects duplicate, unbound, out-of-order, unknown-pool/kind, malformed
operand and unsupported-capability results. There is no built-in fallback for
any of the five lifecycle points (`Request`, `ProcessRequests`, `Update`,
`Draw`, or pool/definition setup): each missing contribution is a diagnostic.
The same applies to a result outside canonical order, an unbound pool or kind,
unsupported capacity/capability, and a generated-name collision. That makes
V1/V2 product validation independently replaceable without AST/parser exposure
or a built-in fallback.

## Baseline and evidence

`validation/fixtures/portable2d-effect-pool-v1` uses one legacy spelling whose
binder still creates canonical `spark_sprite` SpriteAsset handle, one pool slot
and request slot, and a lifetime of one. Its focused GB/NES tests observe the
visible retained-sprite publication and physical hidden output after expiry
(GB OAM Y=`160`, NES DMA snapshot Y=`239`), plus safe
VRAM/PPU/OAM publication and no unexpected reset.  The generated state is two
fixed arrays of 7-byte effect records and 6-byte request records per slot;
there is no heap, GC, boxing, delegate, virtual dispatch, metadata, or hidden
runtime identity. Runtime cost is bounded native generated work, not a global
frame budget. For `P = pool capacity`, `R = request capacity`, and `D =
definitions`, all in `[1,255]`: `Request` scans at most `R` request records;
`ProcessRequests` is at most `R x (D + P)` branch/record steps; `Update` is at
most `P x D`; and `Draw` is at most `P x D` branch steps plus at most `P`
emitted portable `Sprite.Draw` calls. The fixture has `P=R=D=1`: 1, 2, 1 and 2
bounded steps, respectively, one 7-byte `Effect`, one 6-byte request record
(13 bytes fixed runtime storage), and at most one 4-byte retained OAM entry per
target frame. GB admits at most 40 retained hardware sprites and NES at most
64, so a production descriptor must retain target sprite-budget validation
rather than treating `P=255` as physically drawable. No effect field is added
to a runtime ABI. The fixture also has native marker bounds around the exact
generated calls: `Request + ProcessRequests` and `Draw + Update` each stay at
or below 50,000 GB T-cycles and 15,000 NES CPU cycles. Those are conservative
fixture bounds, separate from the 400,000-cycle boot/play safety bound; target
scheduling and general native cycle pricing stay target-owned.

The fixture calls `fx.Draw()` unconditionally after expiry and records the
existing target-native inactive representations: GB `Y=160` and NES `Y=239`.
It introduces no source-side target branch, ABI or target intrinsic.

### Recorded execution

On candidate `d346876e475538e4c74cf7de0e32d7e3932f8f3d`, the focused baseline
commands each passed one test: `RetroSharp.GameBoy.Tests` filtered to
`Portable2DEffectPoolBaselineTests` (GB 1/1) and `RetroSharp.NES.Tests` with
the same filter (NES 1/1). The applicable architecture suite passed 136/136.
The serial `dotnet test RetroSharp.sln -m:1 --no-restore -v:q` gate passed
2,766 tests with exit `0`; its durable output is
`/tmp/retrosharp-790-sln-test-d346876e475538e4c74cf7de0e32d7e3932f8f3d.stdout-stderr`
and the matching `.exit` file. This records the fixture evidence rather than
claiming a production migration.

The empty-path plan remains a no-op (`HasDirectives == false` with zero effect
pools/definitions and no generated names).  Existing collision guards reserve
`Effect`, `EffectSpawnRequest`, definition constants and lifetime constants.
The fixture's `Spark` handle is canonical; it relies only on the already
qualified SpriteAsset contract and does not reopen its binding or physical
materialization.  #788 is closed and resource-slice selection stays separate.
Issue #800 has already moved `Animation.Frame`; this cut neither changes its
three Actor consumers nor AnimationClip/resource ownership.

## Production successor boundary

The successor may move only effect descriptor validation and source generation
from `ActorFrameworkLowerer.Effects*` into the external PRODUCT Portable2D SDK.
It must remove the corresponding built-in recognition/generation ownership,
retain a compatibility adapter for the current facade spelling during the
transition, and fail before lowering if the selected external descriptor is
missing or invalid.  It must preserve all current diagnostics, deterministic
name collisions, empty-path behavior, fixed storage and GB/NES witnesses.

Its frozen-consumer experiment must keep compiler-only artifacts and hashes
constant, invoke explicit `--no-default-libraries`, `--lib-path` and
`--sdk-plugin-path`, and vary only the external PRODUCT SDK: V1 produces the
visible/expired witness; V2 changes only that PRODUCT SDK and rejects the same
effect definition before ROM output with an author-owned diagnostic. It must
assert compiler-only hashes and the explicit flags, so no default or built-in
library can make V2 pass accidentally.

Acceptance is: no built-in fallback for the five points `Pool`/`Def` setup,
`Request`, `ProcessRequests`, `Update`, and `Draw`; diagnostics for an outside-order result,
an unbound pool/kind, unsupported capacity/capability and every generated-name
collision; the current facade remains compatible through the adapter; and the
empty path remains empty. It needs no new parser contract, actor ABI, resource
extraction, target callback, target emitter, world/spawn/projectile migration,
or storage optimization. Its only genuine coordination prerequisite is using
the integrated SpriteAsset contract without owning it.
