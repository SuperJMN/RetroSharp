# Portable2D tilemap setup qualification

Status: qualification for #817 at `origin/master` `9ed21d528fd46adfa5d5f504c7039562ee4231e4`. This document selects one successor; it does not migrate production ownership.

## Decision

Select **tilemap setup** as one family: the paired static declarations
`Tilemap.Set` / `Tilemap.Fill` (`tilemap_set` / `tilemap_fill`). They share one
portable declaration domain and one bounded target port; they are not two
independent slices. This ranks palettes and HUD behind tilemap for the next
production successor; it does not reject their eventual Portable2D ownership.

| Family | Source/planner ordering and collision | Diagnostics and current tests | Result |
| --- | --- | --- | --- |
| Palettes | Four resource ids (`palette_background`, `palette_sprite`, `palette_set`, `object_palette_set`); logical/raw legacy steps coexist with typed palette declarations. Typed palettes retain binder order before all legacy calls; repeated writes to a target palette register/slot are source ordered and later writes win. | Target slot/range diagnostics differ (GB sprite 0..1; NES sprite 0..3); current `GameBoyRomCompilerTests.Palette` and `NesRomCompilerTests.Palette` cover projection and unsupported slots. | viable later, but it requires one successor to distinguish raw, object and logical palette carriers rather than one uniform setup descriptor. |
| Tilemap setup | Two source forms and two legacy steps; direct-call traversal expands helpers in authored order, and repeated/overlapping set or fill writes are row-major, source ordered and last-write-wins. Typed resources still precede this legacy phase. | Shared deferred shape diagnostics; target-local range/capacity diagnostics. `StaticSetupTraversalCharacterizationTests` covers ordering/helper expansion, and the new GB/NES physical witnesses cover materialization and safe startup. | selected: one paired descriptor family with a bounded port. |
| HUD tiles | One legacy `HudSetTile` step, ordered in the same legacy phase; repeated cells are target-owned collisions. Typed resources still precede it. | GB Window behavior and mode diagnostics are covered by `GameBoyRomCompilerTests.WorldCamera`; NES preserves the deterministic unsupported HUD-mode diagnostic in `NesRomCompilerTests.Diagnostics`. | viable later: retain the exact unsupported diagnostic as its acceptance path; not selected because it lacks the symmetric two-target physical materialization available for tilemap. |

## Observed contract and traversal

The Portable2D package declares exactly `Set(i16 x, i16 y, i16 tile)` and
`Fill(i16 x, i16 y, i16 width, i16 height, i16 tile)`: required positional
constant operands, arities 3/5, no defaults and no optional/named public form.
Each direct call reachable in `Main` contributes one setup fact; duplicates are
intentional and later writes win. `SdkDirectCallTraversal` expands ordinary and
SDK-role helpers in authored call order after binding helper arguments, ignores
nested control flow, and treats these two names as leaves. It does not merge
them with typed resources.

`SdkStaticSetupPlanner.Create` produces `SetTile`/`FillTiles` with invocation
name and integer facts. A malformed arity, nonconstant argument, recursive or
invalid helper traversal is caught once as a positional `DeferredDiagnostic`;
the target throws it when reached. `TypedResources` always materialize in binder
order before every `LegacySteps` entry, so typed failure precedes a later legacy
diagnostic; legacy entries otherwise retain traversal order.

Both materializers consume only the parser-free step union. GB validates
`x,y:0..31`, `tile:0..255`, `width,height:1..32`, then rejects a fill past its
32x32 map. NES validates `x:0..31`, `y:0..29`, `tile:0..255`,
`width:1..32`, `height:1..30`, then rejects a fill past its visible 32x30
nametable. Both apply a row-major fill, keep last-write-wins, and retain all
addressing, startup upload, scheduling and unsafe-write policy.

The witness added with this qualification boots a set plus a two-cell fill and
observes GB VRAM `$9843..$9845` and NES PPU `$2043..$2045`; it asserts GB
`ResetCount == 0`, NES `ResetCount == 1`, no rejected LCD-on GB VRAM writes,
and NES rendering-time PPUDATA writes only in vblank. The physical startup
work is a full 1024-byte GB tilemap upload and a full 2048-byte NES nametable
upload, not a one-write `Set` or a bounded `Fill` upload claim. The existing
target boot schedules remain the authority for actual cycle and frame budgets.

## Successor boundary

The successor removes only built-in `TilemapSet`/`TilemapFill` descriptor
registration, their `SdkStaticSetupPlanner.ParseSetTile/ParseFillTiles` routing,
and the matching materializer switch routing. It retains legacy raw-name
compatibility, direct-call traversal, `SdkStaticSetupPlan` phase ordering,
deferred diagnostics, generic `SetTile`/`FillTiles` carriers until the product
successor replaces them, and every target's range, capacity, physical-write and
target policy.

Portable2D should own an immutable parser-free `TilemapSetupDescriptor`:
`Kind` (Set or Fill), invocation name, and the five normalized integers (Set
uses only x/y/tile). It accepts no AST, host path, target memory/emitter,
compiler callback or scheduler. A bounded target port receives one descriptor
at a time and either applies its target-local validation/materialization or
returns the existing target diagnostic. The host still parses constants,
performs direct-call traversal, preserves authored order and creates deferred
diagnostics; targets still own all ranges that differ by target, map capacity,
addressing, uploads, timing and safety.

Frozen compiler-only proof: compose an external Portable2D source package and
its descriptor/plugin with `--no-default-libraries --lib-path <external-sdk>
--sdk-plugin-path <external-plugin>`. V1 accepts a fixture `Tilemap.Set` fact
with tile 1 and materializes it at `(3,2)`; replace only the external plugin
with V2, which accepts tile 2 and materializes 2 at the same cell. The GB and
NES physical witnesses must observe that delta, and a V1-only invalid tile-2
diagnostic must disappear under V2. The harness clears inherited library/plugin
inputs and verifies the compiler contains no source-tree fallback. This proves
descriptor replacement rather than a compiler built-in branch.

The one production successor is **#834: PRODUCT: externalize Portable2D
Tilemap.Set/Fill declarative setup descriptor**.
