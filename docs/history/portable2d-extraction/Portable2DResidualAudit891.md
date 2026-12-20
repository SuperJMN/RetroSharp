# Portable2D final residual audit — #891

## Corrective implementation and evidence

The corrective implementation was developed on `agent/903-904-product-defaults` from
`8721967f183d53f4b61b9f8684a1280a04601f70`. It incorporates the independently
reviewed six-line Actor pipeline guard and three regression cases from the
separate local #891 audit, plus the #903/#904 ownership corrections. The source
#891 worktree was preserved. The exact-commit full gate, final integration and
pinned-master audit verdict are recorded in #891.
This implementation summary does not claim successful CI or administrative closure.

| Base finding | Local correction and executable evidence |
| --- | --- |
| F1 Effects Pool omission collapsed | Nullable authored capacity/requests reach PRODUCT; finite resolved dimensions are sealed against generated arrays and forwarded to Projectiles. Three frozen consumers isolate capacity omission, requests omission and explicit 8/8. Successful V1/V2/V1 on GB/NES observes queued/live/expired/reused effects. |
| F2 Projectile Def omission collapsed | Nullable behavior/tileCollision/bounceSpeedY reach PRODUCT. Frozen omitted/explicit consumers observe Linear versus existing GravityArc movement, restored V1 baseline, changed-domain and descriptor-absence negatives; focused tests cover the remaining properties' generated operations. |
| F3 Actor pipeline callee bypass | `VisitPipelineStep` rejects pipelines in replacement helpers, auxiliary helpers and constants. The three previously reviewed regression cases are incorporated without changing PRODUCT policy. |
| Older HP/Projectile observation gaps | Versioned fixtures now place dedicated canaries around pool storage. Both targets trace their writes before boot and assert unchanged values, complete VRAM/PPU/OAM histories and zero unexpected resets after a fixed final horizon. GB enforces bank coherence; NES Projectile observes one absolute 160-frame interval instead of checking safety before a later interval. |

#903/#904 focused evidence on the pre-guard candidate: GB combined 63/63,
NES Effects 4/4 and Projectile Def 5/5. After incorporating the Actor guard and
older-fixture safety correction, focused GB validation passed 70/70 (30.07s)
and focused NES validation passed 6/6 (9.81s), including both strengthened
external HP/margin fixtures and relevant baselines. Logs are
`/tmp/epic767-gb-focused.log` and `/tmp/epic767-nes-focused.log`. The combined
serial full gate is a distinct required criterion whose exact revision and
result are recorded in #891; historical 3,023 results below do not qualify
the corrective implementation.

The exact-revision CI facts below remain historical provider evidence. The
user explicitly authorized proceeding when GitHub Actions is non-green, using
the local exact-commit full solution gate as equivalent validation. Actual
provider execution must still be reported accurately; no billing or protection
change is implied. Independent delta review, that stable combined full gate,
exact integration and a pinned integrated-master audit are required criteria;
their final results and any administrative verdict are recorded in #891.
Descriptor registration assertions are named as entry-point checks; they do
not establish complete semantic ownership or establish those criteria by themselves.

## Historical checkpoint: 2026-09-13 audit of base 8721967

Everything below records the original base audit and its separate local guard
candidate. References to residuals, missing observations, unmerged local code
and next work describe that historical checkpoint, not the current local
corrections above. Original reproduction, review, test and CI evidence is
preserved without presenting it as a gate on the newer candidate.

## Verdict and exact scope

**Not technically satisfied. #891 and #767 Gates 3/7 remain open.** The independent audit of integrated master `8721967f183d53f4b61b9f8684a1280a04601f70` on 2026-09-13 found two additional required residuals: #903 (Effects.Pool defaults) and #904 (Projectiles.Def defaults). Both are native children of #767 and blockers of #891. No production redesign of either residual is part of this audit.

The local audit candidate branches from that SHA as `agent/891-final-audit`. Its only production change rejects pipeline calls in the bounded Actor generated-source guard. Three regression cases cover replacement helpers, auxiliary helpers and constants. This local correction and the documentation are not yet integrated; base findings and local fixes must remain distinct.

## Corrective provenance

