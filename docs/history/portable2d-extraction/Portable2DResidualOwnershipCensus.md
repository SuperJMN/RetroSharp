# Portable2D residual ownership census

## Scope and decision rule

This census is the planning checkpoint for issue #767 after `origin/master`
`1a0595853389e6317d6647678ceb4e1ab23021d6` (2026-09-10).  It inventories the
remaining public Portable2D surface, not a promise to migrate every name.
`PRODUCT` means the independently supplied `RetroSharp.Portable2D` plugin;
`host` means generic parsing, composition, binding and proof; `GB` and `NES`
mean target-owned physical policy.  A row is migratable only when it has
independently variable portable meaning and a bounded port.  Hardware timing,
storage, ABI, bank placement, diagnostics, and instruction emission stay at
the target.

`Sdk2DOperation` is an existing host collection/model bridge, not evidence
that a source call belongs to the host.  The target intrinsic catalog is a
capability registry; it remains legitimate for target-owned calls and must not
be used as a second Portable2D semantic owner.

## Matrix

| Surface | Current central mechanics | Correct owner and GB/NES divergence | Port / frozen proof | Disposition and delivery lot |
| --- | --- | --- | --- | --- |
| `Sfx.Asset` | The package publishes the typed one-path factory, while the generic binder creates `SoundEffectAssetDeclaration`; GB/NES static materializers convert and place it. | Generic host owns canonical declaration identity; no independently variable PRODUCT envelope exists. GB VGZ/DMG channel and NES VGM/2A03 trace rules are physical. | #876 records typed/legacy forms, identity, target traces, and the direct-format counterevidence. | **Retain as generic-host declaration plus target materialization.** Do not migrate; `Sfx.Play` remains a separate target-operation question. |
| `Sfx.Play` | `RetroSharp.Portable2D.SfxPlay` is a PRODUCT zero-runtime operation with one `sfx_asset` `AssetRef`; the generic binder owns that handle's identity. | PRODUCT owns only authored start/restart of the already PRODUCT-owned replaceable channel. GB/NES retain playback, APU writes, channel arbitration, restoration, timing and placement. | #880 freezes external V1/V2 descriptor, capability and hook replacement through one typed SFX-play port. | **Migrated.** It depends on #876 only for retained generic identity; it does not bundle `Sfx.Stop`, `Audio.*`, music, formats or target policy. |
| `Sfx.Stop` and single-replaceable lifetime | Plugin descriptor plus bounded audio port. | PRODUCT policy; target restores music/physical audio. | Frozen replacement and typed audio-port proof are integrated. | **Retain as migrated**, no lot. |
| `Music.Asset` / `Music.Play` | Plugin resource descriptor/interpretation and bounded music port. `Music.Stop` remains target intrinsic. | PRODUCT owns portable envelope/start; GB/NES own formats, bank/APU policy and stop behavior. | Frozen proof integrated for Asset/Play. | **Retain as migrated**; `Music.Stop` is a separate target-owned candidate, not an audio-sibling bundle. |
| `Audio.Init`, `Audio.Update`, `Video.Init`, `Video.WaitVBlank`, `Video.Present` | Target catalog operations dispatch to target runtime. | Initialization, VBlank/NMI, present cadence and APU servicing are physical GB/NES scheduling. | No portable semantic delta or bounded port identified. | **Retain target-owned.** No extraction lot. |
| `Camera.Init`, `SetPosition`, `Apply` | Built-in camera-state collection and target lowerers. | Map streaming, scroll registers, commit timing and camera state are target physical policy; dimensions and stream behavior differ. | #816 explicitly deferred this state/commit boundary; no V1/V2 portable delta. | **Retain target-owned** until a distinct portable semantic is demonstrated. |
| `Camera.AabbTiles`, `AabbHitTop`, `ScreenAabbTiles`, `ScreenAabbHitTop`, `VerticalScrollMax` | PRODUCT descriptors/hooks; host binds default world and validates; target ports lower. | PRODUCT query contract; GB/NES keep projection, collision, geometry and emission. | Frozen replacement, result shape and camera-limit ports integrated; #873 merged as PR #874. | **Retain as migrated**, no lot. |
| `World.Load` and activation (`BeginActivate`, `AdvanceActivation`, `IsActive`) | Plugin descriptor/policy with host collection and target activation. | PRODUCT declaration/finite transition policy; materialization, storage and scheduling remain target-owned. | Frozen/product proof integrated. | **Retain as migrated**, no lot. |
| `World.Column`, `Flags`, `Map`, `TileFlagsAt` | Setup/query intrinsics and world models still feed target lowering. | Columns/flags/map encoding, active-world storage and GB-only direct flag access are target capability/policy; NES intentionally lacks direct query support. | No independent portable semantic and no common capability. | **Retain target-owned.** No lot; do not create a universal world API. |
| `Sprite.Asset`, `Width`, `Draw`, `DrawTransformed` | Plugin resource/operations and sprite ports. | PRODUCT logical contract; targets own conversion, OAM, palette, size and physical writes. | Frozen proof integrated. | **Retain as migrated**, no lot. |
| `Animation.Clip`, `Animation.Frame`, `BackgroundAnimation.SetEnabled` | Plugin descriptor/ports. | PRODUCT clip/control semantics; targets own lookup, scheduling and animation state. | Frozen and typed-port proof integrated. | **Retain as migrated**, no lot. |
| `Palette.Background`, `Palette.Sprite`, `Palette.Set`, `Tilemap.Set`, `Tilemap.Fill` | Plugin resource descriptors and target ports. | PRODUCT declarative meaning; targets retain encoding, capabilities and writes. | Integrated qualification/production proof. | **Retain as migrated**, no lot. |
| GB-only `ObjectPalette.Set`, `Hud.SetTile` | Target resource/setup paths. | Both name target-specific hardware/state with no independently variable portable meaning. | No portable port or frozen delta. | **Retain target-owned**, no lot. |
| `Actors.Pool`, `Enemies.*` | PRODUCT generates behavior/lifecycle source, owns `Enemies.Def` defaults/domain validation and private fixed Actor fields. The host validates scalar layout and explicit semantic role/reset/publication contracts without prescribing a complete schema. | PRODUCT owns portable meaning and full slot initialization. Generic host code owns syntax, canonical resource/spawn facts and composition/proof; GB/NES retain storage placement, metasprite budgets, OAM, banking and safety. | #889 externalized actor-pool transformation; #894 externalized definition policy. #896 adds frozen custom/Tiled private-state evolution and reuse fixtures against unchanged compiler artifacts. | **PRODUCT interpretation with bounded host publication and source proof.** #896 integration provenance: PR #902, `8721967f183d53f4b61b9f8684a1280a04601f70`; final qualification is recorded in #891. |
| `Effects.Pool`, `Def`, request/lifecycle calls | The host captures nullable authored capacity/requests; PRODUCT resolves V1 defaults 8/8, validates the portable domain and generates fixed pool/lifecycle source. | PRODUCT owns limits and behavior. The host binds identities and seals finite returned dimensions against generated arrays, then forwards resolved request capacity to Projectiles. Targets own storage, sprite geometry and safe physical writes. | #903: frozen capacity-omitted, requests-omitted and explicit 8/8 consumers observe accepted requests, live effects, expiry and reuse through productive V1/V2/V1 on GB/NES; descriptor absence rejects without fallback. | **PRODUCT interpretation with bounded host storage proof.** Final validation/integration verdict: #891. |
| `Projectiles.Pool`, `Def`, request/lifecycle calls | The host preserves the four authored Pool numeric options and Def behavior/tileCollision/bounceSpeedY as nullable facts. PRODUCT resolves their defaults, validates portable policy and generates lifecycle source. | PRODUCT owns pool limits, offscreen retention and definition interpretation. The host retains syntax, folded-value capture, resource/effects binding, generated behavior identity sealing and insertion. Targets retain storage, metasprite/capacity checks, ABI, OAM/DMA, banking and safety. | #895 proves omitted-margin evolution; #904 proves omitted Def movement versus explicit Linear under productive V1/V2/V1, plus domain/absence negatives and focused collision/bounce interpretation guards. | **PRODUCT interpretation; no host default injection.** Final validation/integration verdict: #891. |
| `Actors.SpawnLayer`, `SpawnWindow` | Tiled object-layer activation consumes PRODUCT storage role bindings and publication helpers. | Host/compiler-model owns TMX/TMJ ingestion, canonical spawn facts and window/rearm traversal. PRODUCT owns complete slot initialization and optional field-value lookup tables; targets own ROM placement. | #896 removes private-field writes from host activation while preserving the existing Tiled I/O and physical ownership boundary. | **Retain host/target-owned activation with bounded PRODUCT publication.** No separate extraction lot. |
| Source package aliases, legacy annotations, built-in registries/models/bridges | Host source composition, compatibility projections and target catalog entries. | Host owns generic loading/binding/proof; target-owned entries remain by design (16 target-owned operations for physical hardware cadence, camera state, audio/video lifecycle, physical sprite/music primitives, and world activation). | The audit report preserves historical findings and corrective evidence; descriptor registration alone does not prove complete semantic ownership. | **Retain generic host/target roles.** The exact-revision validation and integrated-master verdict are recorded in #891. |

