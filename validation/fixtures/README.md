# Validation Fixtures

Fixtures in this directory are versioned inputs for stable compiler, linker,
WorldPack, banking, profile, offset, and budget contracts. They are independent
of playable samples and should change only when the contract they represent is
intentionally revised.

`full-stage1-v1` freezes the stage 1 TMX, TSX, PNG, and a minimal Portable2D
link program that were current when the fixture was created. Tests that need a
complete stage use this copy.

`emberwick-v1` freezes the Power Glove snapshot of Emberwick for tests that
compile and play the full adventure. Both fixtures use the repository's
[original test media](../../tools/assets/README.md).

`nes-code-banking-v1` freezes a compact but linker-large NES program together
with a small Tiled scene and pinned music. It is the stable canary for automatic
program R6 allocation, cross-bank control flow, WorldPack-first ownership, and
R7/fixed-runtime coexistence.

`nes-prg-board-escalation-v1` freezes an NES program whose gameplay stream
cannot fit the 64 KiB R6 pool. It is the stable canary for MMC3 PRG board
selection: the linker must escalate to the next larger board, keep the bank
roles unchanged, and still boot and tick safely.

`nes-oam-dma-v1` freezes a packed MMC3 NES scene with a static WorldPack commit
and one-vs-sixty retained hardware sprite publications. It is the stable budget
fixture for proving OAM publication cost stays flat as sprite count changes.

`world-activation-gb-v1` is the actor-free Game Boy Stage1 -> Stage2 -> Stage1
acceptance harness. Its scenes deliberately disagree in visuals, collision,
camera bounds, and native animation state so stale or collapsed activation is
observable in a fresh ROM.

`requirement-lifetimes-gb-physical-v1` holds the Game Boy
Home -> StageA -> Home -> StageB -> Home scene-activation tracer
(`src/scope-free.rcs`) and its assets.

`requirement-lifetimes-nes-capability-v1` holds local Tiled and image assets
reused by NES/Game Boy scene tests.

`portable2d-input-poll-v1` freezes an unpacked target-neutral `Input.Poll`
program used by Game Boy and NES CPU-harness tests plus a NES packed-camera
variant that reuses `full-stage1-v1` assets. The consumers explicitly pass the
local Portable2D package, apply causal button sequences, and observe input
state, stable/max-retry snapshots, bounded cost, and the absence of video,
OAM/DMA, or audio effects. After #768, the explicit registry contains only the
supplied Portable2D package; default discovery is not involved.

`portable2d-sprite-asset-v1` freezes a target-neutral `SpriteAsset` declaration,
dimension query (`Sprite.Width`), and stable draw program used by Game Boy and
NES baseline tests. The consumers explicitly pass the local Portable2D package,
confirm the width query result, observe materialized OAM DMA coordinates on both
targets, and enforce zero unsafe VRAM/PPU or OAM writes.

Normal runner edits never update fixtures or baselines. Add a new versioned
fixture when a contract needs a materially different stable input; do not
silently replace an existing version.
