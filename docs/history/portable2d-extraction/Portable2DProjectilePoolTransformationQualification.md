# Portable2D projectile-pool transformation qualification

Issue #819 compares the
next bounded Actor-framework transformation. This is a qualification, not a
production migration.

## Decision

Select the **complete current fixed projectile-pool transformation**:

```text
Pool + Def -> Request -> ProcessRequests -> Update -> Draw
                                \-> TouchTiles | TouchActors | TouchHero
```

`Def` therefore includes both teams; Linear and GravityArc; None, Expire and
Bounce tile policy with required bounce speed; canonical SpriteAsset; all
literal speed/damage/lifetime/hitbox facts; and optional spawn, impact and
expiry Effect references. The transformation owns the effect enqueue on all
three paths and the source for tile, actor and hero collision calls. It may not
remove Pool/Def or a lifecycle call while leaving its existing builtin as a
parallel fallback. The deliberately small V1 fixture exercises one linear Hero
shot only; it is a causal physical witness, not a claim that the descriptor
supports only that variant.

## Comparison

| Axis | Actor pool/definition + `Enemies.Speed`/Update witness | Complete projectile pool |
| --- | --- | --- |
| Immutable inputs | capacity; six behaviors; metadata; optional sprite/animation/defeat facts | H/E/request capacities, margin/effect pool; all definition and effect facts above; ordered operands |
| Generated output | `Actor`, constants, used lookup helper and behavior update; later consumers share the same definition | `Projectile`, request record, three arrays, constants, direct loops/dispatch and no generated functions/tables |
| Diagnostics/capabilities | declaration shape/name, behavior/metadata, update/draw, sprite geometry/budget | literal limits, team/behavior/collision/bounce/effect resolution, call arity/order, update/draw/camera and optional collision/effect/actor surfaces |
| Tests/size | Actor suites cover publication, capture and spawn; implementation is 1,250 + 2,991 LOC | nine focused GB projectile cases cover gravity, both tile outcomes, all three effect moments and actor/hero collision; 431 + 896 LOC |

Tiled/World is **not** inherent to the minimal Actor witness; it is only added
by Actor spawn calls. Actor is nevertheless larger because its definition is
shared by custom publication/capture, target sprite-budget checks, six behavior
updates and optional animation/defeat handling. Projectile remains the smaller
complete product cut even after its optional collision links are retained.

## Ownership and complete boundary

PRODUCT receives immutable canonical pool/definition facts (with authored pool
numeric options preserved as nullable integers so the PRODUCT owns default
selection and domain range validation: `hero: 3`, `enemy: 8`, `requests: 8`,
`offscreenMargin: 16`), typed call operands, viewport/camera facts and, only
when referenced, sealed host projections of effect storage and actor-pool fields.
It returns complete generated source, ordered replacements and every generated name.
It does not receive syntax, parser/compiler services, target memory/emission or
callbacks. The host retains facade recognition, parsing, canonical identities,
operand retention, cross-domain existence/order validation, insertion, finalization,
helper expansion and diagnostics. GB/NES retain geometry/capacity, ABI, OAM/DMA,
scheduling, banking and physical safety.

The successor must replace, with no builtin fallback, exactly Pool, Def,
Request, ProcessRequests, Update, Draw, TouchTiles, TouchActors and TouchHero.
It reserves `Projectile`, `ProjectileSpawnRequest`, hero/enemy/request arrays,
team/behavior and all `Def*` constants plus helper locals. It rejects duplicate,
unbound or out-of-order calls, malformed operands/names, unavailable
cross-domain surface, unknown kind/effect and unsupported capability before ROM
construction. Empty input remains empty; storage is fixed arrays/direct
branches. This requires a new finite
`SdkPluginProjectilePoolTransformationDescriptor`: the existing
`EffectPool`-specific descriptor cannot be widened safely into an AST/IR/pass.

## GB/NES witness and successor

`validation/fixtures/portable2d-projectile-pool-v1` explicitly composes the
same source on GB/NES: canonical `shot_sprite`, H=E=R=1, one linear Hero request
at `(40,60)`, Draw then Update, lifetime one. Tests observe GB OAM Y `76` then
`160`, NES DMA Y `59` then `239`, zero unsafe video/OAM writes and no unexpected
reset. It uses two 12-byte Projectile records plus one 8-byte request record:
32 bytes fixed storage. Request is O(R); Process, Update, Draw and optional
contacts are bounded fixed-capacity dispatch/loops; the fixture's native
markers are <=75,000 GB T-cycles and <=25,000 NES CPU cycles, under its
400,000-cycle boot ceiling.

Create only **SDK: externalize Portable2D fixed projectile-pool
transformation**, native successor of #767.
It has no WorldAsset or MusicAsset dependency: #812 and #827/#828 are already
integrated; this cut changes neither. Frozen V1/V2 fixes compiler-only host,
source, adapters, asset and `--no-default-libraries --lib-path
--sdk-plugin-path`; PE metadata proves provenance. V1 passes this causal
witness; V2 changes only PRODUCT and rejects the same definition pre-ROM,
proving no builtin fallback.
