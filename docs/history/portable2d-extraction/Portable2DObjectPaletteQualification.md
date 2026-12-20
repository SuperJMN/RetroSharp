# GB `ObjectPalette.Set` qualification (#851)

Status: qualified from `origin/master` `d05a88918804d9e142e8ff60da2907015d34a59c` (2026-09-09). This is a disqualification, not a production migration.

## Decision

Keep `ObjectPalette.Set(index, color)` as a **GB target intrinsic/transitional setup API**. Do not create a Portable2D PRODUCT descriptor, GB-only plugin port, generic raw-emitter escape hatch, successor issue, or frozen V1/V2 proof.

| Boundary | Contract |
| --- | --- |
| Availability | The Portable2D facade is `[target("gb")]`; `TargetProgramSelector` removes it before NES preparation. GB alone may author it. |
| Source and arity | The built-in `object_palette_set` resource is recognized by `SdkDirectCallTraversal`; `SdkStaticSetupPlanner.ParseRawPalette` requires exactly two compile-time operands and preserves traversal/source order. |
| GB values and materialization | `GameBoyStaticSetupMaterializer` rejects either operand outside `0..3` with `RetroSharp_Portable2D_ObjectPalette_Set argument 1/2 must be between 0 and 3.`, then calls `SetObjectPaletteColor`. That packs OBP0 only; `GameBoyRomBuilder` emits its final value to `$FF48` after startup VBlank, while LCD output is disabled. |
| NES boundary | A canonical source call has the exact diagnostic `Unsupported NES video API call 'RetroSharp_Portable2D_ObjectPalette_Set'.` It is not a no-op and has no NES port. The canonical target-gated facade cannot reach NES static setup, but a custom or forged source alias that resolves `object_palette_set` can; it receives the retained guard `Unsupported SDK resource declaration 'object_palette_set'.` |

`ObjectPalette` names the Game Boy OBP0 register model, not a portable sprite-palette contribution: it has no logical slot, palette identity, capability contract, or NES representation. A descriptor plus GB-only port is mechanically finite, but it has no legitimate PRODUCT semantic cut: it would merely move a physical compatibility alias across the plugin seam while preserving every meaningful decision in the GB target. It would also make the absent-target diagnostic less direct.

## Focused witness

`Portable2DRawPaletteBaselineTests.Explicit_object_palette_set_materializes_obp0_safely_on_game_boy` explicitly composes Portable2D, writes the four values `3,2,1,0`, waits three frames, and observes OBP0 `$1B` at `$FF48`. It also proves no reset, no invalid LCD-on VRAM write, no visible-period OAM write, and at most 300,000 cycles. The focused GB range test fixes both exact source-lowered diagnostics. The NES companions separately fix the canonical source diagnostic and the custom-alias materializer guard.

Non-goals remain unchanged: no `Palette.Set` or declaration changes, NES object palettes, colour-format work, timing/ABI/scheduling changes, callbacks, allocations, gameplay, or raw generalization.
