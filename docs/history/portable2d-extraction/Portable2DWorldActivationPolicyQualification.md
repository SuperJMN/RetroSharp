# Portable2D world-activation policy qualification (#815)

Status: **qualified** for one bounded production extraction. This is a
decision record and a frozen acceptance plan; it changes no activation code.

Authority and baseline: #815, parent #767, and `origin/master`
`09560f234315c863d5e4ec40011daa3ca1d2a143` (2026-09-08), after #812
externalized the `WorldAsset` descriptor and canonical identity. #812 leaves
`SdkWorldCatalog`, `SdkWorldActivationProgram`, activation collection,
requirement-lifetime policy, and both target adapters where they are.

## Decision

Portable2D can own one immutable **two-channel world-activation transition
policy**. The inseparable operation group is `BeginActivate`,
`AdvanceActivation`, and compiler-internal `IsActive`:

1. `BeginActivate(world)` replaces `world.pending` with that canonical world
   identity and does not change `world.active`.
2. The `true` successor of `AdvanceActivation()` clears the known pending
   identity and commits it to `world.active`; its `false` successor preserves
   both channels. An ignored or opaque result joins conservatively.
3. `IsActive(world)` is a predicate-only observation that refines a route; it
   never changes, restores, or completes either channel.

This is the smallest portable semantic: it is finite, target-neutral, and is
already the exact hard-coded policy in `SdkRequirementLifetimeAnalyzer`. It
does not make completion synchronous, provide progress/cancellation, select a
bank, or introduce runtime state.

The competing **operation seam is not selected**. Its current owner,
`SdkWorldActivationOperationCollector`, walks `ProgramSyntax`, contextual
helpers and target intrinsic catalogs after finalization. Extracting it would
either pass parser/callback state to Portable2D or move source-facade lowering,
target capability recognition, operation collection, and the
`SdkWorldActivationProgram` compatibility carrier as one larger migration.
Neither is removable in this cut. Operation spelling and target lowering stay
compatible host/target concerns; the policy supplies their portable meaning.

## Current causal path and retained ownership

| Stage | Frozen fact | Owner after successor |
| --- | --- | --- |
| Declaration and identity | #812 PRODUCT descriptor binds a `WorldAssetDeclaration` to the canonical `SdkResourceHandle`; `Symbol`, never path/name, is identity. | Portable2D descriptor; host keeps binding/path canonicalization. |
| Catalog and startup | `SdkWorldCatalog` accepts only `world_load`, rejects duplicate symbols, and selects startup only for exactly one world. | Host. |
| Authored operations | `World.BeginActivate`, `World.AdvanceActivation`, and internal `world_is_active` resolve through target catalogs; the collector emits `SdkWorldActivationProgram`. | Host parser-aware collection and target catalog/capability validation. |
| Logical graph | Requirement analysis models the two channels, predicate flow, exits, coverage and coexistence. | Generic compiler graph/proof; Portable2D supplies only the finite policy. |
| Target realization | GB performs one synchronous safe-window commit; NES stages bounded uploads and commits in a later NMI. | Targets: data, RAM, banks, VRAM/PPU/OAM, actor reset, ABI, scheduling, emission and safety. |

The successor removes the world-specific branch from
`SdkRequirementLifetimeAnalyzer`: its literal `world.pending`/`world.active`
initialization, Begin/Advance/IsActive transition application, world scope
endpoint selection, coexistence observation/matrix construction, and the
world-specific unknown-flow/coverage projection. The replacement engine must
remain generic and contain no Portable2D ids. It retains graph traversal,
contextual binding, joins, endpoint discovery, conservative rooting, report
ordering, trusted snapshot validation, diagnostics and scope erasure.

`SdkWorldCatalog`, `SdkWorldActivationProgram`, `SdkWorldActivationOperation`,
`SdkWorldActivationOperationCollector`, target intrinsic enums/catalogs and
both adapters remain intact. So do legacy `world_load`, startup compatibility,
catalog construction, Actor contribution, static setup order, map conversion,
placement/banks/VRAM/CHR, target ABI, callbacks and allocation policy.

## Parser-free policy contract and diagnostics

The names are illustrative; the closed information boundary is normative.

```csharp
public sealed record SdkPluginWorldActivationPolicyDescriptor(
    string PolicyId,
    string WorldResourceId,
    string BeginIntrinsicId,
    string AdvanceIntrinsicId,
    string IsActiveIntrinsicId,
    string BeginWorldBindingParameter,
    SdkPluginWorldAdvanceTruePolicy AdvanceTruePolicy);

public enum SdkPluginWorldAdvanceTruePolicy
{
    CommitPendingToActive,
    PreserveActiveAndClearPending,
}
```

Portable2D V1 registers exactly one descriptor. The plugin contract copies and
validates its scalar inputs; CompilerModel adapts it once to an immutable
internal record. The frontend joins it to validated same-package effect
metadata, canonical bound handles, and existing target operation descriptors.
It creates compiler-owned transition facts only after proving: `Begin` is a
`PersistentStart` with one `AssetRef` binding named by the descriptor and
resource id `world_load`; `Advance` returns `Bool` and is the compatible
completion effect; and `IsActive` returns `Bool`, has one compatible asset
binding, and is observation-only. No AST node, graph, mutable state, emitter,
target memory, target service, delegate, callback, or completion boolean is
passed to or returned from the product.

