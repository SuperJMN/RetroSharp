# Portable2D AnimationClip slice qualification (#788)

Status: qualified at `262eda6` (2026-09-07). This document specifies one
production successor, not an implementation.

## Decision

Select **`AnimationClip`**: its factory has finite immutable facts
`firstFrame` plus a non-empty duration sequence; it has no file I/O, runtime
storage, or physical residency. `Animation.Frame` is the minimal consumer
witness, but remains an operation-family decision owned by #787. This slice
does not migrate that operation.

| Resource | Metadata and binder | Interpretation and typed setup | Consumer / GB+NES support | Tests and decision |
| --- | --- | --- | --- | --- |
| AnimationClip | `Animation.Clip(firstFrame, durations*)`; `BindAnimationClip` produces `AnimationClipDeclaration`. | No file meaning: portable range, final-frame and total-duration facts are immutable; both `ApplyAnimationClip` paths only register the clip. | `Animation.Frame` has an `immutableAffinity` binding and both targets lower it. | New explicit GB/NES baseline plus `GameBoySdkAnimationLoweringTests` and `NesTypedPortableResourceDeclarationTests`. Qualified. |
| MusicAsset | `Music.Asset(path)`; shared `BindPathAsset` produces `MusicAssetDeclaration`. | Both resolve a target variant, then invoke distinct `GameBoyMusicAssetCompiler` / `NesMusicAssetCompiler` pipelines. | `Music.Play` is persistent audio on both targets. | `GameBoyMusicTests` and `NesMusicTests` exercise source formats and playback. Deferred: no portable interpretation exists beyond the path. |
| SfxAsset | `Sfx.Asset(path)`; the same `BindPathAsset` produces `SoundEffectAssetDeclaration`. | Both resolve a target variant, then invoke distinct sound-effect compilers and physical traces. | `Sfx.Play` is persistent audio on both targets. | This is the examined audio representative: `GameBoyMusicTests.Compiles_vgz_sfx_asset_to_game_boy_one_shot_runtime` and `NesMusicTests.Compiles_vgm_sfx_asset_to_flat_non_dmc_multi_frame_trace` show target-specific trace products; #794 owns its obligation policy. Deferred: a path wrapper is not an external lifecycle. |

`WorldAsset` remains deferred separately: its import changes activation and
placement; NES deliberately prepares non-world resources before activation
worlds. That is not one resource adapter.

## Current contract and trace

The supported typed form is top-level only:

```csharp
AnimationClip Loop = Animation.Clip(1, 2, 3, 4);
```

The parser preserves generic declarations. `SdkResourceBinder` allocates the
canonical `(package, resourceId, lexical owner, name)` handle, rejects runtime
storage and erases the declaration. It currently creates
`AnimationClipDeclaration`, after diagnostics in this order: declaration/casing,
factory/type, arity, first-frame range, each duration range, last-frame range,
then total duration. The legacy statement form remains reachable through the
existing Main/static-helper traversal; neither form authorizes a local clip.

After Actor lowering and facade lowering, manifest metadata binds the clip to
`animation_frame` as `immutableAffinity`. The static plan preserves binder order.
GB/NES `ApplyAnimationClip` validate/register by canonical symbol; their frame
lowerers retain dynamic tick evaluation and target instruction emission. Thus
identity is compiler-only, affinity is logical only, and no clip claims RAM,
bank, VRAM, PPU/OAM, APU, or persistent residency.

## Executed baseline

`validation/fixtures/portable2d-animation-clip-v1` uses explicit Portable2D
source composition and the existing descriptor registry. Its ten frames observe
`Animation.Frame(Loop, step)` as `1,1,2,2,2,3,3,3,3,1` on both CPUs.
`Portable2DAnimationClipBaselineTests` records this causal result and the
following conservative gates: GB <=800,000 cycles, zero resets, only applied
VBlank/LCD-off VRAM writes and no unsafe OAM writes; NES <=400,000 cycles, one
power-on reset, zero unsafe PPU/OAM writes and zero observer resets. No
activation or APU consequence is applicable. The existing shared negatives
retain deterministic arity, frame-range, duration-range and total-duration
diagnostics.

## Single production successor

The native #767 child is #796:
**Externalize the AnimationClip declaration slice through a typed animation
setup adapter**. Portable2D will own immutable
form meaning, duration interpretation (including total/frame boundaries) and
portable validation in a parser-free `SdkPluginAnimationClipDescriptor`.
Compiler ownership remains syntax, canonical handles, erasure, diagnostic order,
lifetime graph and ordered plan; targets receive only the descriptor and retain
clip lookup storage plus `Animation.Frame` emission. Delete the central
`AnimationClipDeclaration`, built-in `animation_clip` registration and
`BindAnimationClip` branch, then replace both materializer type cases with the
narrow animation setup adapter. Keep legacy compatibility until callers migrate;
do not add a resource union, AST callback, local declarations, Actor change or
operation migration.

Acceptance includes the fixture and negatives above, exact binder/target order,
and a frozen compiler-only V1/V2 proof: V1 external plugin compiles the fixture
on GB/NES; V2 changes only its clip validator to reject total duration `>8`,
fails before ROM output with its own diagnostic, and leaves compiler hashes
unchanged. #786 is the integrated prerequisite for descriptor discipline; #787
is not a blocker because `Animation.Frame` is unchanged. #794 and #790 do not
overlap.
