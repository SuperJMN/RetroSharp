# Portable2D Input.IsDown qualification (#778)

Status: qualified for the bounded Bool migration in #779.
This report preserves the pre-migration baseline and decision. Production value
dispatch is now implemented by #779; see [SDK Plugin Boundary](../../SdkPluginBoundary.md)
for the current ownership, compatibility and external-consumer proof.

Authority: #778, #779 and the
#767 roadmap. Baseline:
`ab83d3da9a6597531eb2453a2a753c7b80454cf7` (2026-09-06), with #772 integrated.
Reuse [the Input.Poll qualification](Portable2DFirstSemanticQualification.md) and
`validation/fixtures/portable2d-input-poll-v1`; Poll's budgets are not query budgets.

## Decision and ownership

Qualify exactly `Input.IsDown(Button)`: a compile-time button ordinal produces
a canonical Bool from the current input snapshot. It emits no polling, writes
no input state, and has no frame-budget or scheduling effect.

Portable2D owns its facade, namespaced operation/capability, accepted constant
forms and diagnostics. The SDK frontend owns syntax-to-immutable-operand binding.
GB/NES own ordinal-to-mask mapping, snapshot addresses, instructions, result
registers, widening, storage/planning passes and physical safety.
A plugin must not receive parser syntax, builders, mutable compiler/program
objects, raw bytes or a register/address API.

## Current path, including value consumers and planning

| Stage | Existing owner and behavior |
| --- | --- |
| Import/composition | `TargetFrontendPreparation.Prepare` explicitly combines `SdkLibraryRegistry` with `SdkPluginRegistry`; `SdkLibrarySource.Merge` imports and namespaces the source. `Portable2DPlugin` supplies the Input facade; `sdk/RetroSharp.Portable2D/src/runtime.rcs` still declares `[intrinsic("button_down")] extern bool portable2d_button_down(Button button)`. |
| Facade/constants | `SdkSourcePackageFacadeLowerer` and the language frontend prepare/finalize the source. `Input.IsDown(Button.A)` becomes the namespaced extern call with folded ordinal 0. Public helper arity errors occur in `ParameterSubstitution`; the target lowerer separately enforces extern arity. |
| Validation | `TargetIntrinsicResolver.Resolve` identifies built-in `ButtonDown`. Each target's `ButtonArg` first requires **ConstantSyntax**, then calls `SdkCallReader.ConstValue` and checks 0..7. The catalog currently calls this a runtime operand; the implementation does not support dynamic buttons. |
| GB value emission | `GameBoyRuntimeCompiler.Expressions.TryEmitTargetValueIntrinsic` rejects plugin operations and routes built-in ButtonDown to `GameBoySdkOperationLowerer.FrameInput.EmitButtonDown` / `EmitButtonMaskToBool`. |
| NES value emission | `NesRuntimeCompiler.Calls.TryEmitTargetValueIntrinsic` likewise rejects plugin operations and calls the NES lowerer. `SdkPluginReturnKind.Bool` metadata alone is not executable plugin support. |
| Branch/negation | `EmitExpressionToA` consumes the canonical byte; condition emission tests zero, inverting the branch for `!`. The condition observes the result at the authored expression position. |
| Stored/returned expressions | Bool/u8 store the byte. i16 assignment clears the high byte. Ternaries consume the condition. The focused `QueryA()` helper returns IsDown into a ternary, exercising the existing inline value-helper route rather than an invented runtime plugin call. |
| GB storage planning | `GameBoyRomBuilder.PlanUserVariables` runs `EmitMain`, `EmitSubroutines` and stream validation with a throwaway builder and `isStoragePlanning: true`; actual emission uses the planned storage. Hooks must be repeatable and must not retain cross-pass state. |
| NES emission/planning | Locals are allocated in `NesRuntimeCompiler.Storage`; outlining, branch sizing and linking remain target-owned. A lowering hook must tolerate target recompilation rather than assuming one invocation per authored call. |
| Cost accounting | `Sdk2DOperationCollector` adds no operation or frame boundary for ButtonDown. `SdkCpuWorkReportFactory` retains incomplete/unknown work coverage; it does not supply an IsDown calibration. The query measurements below are separate emitted-ROM witnesses, not a claim of whole-frame WCET. |

