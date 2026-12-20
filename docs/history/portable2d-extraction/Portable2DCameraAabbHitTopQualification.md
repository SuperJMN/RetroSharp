# Portable2D camera AABB hit-top qualification (#853)

Status: **blocked by one precise prerequisite**. Baseline:
`portable2d-camera-aabb-hit-top-v1`. Base inspected: `origin/master`
`e4de9a6c97778ecb4e657ee481d6c1ebec4296c2`.

## Decision

`Camera.AabbHitTop(screenX, worldY, width, height, flags)` is the next
independent camera-query candidate after external `Camera.AabbTiles`, but it is
**not a production successor yet**. Its complete-word result cannot pass
through the current plugin value path without corruption.

| candidate | coupling | result |
| --- | --- | --- |
| `Camera.AabbHitTop` | Expression-only query with its own capability, target lowerers, and a full-word result contract. | Blocked by the result-shape prerequisite below. |
| `Camera.Init`, `SetPosition`, `Apply` | Own camera state, streaming/residency and target frame/PPU/OAM policy. | Deferred. |
| `Camera.ScreenAabbTiles`, `Camera.ScreenAabbHitTop` | Separate screen-Y coordinate contract and operations. | Deferred. |
| other collision APIs | Direct-world and boolean collision use different capability/return contracts. | Deferred. |

## Current trace and why it blocks extraction

The facade supplies five public operands: byte `screenX`, complete-word
`worldY`, constant/sprite `width`, byte `height`, and folded flags `0..7`. It
binds hidden `WorldId="default"`; target recognition retains four runtime
operands and the compile-time `EnumFlags` operand. The collector preserves the
word and its folded offset in `Sdk2DOperation.CameraAabbHitTop`; the existing
CompilerModel validator retains its geometry/range diagnostics and requires
`CameraRelativeAabbHitTop`. GB and NES advertise that capability and lower the
operation through their collision lowerers.

A match returns an aligned world tile top (`0..32760`); no match is complete
word `-1` (`0xFFFF`): `HL` on GB and `A:X` on NES. But the generic plugin
`I16` dispatch currently rebuilds every plugin result as a zero-extended byte:
GB copies `A` to `L` then sets `H=0`; NES sets `X=0`. Thus a plugin-owned
hit-top would corrupt `-1` and every top above 255 before ordinary expression
storage. `AabbTiles` does not expose this flaw because its result is `0`/`1`.

## Required prerequisite: complete-word plugin result shape

Before considering an `AabbHitTop` migration, define and prove one explicit
plugin `I16` result-shape contract that distinguishes a zero-extended byte from
a target-emitted complete word. The descriptor and lowering context must declare
the shape; both runtime compiler bridges must preserve `HL`/`A:X` for the
complete-word shape and retain their current widening only for byte-shaped
operations. Preflight must reject a hook that claims a complete word without
the corresponding target terminal. The proof must use external composition on
both targets and observe an aligned positive top above 255 and `0xFFFF` no-hit
through assignment and a further value use, with no fallback to a built-in.

That prerequisite does not transfer collision semantics to PRODUCT. A later
operation-specific cut must retain or rebind the existing collector operand
shape (`SdkByteExpression`, `SdkWordExpression` plus offset, `SdkAabbExtent`),
`Sdk2DOperation.CameraAabbHitTop`, and CompilerModel geometry/capability
diagnostics exactly as `AabbTiles` does. PRODUCT can own only its descriptor,
source facade, operation-specific validation facts and a bounded target port;
the host keeps canonical operation construction, implicit default/active-world
binding, generic evaluation, diagnostic precedence and erasure. Targets retain
map selection, camera configuration, bounds, collision traversal, ABI registers,
instruction selection and all physical PPU/OAM/frame policy.

The fixture composes Portable2D explicitly and observes `topHit=256` and
`noHit=-1` (`0xFFFF`) on GB and NES. Both result bytes are traced inside their
marker intervals; bounds are 16,000 GB T-cycles and 400 NES CPU cycles. It also
asserts GB LCD/OAM safety and resets, plus NES unsafe PPU/OAM writes and new
resets. The Hazard is resident but outside the probe, so no-hit cannot use GB's
absent-flag shortcut.

## Frozen plan after the prerequisite

Only after complete-word result shape is proven, frozen V1 may compose an
external Portable2D plugin with `--no-default-libraries`, explicit `--lib-path`
and `--sdk-plugin-path`, compiler-only hashes, and productive plugin PE
metadata. V2 changes only the external hit-top validator and rejects the same
source before ROM output while compiler hashes remain equal. Negative controls
must reject missing result-shape terminal, capability, actual port, or PRODUCT
plugin before output; no legacy built-in fallback is allowed. This is a plan,
not authorization to migrate `AabbHitTop` or any other API.
