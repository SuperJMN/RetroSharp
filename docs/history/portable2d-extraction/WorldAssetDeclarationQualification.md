# WorldAsset declaration qualification

Status: #812 implemented and validated. Baseline: `worldasset-declaration-baseline-v1`.
Approved successor: #812, unblocked by #810.

## Decision

The declaration slice is **qualified for one bounded production successor**:
move the Portable2D declaration descriptor/binding and portable validation into
the PRODUCT contract, then invoke the existing bounded GB/NES materializers.
There is no missing descriptor or adapter prerequisite. The current
parser-free host carrier is already
`WorldAssetDeclaration(SdkResourceHandle Handle, string DeclaredPath)`, and
`GameBoyStaticSetupMaterializer` / `NesStaticSetupMaterializer` already consume
that carrier before any activation-specific plan is selected.

The successor registers a PRODUCT `WorldAsset` descriptor before parsing so its
factory/type contract participates in the existing resource registry. At
`SdkResourceBinder.Bind`, the host creates the immutable bound instance from
the parsed declaration and canonical `SdkResourceHandle`; portable validation
uses that instance. The existing target invocation stays bounded and receives
only that immutable instance/resolved file input. No product API receives AST,
parser, compiler callback, emitter, target memory, or activation state.

## Current path and separation

One authored declaration has the accepted form:

```csharp
WorldAsset Stage1 = World.Load("relative-map.tmj");
```

`SdkResourceBinder` accepts only registered top-level resource factories,
requires PascalCase and a unique source symbol, binds the `world_load` handle,
and erases the declaration before runtime lowering. Its canonical identity is
the `SdkResourceHandle.Symbol`; `Name` is display-only and cannot be a fallback
lookup. The immutable declaration facts are `(symbol, name, resourceId,
declarationType, packageImportPath, declaredPath)`. `SdkWorldCatalog` rejects
duplicate symbols and any resource id other than `world_load`; a single entry is
the startup world. `Resolve` and operation collection use the typed handle, not
a path or string world id.

The catalog is separate from activation: `SdkWorldActivationProgram` contains
the catalog plus collected `BeginActivate`, `AdvanceActivation`, and internal
`IsActive` operations. It sets `RequiresTargetAdapter` only when there are more
than one declared worlds or any such operation. The one-world fixture has an
empty operation list and `false`; the two-world lifecycle test has no startup
world and records only the explicit lifecycle. Thus declaration consumption is
observable without activation, even though today each target owns both later
materialization paths.

Preparation order is fixed: descriptor registration; parse/import validation;
authored language preparation; bind/erase; canonical guard; world catalog; Actor analysis/lower;
facade lowering; generated-program finalization; canonical guard; requirement
analysis; static setup; activation collection. The descriptor is registered
before parsing, while the PRODUCT-bound immutable instance is created at bind;
neither reorders the remaining steps. File facts are not product facts: the
host owns canonical paths and base-directory acquisition; target adapters
receive a resolved immutable map input only after target preflight/collection
succeeds.

Diagnostics remain ordered as follows: source shape/factory/type/name/duplicate
and unknown-handle failures occur in shared binding; catalog `world_load` and
duplicate-symbol failures occur before target materialization; target adapters
then report unsupported/missing/invalid map facts. A missing product or
capability must fail before ROM construction. Unsupported modes remain runtime
paths, strings/ids, non-`WorldAsset` handles, duplicate identities, multiple
worlds or activation without a target adapter, and all target map/placement/
residency/ABI policies.

## Target ownership and baseline

The PRODUCT successor owns the registered declaration descriptor, the bound
immutable declaration facts, and portable validation. The host retains parsing,
imports, symbol/path canonicalization, diagnostic phase and preparation order.
`SdkWorldCatalog` construction and its one-world `StartupWorld` rule remain
host-owned because they define activation selection, not declaration meaning.
Game Boy/NES retain map conversion, working sets, placement/banks,
active/pending state, activation scheduling, runtime ABI/emission and video
safety. The successor replaces only the central `WorldAssetDeclaration`
factory/binding/portable-validation ownership; it invokes, rather than removes,
the existing `ApplyTypedWorldAsset` / `ApplyWorldLoad` target materializers and
leaves all activation plans intact.

`validation/fixtures/worldasset-declaration-baseline-v1/src/main.rcs` is the
same explicit Portable2D source for both targets: one `Stage1` declaration,
no activation operation, then VBlank frames. Focused GB evidence reaches frame
3 with the imported map's first non-empty background pattern byte, `12`, at
VRAM `$8010`, zero resets, applied LCD-off/VBlank-only VRAM writes, no unsafe
OAM writes, and total execution at most 400,000 cycles. Focused NES evidence
reaches frame 3 with its corresponding authored background pattern byte, `255`,
at PPU VRAM `$1010`, one power-on reset, zero unsafe PPU/OAM writes and no new
resets over the full video observer, at most 300,000 cycles. These are
conservative complete startup-and-three-frame bounds; they do not claim an
activation cost or generated-byte identity.

## Frozen external-product experiment

Freeze a compiler-only host against PRODUCT SDK V1 that owns the descriptor,
binding and portable validation. Rebuild only the product as V2, varying one
portable declaration validation/observable descriptor fact while keeping source,
compiler hashes, existing target adapters, map input and command lines fixed. Use
explicit `--no-default-libraries`, `--lib-path`, and `--sdk-plugin-path`; prove
the productive assembly provenance with PE metadata rather than loading it.
The observable delta is a declaration success/failure or deterministic
pre-ROM diagnostic, not a changed ROM byte. Re-run this fixture's same-source
GB/NES causal map, safety and cost baseline for the accepted V2 case. The V2
negative control rejects the same `Rejected` declaration before ROM
materialization; the V2 accepted `Stage1` declaration reaches the frozen GB
`$8010 = 12` and NES `$1010 = 255` physical baselines.

## #812 production boundary

`Portable2DPlugin` owns the `World.Load` factory/type/form descriptor and its
parser-free binding validation. The host creates the existing immutable
`WorldAssetDeclaration` from the canonical handle and declared path, checks the
product's immutable result, then retains catalog construction, activation and
requirement work. The historic `world_load` id remains an explicit compatibility
spelling for the retained activation contract; Portable2D replaces its
descriptor whenever the product is composed.

The package manifest no longer publishes `World.Load` as a host resource
factory. Its source facade and activation requirement metadata remain host
inputs. Missing Portable2D therefore fails during typed binding before ROM
materialization, while legacy statement-shaped `World.Load` keeps using the
retained target materializer.
