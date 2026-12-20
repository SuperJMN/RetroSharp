# Portable2D camera screen-AABB qualification (#859)

Status: **implemented by #861 as the bounded successor**. Baseline:
`portable2d-camera-screen-aabb-tiles-v1`. Base inspected: `origin/master`
`04ecc0e1efb6273a9dd0a478b55bc1325915a9f9`.

## Decision

Select only **`Camera.ScreenAabbTiles(screenX, screenY, width, height, flags)`**.
It is an expression-only screen-coordinate predicate after generic evaluation:
it neither changes camera state nor starts streaming, activation, a transfer, or
a physical commit. `Camera.AabbTiles` and `Camera.AabbHitTop` are already
external PRODUCT operations; this is the next independent screen-coordinate
cut, not a migration of their target policy.

| candidate | coupling | decision |
| --- | --- | --- |
| `Camera.ScreenAabbTiles` | Canonical `0`/`1` predicate, one capability, existing screen projection and collision lowerers. | **Selected.** |
| `Camera.ScreenAabbHitTop` | Different `CameraRelativeAabbHitTop` capability and screen-top result (`0..255`, `255` no-hit), despite sharing projection helpers. | Deferred independently. |
| `Camera.Init`, `SetPosition`, `Apply` | Own camera state, residency, streaming, PPU/OAM/frame scheduling and publication. | Deferred. |
| direct-world queries and activation | Different world-selection and target support contracts. | Deferred. |

`ScreenAabbHitTop` is not a harmless return-type variation: it reports a tile
top in screen coordinates, not a boolean. Its product validation, target hook,
semantic V2 observation, and compatibility obligations must therefore be
qualified in its own cut. No prerequisite blocks `ScreenAabbTiles`: the existing
plugin `SdkPluginI16ResultShape.ZeroExtendedByte` terminal is exactly its
canonical result shape on both targets.

## Retained contract and ownership

The public facade keeps five `i16` source operands in order: `screenX`,
`screenY`, `width`, `height`, `flags`. The host synthesizes the hidden active
`WorldId="default"`, preserves byte-backed X and Y, folds a constant Y offset,
and owns width/height/flags range diagnostics. The PRODUCT descriptor receives
four runtime operands and only the folded `EnumFlags` operand at slot 4. The
result is precisely `i16 0x0000` or `0x0001`; #861 declares
`SdkPluginI16ResultShape.ZeroExtendedByte` and both GB/NES result terminals
zero the high byte.

PRODUCT owns one descriptor, source-facing selection, operand-role validation,
and a typed screen-AABB port. The host retains parsing, generic evaluation,
implicit default/active-world binding, canonical operation construction/erasure,
and diagnostic precedence. GB/NES retain camera state, screen-to-world
projection, active/default-world realization, collision traversal, ABI,
instruction selection, map representation, and every PPU/OAM/frame safety
decision. The typed port receives only the four resolved runtime operands and
folded flags; it receives no parser AST, builder, map, RAM, scheduler, or raw
emitter.

## Stable causal evidence

The explicit-composition fixture initializes a four-column default world with a
Solid tile one camera tile to the right and a Hazard outside both Solid probes.
It initializes both result locals to `0xFFFF`, observes `miss=0x0000`, moves
the camera by eight pixels, then observes the same screen AABB as
`hit=0x0001`, then derives `observed=miss+hit=0x0001` after both stores. GB and
NES tests trace and read both bytes of all three values and `done`, require
16,000 GB T-cycles / 500 NES CPU cycles per marker-to-marker query interval,
and reject resets or unsafe video/OAM writes. The NES gate examines its primary
CPU's entire reset-to-`done` write history; it has no warmup or discarded prefix.
The interval excludes boot, the camera move, and the later derived-value use;
it bounds the query rather than reclassifying camera movement as product work.

## Implemented production successor and frozen proof

Issue #861 replaces only the built-in screen-AABB catalog descriptor, collector
reader/validator branch, runtime dispatch arm, and facade intrinsic ownership
with `RetroSharp.Portable2D.CameraScreenAabbTiles` and a typed port that invokes
the existing target lowerers. It does not remove either target lowerer or
migrate camera/world lifecycle, `ScreenAabbHitTop`, ABI, or physical policy.

Frozen V1 copies the compiler only, composes an external Portable2D plugin with
`--no-default-libraries`, explicit `--lib-path`, and `--sdk-plugin-path`, and
records compiler-only hashes plus productive-plugin PE metadata. It runs this
unchanged fixture on GB/NES. V2 changes only the external ScreenAabbTiles
validator/semantic observation so the same source fails before ROM output;
compiler hashes remain equal. A guard must prove no legacy built-in descriptor,
collector case, target catalog factory, or fallback resolves the operation.
Negative controls separately reject missing PRODUCT, capability, actual port,
or `ZeroExtendedByte` terminal before output. #861 is implemented and this
commit is a local candidate pending normal review/integration; it makes no
claim about remote integration.
