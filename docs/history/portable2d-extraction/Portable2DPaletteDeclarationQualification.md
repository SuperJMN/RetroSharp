# Portable2D palette declaration qualification (#843)

Status: qualified at `origin/master` `c047ba9eb2d18bd1612fc3ec398ce581720d248f` (2026-09-09). This document names one production candidate only; it does not create, publish, or implement its successor.

## Decision

Select the paired **four-colour `Palette.Background` / `Palette.Sprite` declaration family**. It is one coherent setup vertical: a top-level immutable resource has a logical kind, a non-negative slot, and exactly four logical tones (`0..3`), then materializes before ordinary static setup. The pair must remain one descriptor because its shared portable meaning is "four logical tones in a capability-gated palette slot"; kind changes only the target-owned slot pool.

| Candidate | Inputs / lifetime | Exact current diagnostics and ranges | Existing evidence | Relative production cut | Decision |
| --- | --- | --- | --- | --- | --- |
| `Palette.Set(index, color)` | Two compile-time setup values; no declaration, identity, resource handle, or immutable contribution. `RawPalette` remains among legacy setup steps. | GB validates `Palette.Set argument 1/2 must be between 0 and 3.` NES validates argument 1 `0..31` and argument 2 `0..63`; the same source values therefore mean target palette-RAM indices and native colours, not logical tones. | `GameBoyRomCompilerTests.LangCore` and `NesRomCompilerTests.LangCore` compile their respective raw vectors. `SampleApiQuarantineTests` excludes the API from portable samples. | Largest semantic cut: removing its host raw-step path would also remove each target's raw encoding/range policy and break deliberate intrinsic compatibility. It has no PRODUCT descriptor seam to externalize. | excluded: target-native data, no cross-target meaning |
| four-colour declarations | Top-level `BackgroundPalette`/`SpritePalette`; canonical handle plus source-order immutable typed contribution. Inputs are logical `slot, c0, c1, c2, c3`. | Factory arity is exactly five; current manifest/binder requires non-negative slot and each tone `0..3`. `SdkPaletteValidator` requires exactly four colours and emits `Target '{name}' supports {background/sprite} palette slots 0..{maxSlot}, but palette slot {slot} was requested.` | `SdkPaletteValidatorTests`; GB palette-lowering/slot-2 negative; NES grayscale-lowering/slot-4 negative; new explicit physical GB/NES baseline. | Bounded: two built-in logical descriptors, `BindPalette`, `PaletteDeclaration`, two typed materializer cases, and the typed-resource allowlist become one plugin descriptor/target port. Target encoders stay. | **selected** |
| `ObjectPalette.Set(index, color)` | Two compile-time setup values; no declaration or portable identity. Its source method is `[target("gb")]`, so it is GB-only before setup reaches a target. | GB validates `ObjectPalette.Set argument 1/2 must be between 0 and 3.` NES has no source-visible operation/target encoding; a forged raw object-palette step reaches `Unsupported SDK resource declaration 'object_palette_set'.` | Runner diagnostics exercise it as a raw GB palette authoring convenience; `SampleApiQuarantineTests` forbids it in portable samples. | Numerically small but not a vertical: it would externalize a GB OBP0-specific call while supplying no NES materializer, capability diagnostic, or portable output. | excluded: GB register model, not PRODUCT |

This selection does **not** migrate `Palette.Set`, `ObjectPalette.Set`, tilemaps, HUD, PNG-derived palettes, palette RAM scheduling, target ABI, or per-frame palette changes. The raw APIs remain supported transitional intrinsics after the future declaration-only migration.

## Current trace and ownership

`sdk/RetroSharp.Portable2D/src/palette.rcs` declares `Palette.Set`, `Palette.Background`, `Palette.Sprite`, and GB-targeted `ObjectPalette.Set`. The Portable2D manifest gives each logical declaration five compile-time operands: `slot`, then `c0..c3`; the current host binder produces `PaletteDeclaration(handle, slot, colors)`. The canonical handle records package, resource id, declaration type, lexical owner, and symbol; declarations are erased and add neither runtime storage nor a callable palette object. `SdkStaticSetupPlanner` preserves typed declaration order and both target materializers apply typed resources before legacy setup calls.