Missing PRODUCT policy, duplicate/blank ids, forged package provenance,
duplicate/conflicting operation roles, wrong resource/binding name, non-bool
advance/query, unsupported target operation, untrusted channel alternatives,
or a forged commit/coverage/coexistence result fail or degrade before target
materialization and ROM construction. Existing source-shape, unknown-handle,
catalog, capability and target-map diagnostics retain their current phase and
precedence. The descriptor cannot certify a target adapter: multiple worlds or
activation operations still require its existing target-native adapter.

## Same-source multi-world baseline

`validation/fixtures/world-activation-cross-target-v1` is the stable public
input: one source file and one checked-in asset set declare two same-shape
worlds, activate Stage1 -> Stage2 -> Stage1, use distinct visual/collision
data, and bind separate actor layers to their canonical world handles.
`CrossTargetWorldActivationBaselineTests` prepares and builds that exact input
for both targets, freezes the ordered Begin/Advance operations, generated
internal active-world guards, target activation plans, and a non-empty,
equal actor-reset contribution. It does not substitute a temporary directory,
rewrite the source, or use the old actor-free GB-only fixture.
The paired physical baseline tests run that same input on `GameBoyTestCpu` and
`NesTestCpu`; after Stage1 publishes retained actor/OAM state, they release the
same authored pause and require the Stage2 actor reset plus OAM clear write to
precede the target's `world.active` RAM publication.

| Required causal observation | Existing focused evidence to retain |
| --- | --- |
| Begin, incomplete/complete advance, and active identity | The cross-target test freezes the authored stream/guards; `GameBoyWorldActivationTests` observes immediate safe-window completion, while `NesWorldActivationTests` observes pending work across bounded frames and final active publication. |
| Visual/collision commit and authored-fresh return | GB Stage1 -> Stage2 -> Stage1 asserts distinct tilemap, flags, camera and animation reset. NES asserts staged nametable/CHR commit and fresh world state. |
| Actor reset and retained OAM order | `CrossTargetWorldActivationPhysicalBaselineTests` (GB) and `CrossTargetWorldActivationBaselineTests` (NES) execute this fixture and prove actor-reset and OAM-clear write cycles precede the Stage2 active-world publication. |
| Safe writes and resets | GB uses `EnforceVblankVramWrites`, checks applied LCD-off/VBlank writes and no reset delta. NES checks observer-safe PPU/OAM writes and no observer reset beyond power-on. |
| Target bounds | GB retains one fixed safe-window quantum and the MBC1 full-map bound of <=150,000 DMG T-cycles (measured 123,724). NES admits <=1 32-byte upload quantum in an NMI, each bounded by the 2,273 CPU-cycle NTSC video-safe window; its actor-OAM preparation is <=8 mainline 32-byte quanta, then the separately modelled final NMI commit is <=2,273 cycles (the largest accepted actor case is measured/modelled 1,800..2,273). |

The baseline is causal rather than ROM-hash based: it checks the named
activation effects while preserving GB synchronous and NES staged asymmetry.
The target support inventory is intentionally finite. GB permits <=255 worlds,
<=256 total background tile ids, <=32 native animated roots, <=96 aggregate
pattern bytes per animation frame, a <=65,535-tile private WorldPack envelope,
vertical-scroll queries only for worlds <=49 hardware rows, and <=31 switchable
MBC1 banks. NES permits <=255 worlds and <=32 native background-animation
definitions only when all worlds fit the 64x30 two-nametable surface with the
same width, height and stream origin and all immutable CHR/fixed-resident
payload fits; packed worlds and runtime CHR banking remain unsupported. These
are adapter facts, not policy capabilities.

## Frozen PRODUCT V1/V2 and anti-forgery proof

Use the compiler-only external-SDK harness. Clear imports/environment; record
compiler-only hashes; use `--no-default-libraries`, explicit `--lib-path` and
`--sdk-plugin-path`; and inspect PE metadata for PRODUCT provenance. Keep CLI,
compiler, source, maps and GB/NES adapters byte-identical.

- V1 uses `CommitPendingToActive` and compiles the baseline on both targets,
  preserving the graph/report facts and all causal/safety/cost observations.
- V2 changes only the external PRODUCT descriptor to the still structurally
  valid finite `PreserveActiveAndClearPending` policy. With unchanged compiler,
  source, maps and adapters, the frozen graph has a causal semantic delta:
  `AdvanceActivation()==true` no longer produces the Stage2 active identity.
  The unchanged V1-only adapters then reject that policy/adapter semantic
  mismatch before ROM materialization. Thus V2 proves that PRODUCT policy is
  actually consumed; it is not an invalid descriptor or a supported runtime
  behavior.
- Negative controls attempt a mismatched `world_load` binding, an `IsActive`
  operation forged as a commit, a `Bool`-incompatible advance, foreign package
  provenance, duplicate roles, and a public snapshot that forges complete
  coverage or `ProvenExclusive`. All must fail validation or become
  conservative before either adapter consumes the snapshot.

## Single production successor

Implement **one Portable2D world-activation transition-policy descriptor**:
add the immutable plugin/CompilerModel descriptor and structural validation;
adapt it once in preparation; move only the finite two-channel transition,
observation and world-specific snapshot projection behind a generic policy
engine; compare snapshots/diagnostics against this baseline; then delete the
listed central analyzer branch. Preserve the host catalog/program/collector and
all target adapters. Do not combine this with WorldAsset declaration, map
conversion, bank/VRAM/CHR work, Actor/Tiled/camera changes, generic state-machine
IR, callbacks, runtime allocation or an operation migration.
