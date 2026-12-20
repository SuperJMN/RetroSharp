# Portable2D camera/world query qualification (#816)

Status: qualified for exactly one bounded successor. Baseline:
`portable2d-camera-world-query-v1`. Base inspected: `origin/master`
`aeeaf1eba561b26f475134676302cfa4047d87df`, including #812 (`09560f2`).

## Decision

Select exactly **`Camera.AabbTiles`**, the word-world-Y camera-relative
predicate. `AabbHitTop` has its own capability, descriptor, lowerer, word
return ABI and accepted/rejected support matrix; it is therefore explicitly
outside this cut. The screen-coordinate pair is also separate.

| candidate | support and coupling | result |
| --- | --- | --- |
| `Camera.SetPosition` + `Camera.Apply` | GB stages up to two 8px crossings per axis; NES admits one crossing. Both retain requested/prepared/resident/visible state, streaming, frame-safe commit, OAM and budget scheduling. | Deferred: no complete external cut without moving physical policy. |
| `Camera.AabbTiles` | Both targets advertise `CameraRelativeAabb`; it is an expression-only call after generic evaluation and does not mutate camera, stream, PPU/OAM or frame state. | **Selected.** |
| `Camera.AabbHitTop` | It needs a distinct `CameraRelativeAabbHitTop` capability, target lowering and complete-word result/narrowing contract. | Deferred independently. |
| direct tile/flag queries | `World.TileFlagsAt`/world AABB are GB-only (`WorldTileFlags`/`WorldAabb`); NES intentionally rejects them. They also retain a distinct active-world direct-reader shape. | Deferred; do not add NES symmetry. |

#812 remains a declaration-only prerequisite, not an operand of this operation.
The current API queries the implicit default/active world; its host-owned
canonical guard requires no source `WorldAsset` argument. The baseline uses one
declared startup `WorldAsset` only to prove that existing identity/materialization
continues to provide that implicit world. This successor must preserve that API
and host rule; it must not invent an `AssetRef`, path, fallback identity, or
world-selection policy.

## Current trace and observable contract

`camera.rcs` presents five source arguments in this order: `screenX`, `worldY`,
`width`, `height`, `flags`. Facade inlining reaches `camera_aabb_tiles` or
`camera_aabb_tiles`. The target catalog resolves four runtime operands in the
same order (`screenX`, `worldY`, `width`, `height`) and one compile-time
`EnumFlags` operand; collection freezes `screenX` as byte, `worldY` as complete
little-endian word plus folded constant offset, width as constant/sprite extent,
height `0..255`, and flags `0..7`. Current collection uses `WorldId="default"`;
the successor preserves that host-owned implicit-world spelling and does not
bind a new resource operand.

`AabbTiles` is a value in assignments, casts, arguments, conditions and inlined
contextual helpers. It returns canonical `0`/`1` in the low byte and is
zero-extended to `i16`. Generic parser/extern arity and return checks precede
portable shape checks, capability/actual-port preflight, then target map/camera
diagnostics. Unsupported forms remain deterministic: absent capability/port,
missing camera/map flags, width/span/height/flags violations, and invalid host
implicit-world state. No source fallback to a built-in is permitted.

`Sdk2DOperationValidator` currently requires the `CameraRelativeAabb` mode and
screen geometry; `GameBoySdkOperationLowerer.Collision` and
`NesSdkOperationLowerer.Collision` retain map lookup, bounds, packed-world
helpers and instruction emission. The GB/NES runtime compiler dispatch arms
consume the collected operation and perform widening. The operation neither
closes a frame budget region nor schedules a physical write. Its current target
route reads the already resident active map; it does not initiate streaming,
activation, a cold upload, or a physical commit. Thus raw/packed placement and
cold transfer are target preparation concerns, not `AabbTiles` execution paths.
The focused 3x2 map executes the relevant resident nine-probe miss route across
four distinct tiles (and the matching early-hit route) under timestamped source
markers.

## Causal same-source baseline

`validation/fixtures/portable2d-camera-world-query-v1/src/main.rcs` declares
one #812-shaped `WorldAsset`, never activates it, initializes a 3x2 startup
camera, then observes solid `hit=1` and hazard `miss=0`. The map's one Hazard
is outside the sampled AABB, preventing GB's absent-flag fast path. Both bytes of
each observed `i16` (`hit`, `miss`, and `done`) are checked, so the test detects
a missing zero extension. The same explicit Portable2D composition runs on GB
and NES and proves respectively: no unapplied LCD-on VRAM write/no pre-VBlank
OAM write/zero resets; and zero unsafe PPU/OAM writes, zero new resets (one boot
reset). `hitStarted`/`hitDone` and `missStarted`/`missDone` are traced writes;
the complete marker-to-marker query intervals are bounded by **16,000 GB
T-cycles** and **400 NES CPU cycles**. Each interval includes its query and
terminal marker store, including the nine-probe resident miss across four
distinct tiles; it excludes boot/materialization and is asserted by the tests,
so these are target-native operational bounds rather than boot-to-done limits.

## Smallest parser-free successor

Add one PRODUCT value descriptor, e.g.
`RetroSharp.Portable2D.CameraAabbTiles`: `ReturnKind=I16`, `CallKind=Value`,
four opaque runtime operands in their existing order, and folded enum flags.
It has no resource operand: the retained host resolves the implicit default
world exactly as today. Portable validation owns only arity, operand roles and
width/range facts. One finite capability and actual-port preflight occur before
ROM construction.

The only new port is a typed `SdkPluginCameraAabbTargetPort` with one method
equivalent to `EmitAabbTiles(RuntimeOperand screenX, RuntimeOperand worldY,
RuntimeOperand width, RuntimeOperand height, flags)`. Tokens are opaque: the
product receives no AST, parser, compiler, builder, map, runtime memory,
scheduler or raw emitter. Each adapter maps them to its already-resolved
expressions and invokes its existing
lowerer. The compiler retains generic evaluation, canonical handle
creation/erasure, preparation order and diagnostic precedence; targets retain
all map representation, active-world state, streaming/cache/bank choices,
runtime ABI, instruction selection, PPU/OAM safety and scheduling.

One successor removes only `AabbTiles`' built-in catalog descriptor/operation
member, collector reader/validator branch, runtime-compiler dispatch arm, and
source-facade intrinsic ownership, replacing them with the PRODUCT descriptor
and typed-port hook. It does not remove target collision lowerers. It must not
migrate WorldAsset binding/materialization, activation policy, `AabbHitTop`,
screen queries, Actor generation, ABI or target policy.

Frozen proof fixes the source fixture, maps, compiler-only hashes and target
adapters. PRODUCT V1 is composed solely with `--no-default-libraries`, explicit
`--lib-path` and `--sdk-plugin-path`; PE metadata proves productive plugin
provenance. V2 changes only one descriptor validator/semantic observation
(accepted solid query versus deterministic author diagnostic) while all compiler
hashes remain equal. Both accepted runs retain the GB/NES logical, safety and
semantic and safety observations. Negative controls reject missing capability,
missing actual port and an alternate legacy built-in catalog fallback before
ROM output. WorldAsset kind/forgery controls remain owned by #812, since this
operation has no resource operand.

The sole production successor is the externalization above. Its only
architectural dependency is integrated #812; #815 remains separate because
this cut observes the already-started world and cannot choose or commit one.