PRODUCT's future responsibility is restricted to the portable descriptor: two logical kinds, a non-negative logical slot, four immutable tones, and portable range/arity diagnostics. Host responsibility remains parsing and source composition, import selection, resource naming and top-level lifetime, canonical-handle allocation, duplicate/unknown-handle checks, constant normalization, descriptor invocation, source order, and typed-before-legacy planning. A runtime value, AST node, compiler callback, target bytes, target memory, or target object must not cross the PRODUCT seam.

GB and NES retain capability and physical policy. `SdkPaletteValidator` checks the selected kind against `BackgroundPaletteSlots` or `SpritePaletteSlots`: GB has one background and two sprite slots; NES has four of each. GB packs tones into BGP/OBP0/OBP1 registers. NES maps tones to its grayscale values, chooses background versus sprite palette RAM range, and owns PPU upload order/timing. Those encodings, VRAM/PPU policy, hardware limits, and safety diagnostics are not PRODUCT semantics.

## Explicit baseline and physical evidence

`validation/fixtures/portable2d-palette-declaration-v1` explicitly imports Portable2D and declares one background plus sprite slots 0 and 1: the largest common useful subset (GB's bounds), without raw palette calls. Both baseline tests compose the Portable2D library and plugin explicitly with `SdkLibraryImportMode.ExplicitOnly`.

After three frame waits, the GB test observes BGP=`$9C`, OBP0=`$D0`, and OBP1=`$6C`. `$9C` is deliberately not the historical/default `$E4` encoding, and the test requires both that final register value and its `$FF47=$9C` write; the value therefore cannot pass without authored setup materialization. It also proves every VRAM write is applicable, no LCD-on visible-period OAM write occurs, zero resets, and a startup-plus-three-frame bound of 300,000 cycles. The NES test observes palette RAM `$3F00..03 = 30 0F 10 00`, `$3F10..13 = 30 30 10 0F`, and `$3F14..17 = 30 0F 00 10`; it proves no rendering-time non-VBlank PPU/OAM writes, zero `NesVideoSafeObserver` unsafe writes or new resets, one power-on reset, and the same 300,000-cycle bound. These tests make materialization—not merely ROM byte presence—the witness.

Existing focused tests retain the boundaries: `SdkPaletteValidatorTests` covers exactly-four and capability diagnostics; `GameBoyRomCompilerTests.Palette` proves BGP/OBP lowering and rejects GB sprite slot 2; `NesRomCompilerTests.Palette` proves NES logical mapping and rejects sprite slot 4. Product validation must run after host declaration/factory/arity/name diagnostics but before target capability/materialization diagnostics. It must reject non-constant/negative slot and tones outside `0..3`; targets alone reject an otherwise-valid slot that their declared capacity lacks.

## One production candidate and frozen proof

The only candidate is **externalize the logical palette declaration descriptor and bounded target port**. Add parser-free Abstractions contracts equivalent to:

```text
SdkPluginPaletteKind { Background, Sprite }
SdkPluginPaletteBindingContext(handleSymbol, displayName, kind, slot, tones)
SdkPluginPaletteDescriptor(handleSymbol, displayName, kind, slot, tones)
SdkPluginPaletteTargetPort.Apply(descriptor)
```

Both lists are immutable snapshots and PRODUCT validates their four values. The host supplies only normalized constants and canonical identity, then retains the immutable descriptor in its typed plan. Each target port validates its own `Target2DCapabilities` and calls its existing target palette materialization. The successor removes only the built-in `palette_background`/`palette_sprite` descriptors, `BindPalette`, `PaletteDeclaration`, and their two materializer type cases; it retains raw palette descriptors/steps and all target conversion/upload code. No generic resource IR, AST exposure, heap object, callback, operation migration, or builtin fallback is authorized.

Frozen acceptance fixes compiler-only sources/binaries, the fixture, and both target adapters. V1 supplies the external Portable2D library and PRODUCT DLL and compiles GB/NES with `--no-default-libraries --lib-path <v1-library> --sdk-plugin-path <v1-product>`; it reaches the physical baseline. V2 changes only PRODUCT validation to reject the fixture's `SpritePalette Enemy` slot 1 before ROM output. Compiler DLL hashes and PE metadata must be identical between runs; the V2 diagnostic, rather than a host builtin result, proves no fallback. A missing descriptor/capability is a separate pre-ROM negative. This candidate requires review before any successor issue, implementation, PR, or publication.
