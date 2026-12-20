# Historical documents

Status: background only. Last updated: 2026-09-20.

These documents are completed execution records, closed-issue narratives, and
per-issue acceptance snapshots. They are preserved for design history and
provenance. Issue and pull request numbers here refer to the original tracker.
These documents are **not** active dispatch contracts: never infer current
status, supported behavior, or an open task from anything here. For live
routing, use `../AgentContext.md`; for current target behavior, use the active
target and SDK documents under `../`.

## Completed epic roadmaps

- [`ArchitectureRoadmap.md`](ArchitectureRoadmap.md): completed `AR-x.y` architecture iterations and task cards.
- [`ActorFrameworkRoadmap.md`](ActorFrameworkRoadmap.md): completed Actor Framework branch plan and AF-5 follow-ups.
- [`GeneratedCodePerformanceRoadmap.md`](GeneratedCodePerformanceRoadmap.md): completed Actor Framework code-generation and CPU-work reporting epic.
- [`LargeWorldsRoadmap.md`](LargeWorldsRoadmap.md): completed packed-worlds, 16-bit addressing, banking, and streaming epic.
- [`NesFrameSchedulingRoadmap.md`](NesFrameSchedulingRoadmap.md): NES physical-frame scheduling record for closed issue #410.
- [`CameraVerticalScrollRoadmap.md`](CameraVerticalScrollRoadmap.md): completed AR-5 vertical-scroll execution plan.
- [`NesFreeScrollRoadmap.md`](NesFreeScrollRoadmap.md): completed NES four-screen free-scroll and large-level plan.
- [`FrameLocalSpriteCompositionRoadmap.md`](FrameLocalSpriteCompositionRoadmap.md): completed frame-local metasprite composition epic.

## Completed SDK extraction

- [`portable2d-extraction/`](portable2d-extraction/README.md): qualification reports, migration notes, and final residual audits from the completed Portable2D extraction epic.

## Large-worlds stage-1 baselines

- [`LargeWorldsStage1Baseline.md`](LargeWorldsStage1Baseline.md): historical `stage1` baseline, resolved by LW-3.5.
- [`LargeWorldsStage1Checkpoint.md`](LargeWorldsStage1Checkpoint.md): joint LW-3.5 acceptance checkpoint.

## Per-issue acceptance records

- [`SimpleSampleFunctionalAcceptance.md`](SimpleSampleFunctionalAcceptance.md): CSL-3 / #338 canonical sample acceptance.
- [`PackedTiledFunctionalAcceptance.md`](PackedTiledFunctionalAcceptance.md): RPH-3.5 / #339 packed Tiled and horizontal #335 acceptance.
- [`ActorProjectileFunctionalAcceptance.md`](ActorProjectileFunctionalAcceptance.md): CSL-6 / #341 actor and projectile sprite-integrity acceptance.
- [`AudioMixedLoadFunctionalAcceptance.md`](AudioMixedLoadFunctionalAcceptance.md): CSL-5 / #340 mixed audio-load acceptance.
- [`PlatformerLandingFunctionalAcceptance.md`](PlatformerLandingFunctionalAcceptance.md): CSL-7 / #342 platformer landing/reset acceptance.
- [`RunnerLandingAcceptance.md`](RunnerLandingAcceptance.md): issue #319 runner landing/jump acceptance and one-way-platform revision.
- [`GameBoyPackedCameraCadenceAcceptance.md`](GameBoyPackedCameraCadenceAcceptance.md): issue #332 Game Boy packed-camera cadence evidence.
- [`GameBoyRunnerCadenceAcceptance.md`](GameBoyRunnerCadenceAcceptance.md): issues #353 and #406 Game Boy runner cadence evidence.
- [`NesMapper0PackedCameraAcceptance.md`](NesMapper0PackedCameraAcceptance.md): issue #331 NES mapper-0 packed-camera evidence.
- [`NesRunnerCadenceAcceptance.md`](NesRunnerCadenceAcceptance.md): issue #321 NES runner cadence evidence.
- [`NesRunnerPowerOnRamAcceptance.md`](NesRunnerPowerOnRamAcceptance.md): issue #326 NES power-on RAM evidence.
- [`NesRunnerVisualParityAcceptance.md`](NesRunnerVisualParityAcceptance.md): closed issue #327 NES visual-parity forensic capture.
- [`GameBoyRunnerObserverFidelity.md`](GameBoyRunnerObserverFidelity.md): RPH-6.2/6.2a/6.3 runner joint-load observer-fidelity forensic record (`NOT_REPRODUCED`).

## Retired subsystem

- [`LegacyZ80Compiler.md`](LegacyZ80Compiler.md): retired Z80 compiler path, recovery commit, and fork provenance.

## Completed design records

- [`CompileTimeOperandIntrinsics.md`](CompileTimeOperandIntrinsics.md): implemented SAL-8 descriptor-role migration.
- [`GameBoyApuTraceFormatV2.md`](GameBoyApuTraceFormatV2.md): design study and delivery record for the implemented binary Game Boy APU trace format.
- [`NesCameraLeadDesignRecord.md`](NesCameraLeadDesignRecord.md): measurements, budget and per-step results behind ADR 0015's NES camera lead.

## Agent process history

- [`AgentExecutionPostmortem.md`](AgentExecutionPostmortem.md): historical RPH-6 investigation and the rigid execution rules adopted during it; not current agent guidance.

## Target milestones

- [`GameBoyTargetMilestones.md`](GameBoyTargetMilestones.md): completed Game Boy short-term checklist, dated progress snapshots, and closed framework backlog. Current subset lives in [`../GameBoyTarget.md`](../GameBoyTarget.md).
