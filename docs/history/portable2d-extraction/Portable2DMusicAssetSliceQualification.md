# Portable2D MusicAsset slice qualification (#813)

Status: qualified at `origin/master` `08a1cd3490b58ba9c31536f46d36c538488b3609` (2026-09-08). #812 is closed by PR #820; no active WorldAsset work is absorbed.

## Decision

Select **`MusicAsset` only**. Both factories accept one literal path and erase the declaration, but only music has a common portable interpretation boundary: both `GameBoyMusicAssetCompiler.ResolveMusicAsset` and `NesMusicAssetCompiler.ResolveMusicAsset` recognize the `retrosharp.music.v1` envelope before their target format conversion. PRODUCT can therefore own that envelope's generic shape (`format`, `platforms`, non-empty variant path) while GB retains `uge|gbapu|vgm` and NES retains `vgm`, DPCM and placement.

SFX has no equivalent portable envelope. `GameBoySoundEffectAssetCompiler` accepts only VGM/VGZ then proves a DMG sound-register write; `NesSoundEffectAssetCompiler` accepts VGM/VGZ then derives a NES channel mask and rejects no `$4000-$400F` write. Those forms, diagnostics and tests are target interpretations, not a portable result. `GameBoyMusicTests` and `NesMusicTests` cover the SFX channel/restore behavior, but that runtime policy can remain target-owned and is not the reason for selection. Extracting SFX now would yield a path pass-through plus target checks, not a complete portable resource slice. Music's minimum witness is `Music.Play` followed by `Audio.Update`; neither operation migrates here.

| Candidate | Accepted/importer facts | Consumer coupling | Result |
| --- | --- | --- | --- |
| `MusicAsset` | path literal; portable `retrosharp.music.v1` envelope, then GB `.uge`/`.gbapu`/VGM or NES VGM; JSON/format negatives | persistent `music`; materialization precedes play | selected |
| `SfxAsset` | path literal; direct GB/NES VGM/VGZ, followed by different target channel diagnostics | `sfx.active` is target runtime policy, not part of this choice | excluded: no portable interpretation |

## Baseline and diagnostics

`validation/fixtures/portable2d-music-asset-v1` is compiled unchanged with `SdkLibraryImportMode.ExplicitOnly`, an explicit Portable2D library and plugin on GB/NES. `runner.vgz` resolves only after host base-directory acquisition to `runner.gb.vgz`/`runner.nes.vgz`. After three updates, the tests observe source-derived writes GB `$FF12=$08` and NES `$4017=$FF`, not merely `Audio.Init`; they also prove safe video/OAM, no unexpected reset, and GB <=400,000/NES <=300,000 cycles. Banking is explicitly non-applicable: GB asserts `gb-rom-only-current`, header `$0147=$00`, and no bank writes; NES asserts `nes-mapper-0-current`, null `MusicSequencePlacement`, and no `R7BankWrites`. Both baseline suites execute malformed JSON and unsupported-format negatives, and prove the host's invalid-name diagnostic wins before file interpretation.

The host still owns parser syntax, import selection, canonical package/resource/owner/name symbol, literal/arity/name/duplicate/unknown-handle diagnostics, binder order, path acquisition, and typed-before-legacy static setup. Target format/materialization errors occur after those host failures. No source form accepts a runtime path.

## Successor seam

Add these Abstractions-owned, parser-free contracts (all strings/enums, no host type):

```text
SdkPluginMusicAssetDescriptor(string ResourceSymbol, string DisplayName)
SdkPluginMusicAssetInterpretationContext(string ResourceSymbol, string DisplayName,
                                          string ResolvedPath)
SdkPluginMusicAssetInterpretation(string ResourceSymbol, string DisplayName,
                                  MusicSourceForm SourceForm,
                                  string? PortableEnvelopeFormat)
```

The host validates the literal, resolves its base directory, then builds the primitive context. PRODUCT validates only direct-trace versus `retrosharp.music.v1` envelope shape and returns the immutable result; it does not select GB/NES variants, read codecs, or create bytes. The direction is explicit: `host -> PRODUCT.Interpret(context) -> targetPort.ApplyMusicAsset(result, context.ResolvedPath)`. The target port consumes `result` plus the already-resolved path, selects its variant and calls its existing `ApplyMusicAsset(symbol, displayName, ...)`; it alone converts, places and plays. No AST, compiler callback, emitter, target memory, APU/channel/runtime state, bytes, banks or ABI crosses into PRODUCT.

The successor removes the `music_asset` branches in `SdkResourceBinder`, `SdkResourceDeclarationDescriptor`, `SdkStaticSetupPlanner`, and both static materializers while retaining legacy `SdkStaticSetupStep.Asset`, generic handle guards, `Music.Play`/`Music.Stop` collection, and `GameBoy/NesRomCompiler.ApplyMusicAsset`. GB/NES retain variant selection, VGM/UGE/GBAPU conversion, ROM data, MBC1/MMC3/DPCM placement, runtime buffers, play/update timing, register writes, reset and bank safety.

Frozen proof: copy the compiler; fix source, fixture, target adapters, command (`--no-default-libraries --lib-path ... --sdk-plugin-path ...`) and compiler-only hashes/PE metadata. V1 PRODUCT accepts the resolved carrier and reaches the baseline. V2 changes only PRODUCT validation to reject it before ROM; missing descriptor/capability is a separate pre-ROM negative. Exactly one successor: **externalize the `MusicAsset` descriptor and bounded interpretation port**.
