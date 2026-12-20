# Portable2D `Sfx.Asset` slice qualification (#876)

Status: **disqualified for PRODUCT extraction** at `origin/master`
`e1d19ced412da25fac8a16601ac070f2d0ca14a1` (2026-09-10).  This is a
qualification-only decision; it changes no source package, compiler, target,
runtime, audio policy, format, fixture, or generated ROM.

## Decision

`Sfx.Asset` has a shared source spelling and a generic compile-time identity,
but no independently variable Portable2D declaration or interpretation
semantic.  It is therefore **not** a PRODUCT slice and does not graduate a
production successor.

The permanent public form is a top-level typed resource declaration:

```text
SfxAsset JumpSfx = Sfx.Asset("assets/sfx/jump.vgm");
```

It accepts exactly one non-empty compile-time string literal.  The declaration,
path, and handle are erased before runtime storage.  The legacy reachable
static-setup form remains supported unchanged:

```text
Sfx.Asset(jump_sfx, "assets/sfx/jump.vgm");
```

It is a compatibility form, not a second semantic or a new lexical declaration
facility.  The typed handle is the generic host symbol
`(canonicalPackageImportPath, sfx_asset, lexicalOwnerPath, localName)`; the
typed top-level owner is `program/top-level`, while the legacy handle uses
`program/legacy` and its first identifier argument.  Display names are not a
lookup fallback.  The generic resource binder and canonical-resource guard own
that identity, literal/arity/casing/duplicate diagnostics, path acquisition,
erasure, and typed-before-legacy order.  `Sfx.Play` consumes the resulting
handle through the existing `sfx_asset` compile-time operand role; it is not
part of this decision.

The Portable2D library's `resourceFactories` entry truthfully publishes the
source spelling, declaration type, and one `assetPath` operand.  That metadata
does not define an SFX data model, source envelope, playback state, conversion,
or physical meaning.  Moving that declaration metadata alone would duplicate
the generic resource contract without making any PRODUCT fact independently
replaceable.

## Current trace and ownership

| Stage | Current evidence | Owner | Consequence |
| --- | --- | --- | --- |
| Source/package registry | `sdk/RetroSharp.Portable2D/src/sfx.rcs` declares `[resource("sfx_asset")] Sfx.Asset`; `retrosharp-library.json` publishes the one-path `SfxAsset` factory. | Package spelling plus generic host declaration mechanics. | No PRODUCT interpretation is present. |
| Binding/catalog | `SdkResourceBinder.BindResource` maps unregistered `sfx_asset` to `SoundEffectAssetDeclaration`; `SdkResourceHandle.Symbol` creates the canonical identity. | Generic host. | Keep the carrier, resource catalog, guards, and static-setup ordering. |
| Consumption | `RetroSharp.Portable2D.SfxPlay` consumes the generic `sfx_asset` identity through its PRODUCT descriptor and bounded target port. | Generic identity plus Portable2D operation boundary; target lowering stays private. | Preserve the generic asset declaration; its audio semantics are outside this slice. |
| GB materialization | `GameBoyStaticSetupMaterializer` calls `ApplySoundEffectAsset`; it resolves the `gb` variant and `GameBoySoundEffectAssetCompiler` accepts VGM/VGZ DMG writes, retains authored channel/wave data, and applies GB channel/overlay rules. | Game Boy physical policy. | No portable VGZ/channel/wave envelope or port. |
| NES materialization | `NesStaticSetupMaterializer` calls `ApplySoundEffectAsset`; it resolves the `nes` variant and `NesSoundEffectAssetCompiler` builds a non-DMC per-frame 2A03 trace, derives channel masks/note-off linger, and owns placement. | NES physical policy. | No portable VGM trace/placement envelope or port. |

The two target inputs share the filename extension family but not a portable
interpretation.  GB rejects a trace without DMG channel or wave-RAM writes;
NES rejects a trace without `$4000-$400F` pulse/triangle/noise writes and
filters DMC.  Their standalone-versus-active-BGM channel policy, data bytes,
bank/ROM placement, APU writes, completion, and diagnostics are deliberately
target-owned.  A common `VGM/VGZ` acceptance label cannot turn those physical
rules into PRODUCT semantics.

## Counterevidence and frozen-proof decision

`docs/Portable2DMusicAssetSliceQualification.md` already recorded the decisive
contrast: `MusicAsset` owns a portable `retrosharp.music.v1` envelope before
GB/NES conversion, whereas SFX has only direct target VGM/VGZ traces.  Current
source still matches that conclusion.  The focused evidence is:

- `NesTypedPortableResourceDeclarationTests` proves the typed form, generic
  resource erasure, shared handle diagnostics, legacy compatibility, and
  target-specific invalid-SFX-format diagnostics.
- `GameBoyMusicTests.Compiles_vgz_sfx_asset_to_game_boy_one_shot_runtime` and
  `Game_boy_sfx_asset_retains_authored_channels_globals_and_wave_ram` prove GB
  trace ownership.
- `NesMusicTests.Compiles_vgm_sfx_asset_to_flat_non_dmc_multi_frame_trace`
  proves NES-specific trace filtering, frame encoding, and linger behavior.

No frozen PRODUCT V1/V2 fixture or PRODUCT-negative control is added.  Such a
fixture is required only after selecting an independently variable PRODUCT
semantic.  Here, a V2 change could only invent a new envelope or duplicate host
path validation; either would test a behavior not presently owned by PRODUCT
and would violate this issue's no-format/no-production-change boundary.

## Preserved boundaries and requalification condition

The closed #789 SFX single-replaceable `sfx.active` policy and `Sfx.Stop` stay
PRODUCT-owned exactly as qualified; this decision neither reopens them nor
changes `Sfx.Play`, `Audio.Init`, `Audio.Update`, music, natural completion,
or target audio safety.  GB and NES VGM/VGZ conversion/placement remain
separate target policy.

Requalify only if a future public Portable2D contract introduces a target-neutral
SFX envelope whose fields have an observable meaning before target conversion.
That later issue must show a V1/V2 PRODUCT delta with the compiler frozen,
leave variants/codecs/channel policy/placement in GB and NES, and nominate one
bounded descriptor plus target ports.  It must not be inferred from the
existing shared path literal or extension.