## Dependencies and homogeneous lots

The #903 correction preserves both `Effects.Pool` authored limits
until PRODUCT resolves defaults and validates their domain. The host validates
finite returned storage facts against generated arrays and forwards resolved
request capacity for projectile/effect interaction. Three versioned frozen
consumers isolate capacity omission, requests omission, and explicit 8/8;
each remains unchanged across successful external V1/V2/V1 execution on GB/NES.
The #904 correction handles the separate `Projectiles.Def` residual:
all three defaulted policy fields retain authored presence; PRODUCT resolves
and validates them, and the host seals generated behavior identities without
inventing a default. Frozen omitted/explicit consumers observe existing
Linear/GravityArc movement under productive V1/V2/V1, with separate external
domain-rule and descriptor-absence negatives. Final independent review,
exact-commit validation and integrated-master qualification are recorded in
#891; this implementation
inventory does not substitute for that verdict.

The implementation also incorporates #891's reviewed Actor pipeline guard
and strengthens the older HP/Projectile fixtures with traced canaries and full
boot-to-final video/OAM/reset/bank-coherence checks. The
[audit report](Portable2DResidualAudit891.md) preserves the original matrix and
provider evidence under an explicitly historical heading. Current review,
combined exact-commit validation, exact integration and actual CI reporting
remain separate gates. The user authorized the local full gate as equivalent
validation when GitHub Actions is non-green; provider failures are not labeled
as successful test execution.

