# Portable2D music-operation qualification (#814)

Status: qualified at `origin/master` `0fe320a747718bed77f14f83096e906d67bcd469` (2026-09-08), replacing the obsolete `4bb2550` baseline. This is qualification/evidence only: it changes no production audio path or resource factory.

## Decision

Select **`Music.Play(MusicAsset)` only**, not an inseparable pair. It has one compile-time canonical `music_asset` handle, already materialized through #828's PRODUCT MusicAsset interpretation boundary, and no runtime operand. GB/NES alone translate that handle into target stream pointer, bank selection and APU state.

`Music.Stop` stays built-in. Generic persistent-effect metadata and `SdkRequirementLifetimeAnalyzer` keep start/stop order, scoped entry restoration, diagnostics and erasure. This is a supported split: #809 externalized `Sfx.Stop` while related audio calls stayed built-in. A Music.Play descriptor therefore has no authority to close music or prove lifetime containment.

| Unit cut | Coupling | Result |
| --- | --- | --- |
| `Music.Play` | one MusicAsset handle; existing target music terminal | **selected** |
| `Music.Stop` | binding-free persistent close and generic lifetime proof | built-in |
| `Sfx.Play` | built-in SfxAsset plus `sfx.active` replacement policy/stream | excluded |
| `Audio.Init`/`Update` | shared music/SFX reset and target tick engine | excluded |

Sfx.Play has no PRODUCT SfxAsset interpretation seam and opens the separate replaceable SFX obligation. The Sfx.Stop port is a close terminal, not an SFX factory/start port. Init/update would expose lifecycle IR, cursors, cadence and APU work; all remain target-private.

## Exact path and successor boundary

`music.rcs` maps `Music.Play` to `music_play`; the Portable2D manifest marks it persistent-start (`theme -> music_asset`). The binder supplies canonical identity and the lifetime analyzer owns control flow/effects. `SdkAudioOperationCollector` currently creates `SdkAudioOperation.PlayMusic`, its validator checks BGM capability, GB lowers it through the audio stream/helpers, and NES dispatches it directly.

The successor removes only PlayMusic's record, collector/validator branch, GB/NES target descriptors and `TargetIntrinsicOperation.PlayMusic` dispatch. It retains Music.Stop, generic lifetime proof, MusicAsset materializers, Audio.Init/Update, SFX and target `EmitPlayMusic` terminals.

## Parser-free contract and GB bank route

```text
SdkPluginMusicPlayOperationDescriptor(string OperationId, string ResourceId, string CapabilityId)
SdkPluginMusicPlayTargetPort(Action<string> emitPlayMusic, bool supportsMusicPlay)
```

V1 fixes `ResourceId` to `music_asset`, has one AssetRef and no runtime operand. The host resolves and validates the exact persistent-start descriptor/capability before ROM construction, then passes only the handle symbol. PRODUCT receives no AST, compiler callback, stream, analyzer graph, arbitrary emitter, bytes, bank, APU/channel state or runtime buffer.

GB's target adapter must plan plugin AssetRef calls, as it already does for `Sprite.Draw`. For a program-tail/banked call it records the handle, emits `CALL MusicPlayHelperLabel(handle)`, and the target-owned helper calls existing `EmitPlayMusic`, `EmitRestoreProgramTailBank()`, then `RET`. The direct route invokes that terminal and restores the tail bank itself. This preserves helper planning/bank restoration without widening the port. NES resolves the handle then calls existing `EmitMusicPlay`; MMC3 placement, pointers and APU stay target-owned.

Missing/duplicate descriptor, wrong AssetRef, forged effect/channel, missing play capability or missing play-port hook reject pre-ROM. Music.Stop is not part of these controls.

## Frozen causal baseline

`validation/fixtures/portable2d-music-operation-v1/src/main.rcs` explicitly composes Portable2D and executes Init, Play, a Play replacement to a second asset, then built-in Stop. GB/NES tests run past stop and observe the first asset before a distinct second-asset write (GB `$FF12=$08` then `$FF1C=$00`; NES `$4017=$FF` then `$4017=$00`), inactive music, no unexpected reset and no unsafe VRAM/PPU/OAM writes. GB remains ROM-only with no bank writes; the two NES assets select banked music and the test observes R7 writes. Removing or not restarting the second Play therefore fails causally.

Complete bounds through nine ticks, including Init, both Plays, Stop and each Audio.Update, are **800,000 GB T-cycles** and **400,000 NES CPU cycles** (measured 357,367). Update is charged, not treated as zero. The older one-play witness remains 400,000 GB T-cycles / 300,000 NES CPU cycles through three ticks.

## Frozen V1/V2 and successor

Freeze compiler/CLI PE metadata, source, fixture and adapters; use `--no-default-libraries`, explicit `--lib-path` and `--sdk-plugin-path`. V1 supplies the external source/descriptor and one music-play port. Each V2 changes one PRODUCT fact only: omit the descriptor, omit the required capability, or omit the play-port hook. Each fails at preflight before ROM. A forged AssetRef/effect field is a separate one-field pre-hook negative. MusicAsset, Music.Stop, compiler and target inputs are fixed.

Graduated successor: #830, externalizing only Music.Play's descriptor and bounded port. It is blocked by landed #828 and excludes SFX, Music.Stop, Audio.Init/Update, factories, runtime and ABI.