The isolated GB Bool emitter clobbers A/F and preserves B/C/D/E/H/L/SP;
the NES emitter clobbers A/P and preserves X/Y/S. This is instruction inspection
of the two `EmitButtonMaskToBool` methods. Complete surrounding expressions may
use more registers. GB word values use HL; NES word values use A/X.
The tests below observe memory/results and physical effects; they do not claim
an independent register-clobber trace.

## Button mapping and accepted forms

| Button | Ordinal | Snapshot mask (GB/NES) | GB row selector / row bit | NES serial position |
| --- | ---: | --- | --- | ---: |
| A | 0 | 0x01 | 0x10 / 0x01 | 1 |
| B | 1 | 0x02 | 0x10 / 0x02 | 2 |
| Select | 2 | 0x04 | 0x10 / 0x04 | 3 |
| Start | 3 | 0x08 | 0x10 / 0x08 | 4 |
| Right | 4 | 0x10 | 0x20 / 0x01 | 8 |
| Left | 5 | 0x20 | 0x20 / 0x02 | 7 |
| Up | 6 | 0x40 | 0x20 / 0x04 | 5 |
| Down | 7 | 0x80 | 0x20 / 0x08 | 6 |

These addresses are target facts, never plugin API: Current/Previous are
GB `$C0F0/$C0F1`, NES `$F0/$F1`; eight hold counters start at GB `$C0F2`,
NES `$F2`, in ordinal order. IsDown only reads Current. Poll owns the row/serial
protocol and all state updates.

The accepted representation is a folded constant in 0..7, not proof of an enum
type. All eight enum members work. Existing permissive forms include
`Input.IsDown(0)`, `portable2d_button_down(0)` and folded arithmetic such as
`portable2d_button_down(1 - 1)`. Do not tighten these to enum-only validation.
Do not broaden to dynamic variables or casts: even `Input.IsDown((Button)0)`
is currently rejected.

Exact diagnostics are exercised by `Input_isdown_preserves_argument_diagnostics`
on both targets:

| Form | Existing InvalidOperationException message |
| --- | --- |
| `Input.IsDown(a)`, dynamic `b`, `(Button)0`, `(Button)8` | `button_down argument 1 must be a Button enum member.` |
| Intrinsic constant 8 or -1 | `Unsupported Game Boy button ordinal '8'.` / `Unsupported NES button ordinal '8'.` (substitute -1) |
| Intrinsic with 0 or 2 arguments | `RetroSharp_Portable2D_portable2d_button_down expects 1 arguments, got 0.` (substitute 2) |
| `Input.IsDown()` | `{target} target expected argument 1 for 'RetroSharp_Portable2D_Input_IsDown' because parameter 'b' has no default value.` |
| `Input.IsDown(Button.A, Button.B)` | `{target} target expected at most 1 argument(s) for 'RetroSharp_Portable2D_Input_IsDown', but got 2.` |

Here `{target}` is `Game Boy` or `NES`. Preserve the facade's parameter name
`b`, extern source name and namespacing so arity diagnostics remain unchanged.

## Reproducible evidence and limits

Focused suites:
[GB](../../../src/RetroSharp.GameBoy.Tests/Portable2DInputIsDownBaselineTests.cs) and
[NES](../../../src/RetroSharp.NES.Tests/Portable2DInputIsDownBaselineTests.cs).

- The established fixture observes unpressed, pressed, held, released and
  simultaneous buttons. A small matrix independently isolates all eight bits.
- Branch, negation, Bool storage, i16 storage, ternary and a returned helper
  value are observed in executed ROMs. Before **each** i16 assignment the
  witness seeds 257, so a missing high-byte clear is observable.