| Slice | Integrated PR / commit | Reviewed PR head / recorded review |
| --- | --- | --- |
| #894 Enemies.Def | #900, `bdb7315700ae5208f8fcd016a03727fbd450d3d3` | `5e37c2c2bd2ebdc51878a7d7420beca15c1d72c3`; PR and issue record independent review with no unresolved findings, local 2,973 passed. |
| #895 Projectile Pool | #901, `4f64f448f2798bf5e7e0c8d1fbbecba95b4a185e` | `0318b1a2efe73ec3dd6bcffb79d4fc73cbbafa35`; PR records independent review and serial solution gate, without a numeric result in its body. |
| #896 Actor storage | #902, `8721967f183d53f4b61b9f8684a1280a04601f70` | `50a596babfe521c85f60a5a0e8a84f7ab1265a1b`; independent principal and bounded delta reviews, local 3,020 passed. |

All three commits are ancestors of the audited master. Review provenance above is recorded agent evidence, not a formal GitHub review approval. This audit uses a new independent reviewer and current execution, rather than treating those historical reports or closed checkboxes as new acceptance.

## Per-gate evidence

| #891 requirement | Current verdict / evidence |
| --- | --- |
| Integrated corrective code and independent reviews | Integration verified at exact SHAs above; new audit confirms each named successful semantic correction. Preserve the narrower physical-evidence limits below. |
| Successful frozen HP, margin and private Actor storage | Reproduced four cases per target: HP omitted/explicit; margin omitted/explicit with retention consequence; custom storage; Tiled storage. Eight passed, zero failed/skipped. |
| Independent productive SDK and unchanged consumer | Reviewer inspected exported-contract-only author compilation, compiler/CLI/contract hash inventory, PE references, explicit paths/no defaults, source provenance and variant-only replacement; executable frozen tests passed. |
| Original defects and missing/fallback guards | Successful HP/Pool/private-storage variants detect original default/layout regressions. Existing missing-descriptor, source, reference and catalog negatives retained. New residual-default probes confirm #903/#904; they are archived diagnostics, not passing desired-behavior tests. |
| Complete family ownership | **Failed** by #903/#904. Detailed matrix below. |
| Actor generated-source guard | Base pipeline callees bypassed validation. Auxiliary negative failed with `Assert.Throws: No exception`. Local six-line guard fix and three regression cases independently reviewed with no findings; integration pending. |
| Active docs reconciled | Local census, SDK, plugin-boundary and architecture changes distinguish generation from default ownership and integrated provenance from open audit. |
| Stable serial solution gate and physical evidence | Final run recorded below; blanket zero-corruption/OAM certification is not established by every older fixture. See specific limits. |
| Authoritative CI | **Unresolved**: exact master Azure success is packaging only; PR Actions ran zero steps. No equivalent CI substitution is assumed. |
| Complete evidence / no required residual / administrative closure | **Unresolved**: #903/#904, physical-evidence gaps and CI remain explicit; local changes are unmerged. No recommendation to close the epic. |

## Executable observations

The two [default-collapse probes](Portable2DResidualAudit891Reproducer.md) ran through the real frontend and reached the exact callback sentinels. Both equality assertions passed: omitted and explicit Effects 8/8 produce identical PRODUCT input, as do Projectile Def Linear/None/0. Passing demonstrates the counterexamples. Temporary probes were removed from the test suite after archiving the exact reproducer.

Before the guard fix, the auxiliary helper `inline u8 auxiliary() => 0 |> __rs_target_peek();` passed Actor validation; the intended rejection test failed. `GeneratedSourceGuard.VisitPipelineStep` now rejects pipeline calls in every traversed helper and constant expression. This finite authoring contract does not promise pipeline support. The change is architectural validation of trusted PRODUCT output, not a security sandbox. No parser/target objects, universal callback or target policy was added to the authoring contract.

Focused commands (fresh worktree restore allowed):