1. **Completed qualification:** #876 disqualifies `Sfx.Asset`: a shared path
   factory has no portable envelope beyond the generic resource identity, so
   there is no PRODUCT descriptor or GB/NES asset port to extract.
2. **Completed migration:** #879
   established `Sfx.Play` as one zero-runtime `AssetRef` operation with a typed
   target port and graduated #880,
   which is integrated via PR #882.
3. **Completed migration:** #886
   split core Actor pool/definitions from Tiled spawning. #889
   externalizes the core Actor pool transformation to Portable2DPlugin via
   `SdkPluginActorPoolTransformationDescriptor`, backed by frozen external V1/V2
   proof and Game Boy/NES baseline acceptance fixtures. Tiled spawning is retained
   as host/compiler-model activation.
4. **Final qualification record:** #891 records the exact corrective commit, independent review, serial full gate, actual CI execution and pinned integrated-master audit. Earlier integration provenance is #894/PR #900 (`bdb7315700ae5208f8fcd016a03727fbd450d3d3`), #895/PR #901 (`4f64f448f2798bf5e7e0c8d1fbbecba95b4a185e`) and #896/PR #902 (`8721967f183d53f4b61b9f8684a1280a04601f70`).
   Architecture tests verify that every entry in `TargetIntrinsicOperation` has an
   explicit, documented census role, base target catalogs resolve zero high-level
   Portable2D plugin operations, compiler assemblies have 0 production dependencies
   on Portable2D, and the final audit must recheck external ownership with no built-in
   fallbacks after the corrective slices integrate.

The frozen-consumer boilerplate varies across value, resource and
transformation ports.  This census identifies fewer than three *future*,
same-shaped cuts, so it does **not** justify a generic harness prerequisite.
Create one only when three forthcoming cuts demonstrably repeat the same
author/consumer fixture and proof mechanics.

## Evidence boundary

The matrix is grounded in the public source package, the Portable2D plugin
descriptor, the target intrinsic registries, and the existing camera/world
qualification.  It does not change source, ABI, target runtime, capabilities,
or generated ROMs.  Future lots must prove the selected contract against
frozen compiler artifacts and must keep negative controls; no broad full-suite
run is part of this planning census.