- A separate pressed/unpressed witness brackets the first through last query
  with RAM markers. It observes no writes to Current/Previous/any hold counter,
  no I/O reads/writes, and no VRAM/PPU/OAM/DMA activity in the complete interval.
  GB/NES harness I/O-read tracing is opt-in. A positive control observes the
  eight actual controller reads from Poll before the interval. Reset counts
  remain GB 0 / NES 1 (boot only).
- No-frame-boundary tests put IsDown between two map-stream operations:
  both stay in one frame budget with three background tile writes.
- No tracked ROM/source fixture or runtime ABI is changed. The safety ROMs are
  compiled in memory with explicit Portable2D composition. Existing Poll
  baseline tests, including packed NES, remain the Poll authority.

### Query cost, ROM and RAM

| Executed path | GB T-cycles pressed / unpressed | NES CPU cycles pressed / unpressed | Hard upper bound GB / NES |
| --- | ---: | ---: | ---: |
| Query plus u8 store | 72 / 84 | 15 / 17 | 84 / 17 |
| Query plus i16 stores | 96 / 108 | 20 / 22 | 108 / 22 |
| Isolated query (derived by removing the u8 store) | 56 / 68 | 12 / 14 | 68 / 14 |

Tests measure every byte query including the first, plus the word query, in
both states; they assert **upper bounds**, not exact cycles. Output records
the measured values. RAM-write timestamps are GB instruction-entry and NES
final store bus-cycle; the interval begins at the next instruction. Complete
source-to-store measurements therefore include canonicalization and widening.
The isolated figures subtract the inspected 16-T-cycle GB / 3-cycle NES store.
The bounds do not price arbitrary surrounding branches or user work.
A taken NES page-crossing branch can add one cycle to the pressed path, still
within the stated upper bound.

Instruction inspection: GB loads Current, ANDs its mask, compares zero and
loads explicit 0/1 through absolute branches (17 emitted bytes); NES uses the
corresponding zero-page load and relative conditional branch (15 bytes).
These byte counts describe this baseline, not a byte-identical acceptance gate.
The isolated query allocates no RAM and writes none; u8/i16 witnesses use
one/two existing destination bytes, with no hidden storage. No runtime
allocation, metadata, object identity or dispatch is introduced.

## Exact migration contract for #779 (proposed, not implemented)

### 1. Preserve operand forms without exposing syntax

Add the bounded role `SdkPluginOperandRole.FoldedConstant` and its internal
target-role mapping in `SdkPluginAdapter`. Keep `EnumFlags` unchanged for
existing operations. IsDown declares one compile-time operand at slot 0,
runtime arity 0, call kind Value, return kind Bool, effect None, and operation
and capability id `RetroSharp.Portable2D.InputIsDown`.

`TargetIntrinsicResolver.ReadCompileTimeOperand` must handle the new role as
follows, after ordinary language constant folding:

1. If the expression is **ConstantSyntax**, use the existing constant reader.
2. Otherwise deliver an immutable operand with `Constant = null` to plugin
   validators. Never unwrap CastSyntax for this role.
3. Portable2D's validator rejects null with the exact Button diagnostic above,
   and constants outside 0..7 with the exact target-labelled range diagnostic.
4. After validators, the resolver rejects any still-unbound FoldedConstant
   operand before emission, even if a malformed descriptor omitted a validator.

This is a parser-free representation of binding failure, using the existing
nullable Constant field. No expression evaluation callback or AST reaches the
plugin. Reusing EnumFlags would be wrong: its reader unwraps casts and rejects
dynamic expressions before Portable2D could preserve its diagnostic.
Preserve existing arity validation and the source names recorded above.

### 2. Bounded Bool hook and input port

