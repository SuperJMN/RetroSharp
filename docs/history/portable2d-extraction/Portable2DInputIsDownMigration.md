# Input.IsDown external ownership (#779)

The product Portable2D descriptor now owns `Input.IsDown`, following the
[#778 qualification](Portable2DInputIsDownQualification.md). The public facade
and extern source names are preserved. The intrinsic id is
`RetroSharp.Portable2D.InputIsDown`; the compiler no longer owns `ButtonDown`.

## Acceptance evidence

| Contract | Executable evidence |
| --- | --- |
| All eight buttons, folded constants, existing errors | Both `Portable2DInputIsDownBaselineTests` suites preserve the original source and exact diagnostic matrix. The SDK validates portable ordinals; the targets retain physical masks. |
| Actual Bool in supported contexts | Executed ROM witnesses cover unpressed, pressed, held, released, simultaneous and isolated buttons, branches, negation, ternaries, byte/Bool storage, i16 widening and returned helpers. Word witnesses seed a nonzero upper byte before assignment. |
| No input or hardware effects | The query intervals trace no Current/Previous/hold writes, hardware I/O, unsafe video writes or scheduling effects. Existing `Portable2DInputPollBaselineTests`, including bounded packed-NES retries, retain their own safety and cost assertions. |
| Bounded typed contract and pre-emission rejection | Both `SdkPluginValueLoweringTests` suites observe zero target-builder bytes and zero hooks for unsupported value contracts. They cover missing physical ports, unknown target support, I16, runtime operands, raw value hooks and statement metadata used as a value; returned helpers and branches are visited. The resolver also rejects unbound FoldedConstant operands even without a plugin validator. |
| Independent query costs | Existing complete source-to-store measurements retain hard bounds: GB 84 T-cycles for byte storage and 108 for i16; NES 17 CPU cycles and 22 respectively. Both input states run. Poll budgets and byte-identical ROMs are not substitutes for these assertions. |
| External product with frozen compiler | Both `FrozenSdkConsumerAcceptanceTests` execute source/project outputs using explicit libraries/plugins and disabled defaults. The external product hook remaps the queried ordinal so held A changes the observed Bool from 1 to 0. Product source provenance, contract-only PE references, frozen inventory and hostile-MSBuild controls remain active. |
| Ownership and exported boundary | `Portable2DInputIsDownPluginArchitectureTests` reject central enum/factory/catalog/dispatch ownership and require immutable operands with the emitter-free Bool context. The existing product assembly leaf and explicit-default guards remain active. `SdkPluginBoolContractTests` protect missing ports, invalid ordinals, immutable requirements and unique target hooks. |
| Documentation and compatibility | `SdkPluginBoundary.md`, `SdkArchitecture.md` and `Portable2DSdk.md` describe the migrated operation. Normal bundled CLI composition supplies the matching descriptor and library. Direct declarations of the removed intrinsic id require the namespaced id and explicit composition. |

## Implementation boundary

The SDK frontend binds `FoldedConstant` without unwrapping casts and passes
immutable nullable constants to SDK validators. Before each target pass emits
instructions, `SdkPluginValueLowering` visits reachable bound expressions
against that pass's actual input port. Resource declarations retain their own
handling; they are not expanded as ordinary helpers. GB storage planning uses
the same checks and repeatable Bool hook as final emission.

After integration of #777/#785, the frozen-consumer witness uses a fresh,
isolated compiler-only Release publish from sources without SDK projects or
content. The IsDown variation retains the language-only boot, missing-path,
inventory, provenance and hostile-MSBuild controls introduced by that delivery.

The target adapters reuse their existing snapshot-to-Bool emitters. There is
no runtime allocation, indirect dispatch, metadata, added storage, hidden poll
or ABI change. `WasPressed`, `WasReleased`, `HoldTicks`, resources and other
SDK families remain outside this delivery. The raw statement emitter remains
available only for existing unmigrated plugin compatibility.

## Reproduction

Run focused target tests with the filter
`FullyQualifiedName~Portable2DInput|FullyQualifiedName~SdkPluginValueLoweringTests|FullyQualifiedName~FrozenSdkConsumerAcceptanceTests`,
then `dotnet test RetroSharp.sln -m:1`. Regenerate tracked artifacts with
`python3 tools/gameboy/generate_sample_roms.py`, format touched C# files,
refresh CodeGraph and run `git diff --check`.

Local validation on 2026-09-06: all 2,739 solution tests pass, including 1,043
NES, 779 Game Boy and 130 architecture tests. The official generator rebuilt
all 58 tracked sample ROM outputs and applicable ABI sidecars without versioned
artifact differences. Touched C# files were formatted, CodeGraph synchronized
and `git diff --check` passed. This records the local implementation checkpoint
on `agent/input-isdown-port` before publication.

Integration with #785 (`2839988`) also passes the focused frozen-consumer tests
on both targets and the complete solution gate: 2,744 tests, zero failures or
skips, including all five compiler-only CLI acceptance tests. The resolution
retains both fixture markers and the actual isolated compiler publish.
