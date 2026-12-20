# Portable2D Actor and Tiled transformation qualification

Issue #886 qualifies the
boundary, ownership, and extraction lotting of the residual Actor Framework and
Tiled spawning surface (`Actors.Pool`, `Actors.SpawnLayer`, `Actors.SpawnWindow`,
and `Enemies.*`) identified in row 37 of
`docs/Portable2DResidualOwnershipCensus.md`. This is an architectural
qualification, not a production migration.

## Decision

1. **Split Core Actor Pool from Tiled Spawning**:
   Split Core Actor Pool & Enemy Definitions (`Actors.Pool`, `Enemies.Def`,
   `Enemies.*` lookup helpers, and pool lifecycle dispatch) from Tiled Spawning
   (`Actors.SpawnLayer`, `Actors.SpawnWindow`).

   - **Lifecycle Independence**: `Actors.Pool` supports two independent and
     mutually exclusive lifecycle protocols:
     - *Custom-published pools* (via `Place(slot, ...)` and `Despawn(slot)`),
       used in arena/boss stages (such as Frost Arena) and standalone scenes.
     - *Tiled map-driven activation* (via `SpawnLayer` and `SpawnWindow`), used
       in scrolling platformers.
     `ActorFrameworkLowerer.ValidateCustomPublicationProtocol` explicitly
     forbids mixing them: a custom-published pool cannot declare
     `Actors.SpawnLayer` or `Actors.SpawnWindow`. Because they do not share a
     single bounded lifecycle, the census decision rule (*"Keep Actor/Tiled
     together only if one observed fixed transformation bounds their shared
     lifecycle; otherwise split"*) mandates splitting them.
   - **Layering and Dependency Boundaries**: Core Actor Pool & Definitions
     operate purely on authored C# syntax, type-safe enum discriminators
     (`EnemyBehavior`), and canonical resource handles (`SpriteAsset`,
     `AnimationClip`). They have zero file I/O or XML/JSON parsing dependencies.
     Conversely, `SpawnLayer`/`SpawnWindow` inherently depends on compile-time
     map asset ingestion (`LogicalTiledMapImporter.Load` parsing `.tmx`/`.tmj`
     files from disk), world coordinate systems, and ROM spawn tables.
     Bundling Tiled map parsing into the plugin transformation would violate the
     parser-free, file-free, zero-runtime plugin ABI contract.

2. **Core Actor Pool Transformation Selection**:
   Select the **Core Actor Pool & Definition transformation**:

   ```text
   Actors.Pool + Enemies.Def (with EnemyBehavior: Walker, Flyer, Patrol, Shooter, Chaser, Hazard)
     -> Enemies.* property lookup helpers (Behavior, Speed, Hp, Cooldown, ContactDamage, HitboxWidth, HitboxHeight)
     -> pool.Place / pool.Despawn (custom lifecycle)
     -> pool.Update -> pool.Draw / pool.DrawAndTouchPlayerTop / pool.DrawAndCapturePlayerTop
   ```

   - **PRODUCT owns**:
     - The portable `Actor` struct definition and fixed state storage array.
     - Constant generation for enemy properties (`<Enemy> = <id>`, `<Enemy>Behavior`, `<Enemy>Speed`, etc.).
     - Pruned property lookup functions `enemy_<prop>(kind)`.
     - Behavioral update state routines for all 6 behaviors.
     - High-level draw and player-collision dispatch statements.
   - **Host retains**:
     - Syntax parsing, `[sdk_role]` attribute recognition, and call validation.
     - Resolution of canonical `SpriteAsset` and `AnimationClip` handles.
     - AST insertion, name collision verification (`ValidateNameCollisions`), and finalization.
   - **Targets (GB/NES) retain**:
     - Metasprite geometry and budget enforcement (GB 10 sprites/scanline, NES 8 sprites/scanline; 40 vs 64 OAM limit).
     - Target OAM allocation and DMA transfer servicing.
     - Bank placement of generated update/draw routines.
     - Physical execution safety, APU/PPU timing, and zero runtime allocations.

3. **Disposition of Tiled Spawning**:
   `Actors.SpawnLayer` and `Actors.SpawnWindow` are retained as
   **host-owned level data activation / compiler-model integration**. They
   read `.tmx`/`.tmj` files via `LogicalTiledMapImporter`, generate static ROM
   spawn tables (`__<pool>_spawn_x`, `__<pool>_spawn_y`, `__<pool>_spawn_kind`),
   and emit camera-relative spawn triggers that insert into an active
   `ActorPool`. They carry no independently variable portable gameplay rules and
   require no separate plugin descriptor.

## Comparison

| Axis | Core Actor Pool & Definitions | Tiled Spawning (`SpawnLayer` / `SpawnWindow`) |
| --- | --- | --- |
| **Inputs** | Capacity literal; enemy definitions with behavior, numerical stats, optional sprite/animation/defeat handles | Pool identifier, map path / WorldAsset handle, object layer name string, optional window left/width literals |
| **External Dependencies** | Zero file I/O; only canonical asset handles | File I/O, `LogicalTiledMapImporter`, XML/JSON parser, Tiled object layer schema |
| **Generated Output** | `struct Actor`, pool array, enemy property constants, pruned lookup helpers, behavior update functions, draw dispatch | ROM coordinate tables (`_x`, `_y`, `_kind`), pending spawn flags array, camera-relative trigger statements |
| **Target Divergence** | GB/NES metasprite scanline budgets (10 vs 8), OAM capacity (40 vs 64), bank placement | Target ROM table banking and coordinate range clamping |
| **Lifecycle Coupling** | Autonomous (custom-published or manually driven) | Depends entirely on a target `ActorPool` being declared |

## Current Plugin Transformation Contract

Following the proven architecture of `SdkPluginEffectPoolTransformationDescriptor`
and `SdkPluginProjectilePoolTransformationDescriptor`, the external PRODUCT SDK
owns these immutable, parser-free DTOs:

```csharp
public sealed record SdkPluginActorPoolTransformationDescriptor(
    string TransformationId,
    Func<SdkPluginActorPoolTransformationContext, SdkPluginActorPoolTransformation> Transform);

public sealed record SdkPluginActorPoolTransformationContext(
    IReadOnlyList<SdkPluginActorPoolDefinition> Pools,
    IReadOnlyList<SdkPluginEnemyDefinition> Definitions,
    IReadOnlyList<SdkPluginActorLifecycleCall> Calls,
    IReadOnlyList<string> UsedLookupProperties,
    SdkPluginActorPoolCapabilities Capabilities);

public sealed record SdkPluginEnemyDefinition(
    string Name,
    int Id,
    string Behavior,
    string? SpriteHandle,
    string? AnimationHandle,
    int? Speed,
    int? Hp,
    int? Cooldown,
    int? ContactDamage,
    int? HitboxWidth,
    int? HitboxHeight,
    int? DefeatedFrame,
    int? DefeatedTicks,
    string? BehaviorDisplayName = null);

public sealed record SdkPluginActorPoolTransformation(
    string GeneratedSource,
    IReadOnlyList<SdkPluginActorPoolReplacement> OrderedReplacements,
    IReadOnlyList<string> GeneratedNames,
    IReadOnlyList<string> DefeatedKindNames);
```

Per #894, `Enemies.Def`
defaults (e.g. `DefaultEnemyHp = 1`, `Speed = 0`) and domain validation (known
behaviors, non-zero `DefeatedTicks`, and combinations such as `DefeatedTicks`
requiring `DefeatedFrame`) are PRODUCT-owned. The generic host preserves `null`
for unauthored properties without collapsing them into defaults prior to
PRODUCT transformation.

The checks retained outside PRODUCT are deliberately limited and classified as
follows. Tests name stable observable contracts rather than implementation
details.

| Retained check | Owner and reason | Source evidence | Focused executable evidence |
| --- | --- | --- | --- |
| Declaration type/casing, required named arguments, supported property names, identifier shape, and literal-byte shape/range | Generic host syntax and binding. These checks preserve authored facts; they do not choose gameplay defaults or accepted behavior values. | `Actors.ReadDefinition`, `ValidateCanonicalDeclaration`, `RequiredQualifiedBehavior`, and `OptionalLiteralByte` | `Canonical_actor_declaration_diagnostics_are_specific`, `Rejects_invalid_actor_defeated_lifetime_configuration`, and `Host_preserves_omitted_definition_fields_as_null_without_collapsing_gameplay_defaults` |
| Canonical `SpriteAsset` and `AnimationClip` identity | Generic host resource binding. PRODUCT receives only canonical handles and never reads files or compiler registries. | Resource-handle resolution in `Actors.ReadDefinition` | `Canonical_enemy_definition_rejects_undeclared_animation_handle` and the existing Actor sprite/animation lowering tests |
| Descriptor presence, ordered callsite replacement, parser sealing, generated-name manifest, and bounded generated-source shape | Generic host composition and proof. This verifies PRODUCT output without supplying fallback gameplay semantics. The currently sealed `Actor` storage shape is transitional and belongs to the separate #896 migration. | `SdkPluginActorPoolSourceAdapter.Prepare`, `ValidateReplacements`, and `ValidateProgramShape` | `Actor_pool_has_no_builtin_transformation_fallback`, `Actor_pool_host_rejects_malformed_product_source`, `Actor_pool_host_rejects_product_replacement_outside_canonical_order`, and `Actor_pool_rejects_every_product_generated_name_collision` |
| Tiled spawn ingestion and rearm mechanics | Host-owned level-data activation. The host consumes PRODUCT's bounded `DefeatedKindNames` result; it does not infer defeat policy from authored `Enemies.Def` fields. Tiled file ingestion remains outside this extraction. | `Actors.RewriteSpawnDirective` and `ActorDefeatedExpression` | `Tiled_spawn_rearm_uses_the_product_defeated_kind_manifest` plus existing Tiled spawn-window activation tests |
| Metasprite geometry, per-scanline/OAM capacity, target storage limits, banking, and safe VRAM/PPU/OAM timing | GB/NES physical responsibility. Shared frontend checks only apply target-provided capabilities and resolved target geometry; they do not reinterpret enemy gameplay properties. | `Actors.ValidatePoolSpriteBudgets` plus the GB/NES runtime, layout, scheduler, and ROM builders | `Rejects_actor_draw_loop_that_exceeds_game_boy_hardware_sprite_budget`, `Rejects_actor_draw_loop_that_exceeds_nes_hardware_sprite_budget`, target storage-capacity tests, and the GB/NES frozen actor-pool acceptance tests |

The accepted behavior set, all unauthored property defaults, and defeat-setting
combinations are therefore PRODUCT policy. No host or target check may use
absence as an implicit gameplay value.

The transformation context receives only immutable scalar facts and canonical
resource handles, ensuring complete zero-cost cartridge compilation without
heap allocation, reflection, or compiler service callbacks.

## Successor and Roadmap

- **Graduated Successor**:
  Create exactly one bounded production successor:
  **`SDK: externalize Portable2D core actor-pool transformation`**.
  It externalizes `Actors.Pool`, `Enemies.Def`, and `Enemies.*` through
  `SdkPluginActorPoolTransformationDescriptor` while retaining host orchestration
  and target metasprite/OAM safety.
- **Tiled Spawning**:
  Retained as host/compiler-model activation; no separate extraction lot.
- **Subsequent Lot**:
  After the core actor-pool extraction is integrated, proceed directly to the
  final family: **residual-coupling and frozen-consumer closure**.