Add `SdkPluginButton` with exactly A=0, B=1, Select=2, Start=3, Right=4,
Left=5, Up=6, Down=7. Extend `SdkPluginInputTargetPort` with an optional
`Action<SdkPluginButton>` constructor argument, read-only `SupportsIsDown`
derived from its presence, and `void EmitIsDown(SdkPluginButton)`.
Keep the existing Poll constructor behavior. An undefined enum is rejected
defensively; GB/NES map each valid ordinal to their own button record.

The Bool hook is a distinct bounded path:
`SdkPluginBoolLoweringContext(TargetId, Operation, CompileTimeOperands, Input)`,
with immutable properties and operand snapshots. It has **no Emitter** and no
runtime operand evaluator. Add a Bool overload to
`SdkPluginTargetLoweringDescriptor` taking
`Action<SdkPluginBoolLoweringContext> LowerBool`, provided capabilities and
an immutable list of required input-port operations. The bounded operation
enum contains Poll and IsDown; this descriptor requires IsDown. Keep the
existing statement/raw-emitter overload solely for unmigrated compatibility.

Registry validation requires exactly one matching hook kind. This slice
accepts only Value/Bool with zero runtime operands through LowerBool; I16 and
other unsupported value forms fail before emission. Do not send Bool calls
through the old raw-emitter context.

The Portable2D hook is only:

```csharp
context.Input.EmitIsDown((SdkPluginButton)context.CompileTimeOperands[0].Constant!.Value);
```

Its host-language return is void: it emits the target Bool result at the
authored expression, never computes the user's runtime result in the plugin.
The semantic result is strictly false=0 / true=1. Actual registers are
target-private: GB/NES both leave this byte in A.

### 3. Failure timing, adapters and repeatable dispatch

Capability declarations supplied by plugins are not proof that a physical
port delegate exists. Each target must preflight **all bound value calls**
after frontend normalization/validation and before any instruction emission,
including startup or GB storage-planning emission:

- Resolve the target/capability, operand validation and supported Bool shape.
- Construct the target-owned lowerer/input port against an empty builder
  (construction must emit nothing). Validate required input operations against
  that actual port, using SupportsIsDown derived from the actual delegate.
- Do not run the plugin emission hook during preflight. Keep/reuse the checked
  port for that emission pass. Any rebuilt planner/linker pass validates its own
  port before emission; no separate guessed availability flag is sufficient.
- Only after preflight may startup, planning or runtime code be emitted.
  Cover unsupported calls inside returned helpers and branch expressions too,
  not just statements in Main.

Unknown target/capability retains the existing unsupported-feature diagnostic.
A missing IsDown delegate produces
`NotSupportedException("The target input port does not support Input.IsDown.")`
during preflight. EmitIsDown may retain the same defensive check, but that
late check is not the normal failure boundary.
An unsupported value shape reports
`InvalidOperationException("SDK plugin feature '{operationId}' has an unsupported value result contract.")`
during preflight. Acceptance tests must observe zero builder bytes and zero
hook invocations on these failures.

Both `GameBoySdkPluginTargetPorts` and `NesSdkPluginTargetPorts` bind IsDown
to `EmitInputIsDown(SdkPluginButton)` on their lowerer, reusing
`EmitButtonMaskToBool(Current, targetButton)`.
The value dispatch calls LowerBool only after the above preflight, once at the
original expression position in each target pass. Existing byte consumers,
Bool-to-i16 widening and target storage conventions then apply normally.
The plugin retains no compiler state across invocations.

### 4. Bool versus later HoldTicks I16

Bool emission is canonical before a consumer stores, branches or widens it.
The existing word-assignment path must clear a previously nonzero high byte;
the focused witnesses enforce this on GB/NES.

HoldTicks is **not migrated** and the new Bool path rejects I16 descriptors.
The present built-in HoldTicks reads a saturating unsigned byte 0..255.
Existing GB dispatch copies A to L, loads H=0 and respects
`preserveWordReturn` (restoring A from L for byte use); NES clears X while
retaining A. A later typed I16 port must explicitly preserve these unsigned
widening rules before its word result is consumed. It cannot reuse a Bool
early return or assume metadata clears registers. No universal value IR or
general I16 plugin support is part of #779.

