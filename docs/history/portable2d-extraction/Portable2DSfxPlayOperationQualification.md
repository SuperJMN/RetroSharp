# Portable2D `Sfx.Play` operation qualification and delivery (#879, #880)

Status: **delivered** by #880. The qualified boundary is now the PRODUCT
descriptor `RetroSharp.Portable2D.SfxPlay`, its exact capability and a bounded
SFX-play target port. Resource identity, target runtime behavior and artifacts
remain outside the delivery.

## Decision

`Sfx.Play(SfxAsset)` is an independently variable PRODUCT operation. Its exact
portable meaning is a void statement with **zero runtime operands** and one
canonical compile-time `AssetRef` to `sfx_asset`: start that effect, replacing
the current `sfx.active` effect. The asset reference selects an already-bound
generic resource identity; it is neither a portable SFX data envelope nor a
runtime object.

This does not reverse #876. `Sfx.Asset` remains a generic-host declaration
because its path/identity has no independently variable PRODUCT interpretation.
The operation is different: Portable2D's public contract and its already
external single-replaceable policy give the selected action an observable
source-level meaning before either target decides how to play it. `Sfx.Stop`
remains its own already-migrated close terminal and lifetime policy; this cut
does not merge the two ports or change their proof.

`Music.Play` is only seam evidence. Its successful bounded-port shape shows
that a zero-runtime `AssetRef` start can be externalized without handing audio
policy to PRODUCT. It does not couple SFX to music, restoration, assets, or
capabilities.

## Current trace and ownership

| Stage | Current evidence | Owner after the cut |
| --- | --- | --- |
| Facade and semantic policy | `sdk/RetroSharp.Portable2D/src/sfx.rcs` maps `Sfx.Play(sound)` to `RetroSharp.Portable2D.SfxPlay`; the package requirement effect and replaceable policy use the same opener identity. | Portable2D owns the operation descriptor and only the authored start/restart meaning. The compiler keeps call traversal, generic binding, graph/endpoints, diagnostics and scope erasure. |
| Canonical handle | The generic `sfx_asset` binder supplies the typed `SfxAsset` symbol. The plugin descriptor requires compile-time slot 0 as `AssetRef("sfx_asset")`, with runtime arity zero. | Generic host identity and erasure remain unchanged; the port receives only the resolved canonical symbol. |
| Neutral stream and validation | `SdkAudioOperationCollector` resolves the plugin operand and records the existing target-private `SdkAudioOperation.PlaySoundEffect` planning item. | Exact PRODUCT descriptor/capability/hook preflight owns the operation boundary; no portable stream or callback is exposed. |
| Game Boy terminal | The audio stream routes to `EmitPlaySoundEffect`, including target-owned APU enabling, effect pointer/bank selection, active/tick state and trace cursor reset; banked paths use fixed helpers. | Game Boy retains conversion, banking, RAM, APU writes, channel/overlay policy, completion, timing and instruction emission. |
| NES terminal | `EmitSoundEffectPlay` resolves the existing asset and writes target-owned cursor, linger and active state while preserving its music/order policy. | NES retains 2A03 writes, channel arbitration, linger, music restoration, placement, timing and instruction emission. |

The shared `AssetRef` is a selector, not an envelope. No descriptor or port may
receive VGM/VGZ bytes, target variant/path, channel mask, wave data, APU
register, cursor, bank/address, lifetime graph, placement plan, emitter, AST,
or compiler callback. `Audio.Init`, `Audio.Update`, target natural completion,
SFX/musical restoration, ABI and target scheduling are not part of this cut.

## Narrow production contract

The sole successor must add the parser-free
`RetroSharp.Portable2D.SfxPlay` operation descriptor with:

- `Void` statement shape, runtime arity `0`, and one slot-0 `AssetRef` whose
  expected resource id is exactly `sfx_asset`;
- one exact required/provided capability, also
  `RetroSharp.Portable2D.SfxPlay`; and
- a dedicated `SdkPluginSfxPlayTargetPort` with only
  `EmitPlay(string canonicalSfxAsset)` and a support check.

The Portable2D validator accepts exactly that one canonical asset reference.
Statement preflight validates the descriptor, resource id, capability and
matching GB/NES hook before ROM construction. The specialized lowering context
passes the handle to that port and nothing else. A Game Boy adapter may consume
its existing planned `PlaySoundEffect` stream item and enforce symbol equality
before using the existing helper/terminal; NES may call its existing terminal
after the same canonical-handle check. Those are target adapters, not a shared
audio runtime interface.

Cutover is atomic across the facade intrinsic identity, Portable2D operation
descriptor, lifetime-policy opener identity, target hooks and requirement
effect provenance. After V1/V2 equivalence, remove only the legacy built-in
`PlaySoundEffect` catalog/collector/validator/runtime-dispatch ownership. Keep
the generic resource binder, SFX lifetime policy, `Sfx.Stop`, `Audio.*`, music,
target asset materializers and all physical audio code.

## Frozen proof and negative controls

The successor creates one focused public-source SFX-play fixture with explicit
Portable2D source/plugin composition, one declared `SfxAsset`, `Audio.Init`,
one `Sfx.Play`, and authored `Audio.Update` ticks. It must run on both targets
and causally observe the chosen effect start with no unexpected reset or unsafe
VRAM/PPU/OAM write; its target-specific APU/bank observations stay target test
evidence, not PRODUCT output. Existing `portable2d-sfx-lifetime-policy-v1`
continues to prove replacement, explicit close and scope erasure.

Freeze compiler and CLI PE metadata/hashes, consumer source, fixture assets,
arguments and target adapters before either external-product run. Use
`--no-default-libraries`, one explicit `--lib-path`, and one explicit
`--sdk-plugin-path` with cleared imports/environment.

- V1 supplies only the coherent external Portable2D source/descriptor/hook and
  preserves the frozen GB/NES observations.
- V2 changes one PRODUCT fact only (missing `SfxPlay` descriptor, required
  capability, or matching target hook) and the unchanged consumer must reject
  in catalog/preflight before ROM output.
- One-field negative controls must reject before hook dispatch: runtime arity
  other than zero, wrong/non-`sfx_asset` `AssetRef`, an empty/forged asset
  symbol, duplicate/mismatched capability, a lifetime opener/effect provenance
  mismatch, a raw-emitter-capable hook, or a legacy built-in fallback.

V2 is an ownership probe, never a supported semantic change. It leaves #876's
generic declaration and all target formats, conversion, playback and lifecycle
behavior fixed.

## Qualification evidence

The frozen compiler-only GB/NES consumer tests freeze V1 source/PE provenance,
fixed explicit CLI composition and V2 descriptor/capability/hook rejection
before ROM output. The SFX lifetime fixture/analyzer freezes replacement and
authored close without deriving completion from elapsed update ticks.
`GameBoyMusicTests` and `NesMusicTests` remain the target-owned execution,
register, restoration and safety witnesses. The focused qualification gate runs
those owner suites without claiming their APU observations as PRODUCT behavior.

The graduated production issue is the only permitted implementation follow-up:
#880. It is a native child
of #767 and blocked by #879; it must not start from this qualification branch.