```sh
dotnet test src/RetroSharp.GameBoy.Tests/RetroSharp.GameBoy.Tests.csproj -m:1 --filter 'FullyQualifiedName~Frozen_compiler_only_consumer_uses_the_external_projectile_pool_product|FullyQualifiedName~Frozen_compiler_only_consumer_uses_the_external_actor_pool_product|FullyQualifiedName~Frozen_actor_storage_evolves_and_reinitializes_without_consumer_changes'
dotnet test src/RetroSharp.NES.Tests/RetroSharp.NES.Tests.csproj -m:1 --filter 'FullyQualifiedName~Frozen_compiler_only_consumer_uses_the_external_projectile_pool_product|FullyQualifiedName~Frozen_compiler_only_consumer_uses_the_external_actor_pool_product|FullyQualifiedName~Frozen_actor_storage_evolves_and_reinitializes_without_consumer_changes'
dotnet test src/RetroSharp.GameBoy.Tests/RetroSharp.GameBoy.Tests.csproj -m:1 --no-restore --filter 'FullyQualifiedName~Issue891_audit|FullyQualifiedName~Actor_product_|FullyQualifiedName~Actor_pool_'
```

Results: GB frozen 4 passed; NES frozen 4 passed. Initial combined probe run: 15 passed / 1 failed (the intended pipeline rejection, proving the gap). After correction, the focused guard selection passed 69 / failed 0 / skipped 0, including the two temporary diagnostic probes. The final suite excludes those probes. TRX and logs are recorded locally under `/tmp/issue891-tests` and `/tmp/issue891-*.log`.

### Safety and evidence limits

Actor storage fixtures assert private-state initialization/reuse, K−1/K observations, canaries, zero unexpected resets, observed video/OAM safety and upper-bound CPU budgets. The manual pool uses permitted Draw operations; Tiled uses Update, preserving the existing manual Update exclusion. Older HP/Projectile fixtures establish successful semantic deltas but have no dedicated corruption canaries; their GB assertions do not establish complete OAM timing safety. NES Projectile safety/reset assertions precede the final retention interval and do not recheck it. A final solution pass does not fill those observation gaps. They must be addressed before asserting the blanket physical criterion of #891; no new hardware defect or physical playtest is claimed.

### Final local validation

The single stable serial run completed with exit 0: **3,023 passed, 0 failed,
0 skipped across 11 projects**. Both C# hashes below remained unchanged after
the gate. This validates the local guard correction; known ownership and
physical-observation gaps remain unresolved.

```sh
dotnet test RetroSharp.sln -m:1 --logger 'trx;LogFilePrefix=issue891-final' --results-directory /tmp/issue891-fullgate
```

Audited base is pinned above. The exact tested C# candidate is identified by SHA-256:

- `SdkPluginActorPoolSourceAdapter.cs`: `9c776a357035b9403a1032e6be7ebd76aec6ecdd5928235fd582e9382cd94aeb`.
- `ActorPoolProductSourceTests.cs`: `db9aaad0ba1c9dcb088dea002941a6de80872910c3b52e9aea86080e3e7f763c`.

Touched-file whitespace verification passed; tracked sample/Runner/ROM/ABI inputs did not change. CodeGraph is refreshed after the source correction. No claim that an uncommitted diff has a new commit SHA is made.

## Actual CI execution

The Azure pipeline on master restored workloads, packed a Release build and
published to NuGet. It restored the test projects without running them.

On the pull request, all 17 GitHub Actions jobs failed before any steps ran.
The Azure checkout failed because the merge reference was already gone.
Neither run executed tests.

## Independent review and next gate

Independent reviews covered the semantics, the Actor guard, CI coverage and
the causes of the failed builds.

The guard correction has no independent findings remaining. Finish/integrate #903/#904 and strengthen the listed focused safety evidence, then re-audit current master and satisfy the exact-revision CI requirement. This audit does not authorize or recommend closing #767. Its administrative status remains open.

## Family-by-family evidence matrix

`P` = independently supplied Portable2D PRODUCT; `H` = generic host/compiler proof; `T` = target physical policy. “No counterexample found” is limited to this bounded audit, not a descriptor-count completeness claim. All symbols below refer to audited SHA. Shared source composition is `TargetFrontendPreparation.Prepare` → `SdkLibrarySource.Merge` → explicit registry/resources → generic authored preparation → Actor source transformation → generated-language finalization. This ordering has no compiler callback in the authoring contract.

