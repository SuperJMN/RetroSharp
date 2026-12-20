# Portable2D `Sfx.Stop` operation qualification (#806)

Status: **qualified**. Approved implementation successor: #808, a native child of #767
blocked by #806. This report freezes the pre-migration baseline at
`origin/master` `dedb43a4caf6e6722880ac7491305df6ad3c0a87` (2026-09-07). It
changes neither runtime audio nor the SFX lifetime policy.

## Decision

`Sfx.Stop` is independently externalizable as parser-free, zero-operand
statement operation `RetroSharp.Portable2D.SfxStop`. Its executable path is a
plugin statement hook that receives only a bounded
`SdkPluginAudioTargetPort.EmitStopSoundEffect()`; each target owns the adapter
from that port to its existing terminal lowerer. It does not enter
`SdkAudioOperationCollector` at all: plugin operations are consumed by the
plugin hook before that collector can append an audio-stream item.

The already-external `SdkPluginSingleReplaceableObligationPolicyDescriptor`
continues to classify the authored close for compiler-owned lifetime proof. It
does not emit or observe this operation. The direct close and scoped proof
therefore share source semantics, but are deliberately not one target port.

## Trace and boundary

| Phase | Current fact | Owner after cut |
| --- | --- | --- |
| Facade/import | `sfx.rcs` inlines `Sfx.Stop()` to binding-free `sfx_stop`. | Portable2D package and descriptor. |
| Binding/effect validation | Same-package binding-free `PersistentStop` on `sfx.active`; no resource binding. | Generic compiler proof and source identity. |
| Lifetime graph | Policy records closed evidence; compiler owns endpoints, order, diagnostics, erasure. | Existing generic policy engine. |
| Plugin statement hook | Plugin operation is resolved before `SdkAudioOperationCollector`; the hook can invoke only `EmitStopSoundEffect()`. | Typed compiler port and target-private adapter. |
| Statement preflight | A statement preflight walker recognizes exactly `RetroSharp.Portable2D.SfxStop` and calls `Audio.Require(StopSoundEffect)` before lowering/ROM output. Missing target SFX support rejects there. | Generic preflight plus target audio capability. |
| Hook availability | The target hook provides `RetroSharp.Portable2D.AudioStop`; a missing hook or provided capability rejects while target support is assembled. | Plugin target-support validation. |
| GB/NES lowering | The port adapters call their existing natural-terminal lowerers. | APU, music, banks, RAM, code, safety. |

The immutable operation descriptor has id `RetroSharp.Portable2D.SfxStop`,
`Void`, arity 0, no compile-time operands, and required capability
`RetroSharp.Portable2D.AudioStop`. The V1 operation's `RequiredCapabilities`,
the Portable2D descriptor's `Capabilities`, and each GB/NES hook's
`ProvidedCapabilities` use that exact namespaced identity. The generic
statement-hook context adds an optional bounded `SdkPluginAudioTargetPort`; it
is unavailable to unrelated statement hooks. No hook receives an AST, target
compiler, byte emitter, resource handle, or lifecycle state. The SfxStop hook
may call exactly `EmitStopSoundEffect()` once; its target-owned adapters call
the existing terminal lowerers.

The production change must add a statement preflight walker before statement
lowering. It recognizes the validated SfxStop contract (not an arbitrary
operation/capability pair) and invokes `Audio.Require(StopSoundEffect)`, so a
target without SFX fails before a ROM/lowering attempt. Target-support assembly
separately rejects a missing SfxStop hook or missing
`RetroSharp.Portable2D.AudioStop` from its `ProvidedCapabilities`.

## Deliberate separation

The intent is portable: inactive close is valid, replacement prevents resuming
the former effect, and authored close prevents stale playback. The terminal is
target-owned. GB clears/restores/silences its owned channels and may select and
restore the program-tail bank; NES clears the effect and restores pulse 1 or
silences a standalone effect. Both reuse natural completion, but their music
state, APU registers, RAM, bank handling and cost differ. The #795 policy is
the only SDK-owned lifecycle policy; it sees a validated compiler event only.

Cutover is atomic across the facade/source extern, product manifest
`PersistentStop`, Portable2D operation descriptor, and the #795 policy's
`CloseIntrinsicIds`: all use `RetroSharp.Portable2D.SfxStop` in V1. There is no
mixed intrinsic identity. The source package, manifest, and external product
DLL are replaced together.

After compatibility evidence, the successor removes all built-in ownership of
this operation: `TargetIntrinsicOperation.StopSoundEffect`, its target
descriptor factory/catalog entries, the audio collector and validator switch
branches, and GB/NES built-in call dispatch. It retains the generic
`SdkAudioOperation.StopSoundEffect` record and its existing terminal lowerers
only as legacy generic-audio machinery; the plugin path does not construct,
collect, or validate that record. It also retains resource binding, the policy
descriptor/graph proof and target audio runtime. No generic collection is
introduced by this cut.

## Frozen causal baseline

Existing focused tests use the same explicit Portable2D package/plugin source
on GB and NES.

| Witness | Causal observation |
| --- | --- |
| `Explicit_sfx_stop_before_update_is_idempotent_and_prevents_stale_playback` | Both targets leave SFX inactive with cleared cursors; no effect frame is played; GB observes one channel clear, NES one `$4015` clear, and reset safety is asserted. |
| `Explicit_sfx_stop_restores_active_music_once_and_never_resumes_the_effect` | Both restore their active BGM value twice (play plus terminal), never play the SFX frame, and retain active music state. |
| `Nested_sfx_replacement_followed_by_stop_never_resumes_the_replaced_effect` | Both play the replacement, never re-play the replaced value, then take exactly one terminal clear. |
| `Complete_source_sfx_stop_has_identical_direct_and_scoped_cost_on_both_targets` | Direct and scoped source compile to identical ROMs on both targets. |

Scope equality proves erasure, not runtime cleanup. Current complete bounds are
GB 40 T-cycles inactive / at most 320 active (including terminal `JP`) and NES
7 CPU cycles inactive / at most 85 active; neither includes later
`Audio.Update` playback. The GB bank restore and NES scheduling remain target
suite evidence, not an SDK inference.

## Frozen product replacement and successor

Freeze compiler/CLI artifacts and hashes before either run; clear imports and
use `--no-default-libraries`, explicit `--lib-path`, and `--sdk-plugin-path`.
V1 supplies the coherent external PRODUCT library plus PRODUCT DLL: its source
extern/manifest/policy close id/descriptor are all
`RetroSharp.Portable2D.SfxStop`. Unchanged consumer source compiles for GB/NES
and matches this baseline. V2 changes only that PRODUCT library plus DLL to
remove the stop descriptor/port (and its corresponding manifest/policy close
identity); unchanged consumer source rejects during plugin/capability preflight
before ROM. Compiler hashes, CLI, consumer source and all non-product inputs
remain byte-identical. Arity, return-kind, effect-channel, duplicate close id
and port-forgery controls also reject before hook dispatch.

#808 owns the immutable
descriptor/capability and bounded optional audio port; coherent V1 product;
exact statement preflight walker and `Audio.Require(StopSoundEffect)` proof;
legacy/hook output comparison; and then the built-in removal above. It preserves
empty/no-SFX source, deterministic unsupported diagnostics, direct branches and
fixed storage. It excludes resource factories, music policy/runtime, generic
lifecycle work, SDK AST/raw emitters and target ABI changes.