### 5. Compatibility, cutover and deletion

Keep the SDK-owned extern source name `portable2d_button_down(Button button)`
and facade `IsDown(Button b)`; change its attribute to
`[intrinsic("RetroSharp.Portable2D.InputIsDown")]` in the product descriptor
source and source package. This preserves existing source and arity diagnostics
without a new extern spelling. No legacy `button_down` intrinsic-id alias is
introduced: direct declarations using that attribute must move to the
namespaced id in the same delivery. Older SDK headers require the matching
SDK update; authored facade/extern calls keep their spelling. The preserved
source name belongs to the explicitly supplied SDK, never a central fallback.
`MigrationAliases` is currently metadata without a catalog-resolution route;
do not mistake it for working compatibility or implement a general alias
framework for this slice.

In the same #779 delivery:

- Remove ButtonDown from `TargetIntrinsicOperation`, its descriptor factory
  and GB/NES default catalogs.
- Remove the built-in ButtonDown dispatch cases in both runtime compilers and
  `Sdk2DOperationCollector`; the plugin effect None preserves frame budgets.
- Replace `EmitButtonDown(FunctionCall)` with the typed target adapter;
  retain the physical mask-to-Bool emitter for the other built-in queries.
- Update direct intrinsic test declarations/consumers and architecture guards
  to the namespaced operation with explicit SDK composition. Retain the
  established authored fixture source and supported facade forms.
- Extend `SdkPluginAdapter`, operand binding, hook/registry validation, both
  target preflights/dispatches, and the product Portable2D source together.
  Preserve explicit source/project import routes and CLI compatibility.
- Update `docs/SdkPluginBoundary.md`, `docs/SdkArchitecture.md` and
  `docs/Portable2DSdk.md` to distinguish the one external Bool query from
  the remaining built-in queries.

### 6. Required migration tests and non-goals

Retain all baseline witnesses and exact diagnostics above. Add missing-port,
unknown-target, unsupported-I16/runtime-operand and statement-as-value tests
that fail before bytes/hooks; repeated GB planning/emission tests; compiled
signature/dependency guards against AST/builders/mutable programs/raw emitters;
and guards removing central ButtonDown ownership and hidden defaults.

Reuse the frozen-artifact harness: an external build of the **product**
Portable2D must change an observed Bool/validation result through an SDK-only
variation, without rebuilding compiler artifacts. Exercise source/project
routes with explicit libraries/plugins and disabled defaults, retaining
provenance, PE and hostile-MSBuild checks. Keep existing Input.Poll causal,
packed-NES retry, safety and cost tests green.

No migration of WasPressed, WasReleased, HoldTicks, audio, video, worlds,
resources/assets, new Button forms, frame scheduling, ABI redesign or a generic
plugin/value framework.

## Validation commands

Verified on 2026-09-06 in `agent/778-qualify-input-isdown`: focused GB 20/20,
focused NES 20/20, full solution 2,713/2,713 with no skipped tests. Independent
standards/evidence and specification reviews found no remaining blockers.
Touched code was formatted, CodeGraph refreshed and `git diff --check` passed.

Run serially, with restore enabled on a fresh worktree:

```sh
dotnet test src/RetroSharp.GameBoy.Tests/RetroSharp.GameBoy.Tests.csproj -m:1 --filter FullyQualifiedName~Portable2DInputIsDownBaselineTests
dotnet test src/RetroSharp.NES.Tests/RetroSharp.NES.Tests.csproj -m:1 --filter FullyQualifiedName~Portable2DInputIsDownBaselineTests
dotnet test RetroSharp.sln -m:1
```

Format only touched C# files, refresh CodeGraph, then run `git diff --check`.
No ROM/ABI regeneration is needed for this qualification's in-memory witnesses.