| Family | Source composition | Defaults/domain validation | Resource interpretation / transformation | Retained H mechanics | Retained T physical policy | Concrete evidence and verdict |
| --- | --- | --- | --- | --- | --- | --- |
| Input Poll / IsDown / WasPressed / WasReleased / HoldTicks | P source package in `Portable2DPlugin.cs` defines facades and operation metadata; H merges explicit package. | P `ValidateInputPoll`, `ValidateInputButton`; ordinal 0..7. P Poll effect closes frame-budget regions; no resource defaults apply. | P `LowerInputPoll`, `LowerInputIsDown`, `LowerInputWasPressed`, `LowerInputWasReleased`, `LowerInputHoldTicks` select finite Input port operations. Resource interpretation inapplicable: no resource declaration. | Fold constants, resolve descriptor/capabilities, classify return shape and effects, retain canonical typed slots. | `GameBoySdkPluginTargetPorts.Input`, `NesSdkPluginTargetPorts.Input` bind target `EmitInput*`; physical JOYP/controller reads, history/tick state and instruction emission stay T. | `Portable2DInputPollPluginArchitectureTests.External_portable_descriptor_declares_the_budget_effect_and_uses_the_bounded_port`, `Input_poll_effect_causally_closes_the_collector_frame_budget`; target `Isolated_published_compiler_boots_language_and_consumes_two_external_sdk_variants_on_*` exercises Input remapping. No new counterexample found. |
| Sprite Asset / Width / Draw / DrawTransformed | P facades/defaulted overloads `Portable2DPlugin.cs`, P resource forms and operation descriptors. | P `BindSpriteAsset` owns paired dimensions, palettes default2/range, logical rectangle; `ValidateSpriteAsset`, `ValidateSpriteWidth/Draw`; draw palette fallback in P `LowerSpriteDraw`. | P `InterpretSpriteAsset` interprets PNG/JSON logical geometry and platform metadata; P Draw/Width hooks select bounded `Sprite.EmitDraw`/`QueryWidth`. | `SdkResourceBinder.BindPluginSpriteAsset` maps present factory operands to constants and seals handle identity; resolves paths and canonical resource references. | `GameBoyRomCompiler.ApplyPluginSpriteAsset`, NES counterpart643 call P interpretation, decode physical sprites and compare geometry; OAM/CHR encoding, tile allocation, working-set and palette constraints stay T. | `Portable2DSpriteAssetPluginArchitectureTests.Sprite_target_port_exposes_only_draw_and_width_without_target_or_emitter_access`; frozen SpriteAsset validator and baseline resource/physical tests. Logical geometry consistency check is physical agreement, not permission for host default injection. No new counterexample found. |
| Animation Clip / Frame / BackgroundAnimation.SetEnabled | P Clip resource descriptor/forms, Frame operation and background-control operation; source package composition by H. | P `BindAnimationClip` owns first-frame and duration ranges/count/total; Frame and control shape validators1331/1347. | P clip descriptor stores first frame/duration sequence; `LowerAnimationFrame` and `LowerBackgroundAnimationControl` use typed ports. No external file interpretation for Clip. | `SdkResourceBinder.BindPluginAnimationClip` folds supplied variadic constants and seals resource handle; no tick defaults are injected there. | `GameBoyStaticSetupMaterializer.ApplyPluginAnimationClip`, NES411 enforce byte materialization; target lookup/tick state, background scheduling and hardware writes. | `Portable2DAnimationClipPluginArchitectureTests`; target frozen fixture exercises clip/frame validator replacement; `FrozenSdkConsumerBackgroundAnimationAcceptanceTests` covers background control/capability absence. No new counterexample found. |
| Palette.Background / Sprite / Set and Tilemap.Set / Fill | P resource descriptors and source factory metadata; legacy statements normalized by H. | P `BindPalette` owns four tones 0..3/nonnegative slot; `BindRawPalette` owns two-value shape; `BindTilemapSetup` owns Set/Fill arity and mapping. No omitted options in these descriptor forms. | P maps typed/legacy declarative values to palette/tilemap descriptors; no standalone file resource interpretation applies. | `SdkResourceBinder.BindPluginPalette` folds operands and seals handle/kind; static setup collects and forwards descriptors. | GB/NES `StaticSetupMaterializer` typed ports, palette encoding, target slot/range limits, VRAM/PPU placement and safe writes. GB-only ObjectPalette.Set / Hud.SetTile remain capability-specific and outside migrated portable palette contracts. | GB/NES `Frozen_product_raw_palette_descriptor_controls_only_external_portable_validation_on_*`, `Frozen_product_palette_declaration_descriptor_controls_only_external_portable_validation_on_*`, `Frozen_product_tilemap_descriptor_replaces_setup_facts_and_boots_safely_on_*`. Tilemap V1/V2 includes successful changed setup facts. No new counterexample found. |
| World.Load / finite activation policy | P World resource descriptor/form and `WorldActivationPolicies` entry at `Portable2DPlugin.cs`; source aliases still compose through H. | P `BindWorldAsset` validates declared path; P `CommitPendingToActive` chooses finite transition outcome. No independent load defaults. | H canonical World identity/path; P validates declaration and owns pending→active policy; map/Tiled materialization is retained H/T. World file formats are not silently attributed to P. | `SdkResourceBinder.BindPluginWorldAsset` seals identity/path; generic lifetime analyzer consumes adapted finite policy; world catalog, canonical activation-resource binding and proof. | World materialization/storage IDs, map streaming, RAM state, activation scheduling/commit and bank placement remain T. World.Column/Flags/Map/direct TileFlagsAt, camera state/commit remain existing target capability policy. | `Portable2DWorldAssetPluginArchitectureTests`, `Portable2DWorldActivationPolicyArchitectureTests`; `Frozen_compiler_only_consumer_rejects_the_v2_world_activation_policy_on_*` uses the explicit alternative PreserveActiveAndClearPending, causing a lifetime failure. It proves changed policy consumption, not successful runtime V2 World evolution. No new counterexample found in required finite cut. |
| Music.Asset / Play | P music resource descriptor/forms and operation/hook; H typed/legacy composition. | P `InterpretMusicAsset` validates portable envelope format and platform entries; `ValidateMusicPlay` checks one asset reference. One-path declaration has no independent default. | P distinguishes direct traces vs `retrosharp.music.v1` envelope and supplies interpretation; P `LowerMusicPlay` chooses bounded music port. | `BindPluginMusicAsset` resolves path and seals canonical identity before interpretation; requirement lifetime uses canonical music identity. | GB/NES MusicAssets and typed materializers decode supported target streams, APU/banks/timing; Music.Stop, Audio.Init/Update are retained target physical operations. | `Portable2DMusicAssetPluginArchitectureTests.Music_play_is_a_product_descriptor_with_one_canonical_asset_and_a_bounded_music_port`, `Legacy_music_setup_rejects_conflicting_product_identity_before_target_materialization`; frozen music validator/descriptor/capability/hook removal controls in `FrozenSdkConsumerFixture`. No new counterexample found. |
| SFX single-replaceable lifetime / Stop / Play / retained Asset | P lifetime policy at `Portable2DPlugin.cs`, SfxPlay/Stop operation descriptors and hooks. Sfx.Asset remains source typed one-path factory over H canonical declaration. | P chooses active obligation opener, sound binding and Stop closer; `ValidateSfxStop/Play` own call shapes. Generic path identity is not an independent P envelope. | P LowerStop and LowerPlay select bounded stop/play ports. SFX formats, materialization and channel state are intentionally not migrated as siblings. | Canonical `sfx_asset` binding; generic single-replaceable obligation proof and asset operand identity. | `GameBoyRuntimeCompiler.EmitPluginSfxPlay`, `NesRuntimeCompiler.EmitPluginSfxPlay`; APU formats, restart/arbitration/restoration, banking and scheduler remain T. | `Portable2DSfxLifetimePolicyArchitectureTests`, `Portable2DSfxPlayPluginArchitectureTests`; frozen Sfx policy closer removal, Stop removal and Play descriptor/capability/hook removal; existing target SFX physical regression evidence. No new counterexample found; does not reopen #876 format decision. |
| Camera AabbTiles / AabbHitTop / ScreenAabbTiles / ScreenAabbHitTop / VerticalScrollMax | P descriptors and source aliases, including explicit limit facade `Portable2DPlugin.cs`; H source merge. | P `ValidateCamera*` at1249-1281 sets ordered runtime/constant flags contracts; operation result shape is P metadata (byte vs complete word). | P `LowerCamera*` at1295-1329 dispatch typed AABB/limit port. No resource interpretation beyond canonical default-world binding. | Generic world binding, capability proof, folded flags/runtime slots and descriptor return-shape validation. | Target collision/projection, world geometry, available scroll extent, register emission and physical limit implementation. Camera.Init/SetPosition/Apply remain physical state/commit policy. | `Portable2DCamera*PluginArchitectureTests`; frozen AABB validators, ScreenAabbHitTop successful descriptor V1/V2 shape, VerticalScrollMax validator/capability/result-shape/legacy fallback/absent product controls. No new counterexample found. |
| Effects Pool / Def / lifecycle | H recognizes finite directives and records canonical calls; P `TransformEffectPool`, `BuildEffectPoolSource` produce full fixed pool source. | **F1: H injects capacity8/requests8 and zero-domain rejection before P.** P validates already-resolved immutable data and lifecycle shape. Def sprite/lifetime capture is explicit (no optional default there). | P generates constants, fixed request/pool storage and Request/Process/Update/Draw behavior. Resources bind canonically to sprite. | Syntax/callsite order, typed runtime expression substitution, canonical handles, source parse/name/storage/replacement sealing. **Default choice is not justified H mechanics.** | Generic target fixed-array storage/codegen, sprite geometry/budget, OAM/VRAM/PPU scheduling. | `EffectPoolProductSourceTests` (partial `GameBoyRomCompilerTests`) proves no fallback, replacement order, typed slots, source guards and collisions. Frozen `EffectPoolValidatorMarker` throws from the entire transform; it proves invocation only and cannot prove absent-vs-explicit default evolution. **Required ownership blocked.** |
| Projectiles Pool / Def / lifecycle | H collects calls; P `TransformProjectilePool`, `BuildProjectilePoolSource` emits fixed pools/requests/collisions/update/draw. | Pool options are nullable in H and defaulted/validated by P (`DefaultProjectile*`, lines432-448). **F2: Def behavior/TileCollision/bounceSpeedY still defaulted in H.** P owns allowed combinations/Bounce rule. | P emits fixed lifecycle logic and margin retention, uses explicit effects/Actor integration storage facts. | Syntax, folded authored Pool values, resource identities and effect binding, source sealing and insertion; Actor role projection after projectile expansion. Def default collapse is not generic binding. | GB/NES fixed storage, instruction generation, geometry/capacity/OAM/banking/scheduling; physical viewport feeds P as capability facts. | `ActorFrameworkProjectilesTests.Projectile_pool_preserves_omitted_and_explicit_options_before_product_interpretation`, `.Projectile_framework_applies_product_default_selection_when_options_are_omitted`; GB/NES `Frozen_compiler_only_consumer_uses_the_external_projectile_pool_product_on_*` successfully observes V2 omitted margin32 vs explicit16. These tests do not cover Def presence. **Pool correction satisfied structurally; family ownership blocked by Def.** |
| Actors Pool / Enemies / custom and Tiled publication | H SDK roles normalize typed/legacy syntax; P `TransformActorPool` and `BuildActorPoolSource` in `Portable2DPlugin.Actors.cs` return source/manifests/private fields/publications. | P defaults HP/speed/cooldown/contact/hitbox (constants12-17), allowed behaviors, defeated-property combinations and lifecycle rules; H passes nullable `SdkPluginEnemyDefinition`. | P fixed Actor storage, complete Place/Tiled initialization, behavior and DefeatedKindNames. H Tiled ingestion produces canonical spawn facts. StorageBindings exports eight semantic byte roles, not exact13-field layout. | `SdkPluginActorPoolSourceAdapter.ValidateStructs/Helpers/ProgramShape/Publications` validate declared scalar storage/manifests and all helpers; `StorageProjectionRewriter` maps Tiled/projectile semantic role access; WorldResetFields controls byte reset manifest. **F3 existed at the audited base; the local fix is described above.** | Generic storage layout/placement, metasprite limits/OAM/capabilities/banks and reset scheduling remain target-owned. | `ActorPoolProductSourceTests` rejects source/name/field/array/helper/publication-table/role/reset-contract defects; private field addition/reordering succeeds. GB/NES frozen HP1→2 and storage V1→V2→V1 custom/Tiled reuse tests are successful semantic proofs, not throwing-only variants. Struct/role contracts are bounded and parser-free. **Corrective semantic evolution demonstrated; base guard omission locally corrected.** |
