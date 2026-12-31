# Agent Context

This routes a task that needs architecture, acceptance or ownership context
beyond `AGENTS.md` and the current source to the document that owns it. To
find the code of a feature, search as `docs/AgentWorkflow.md` says.

## Authority

The live user specification or issue owns task scope. `AGENTS.md` owns
repository invariants; current source and executable tests own implemented
behavior; the routed document owns its subject. Historical documents and
roadmap checkboxes never establish current issue status.

Most issue and pull request numbers in the documents, code comments and tests
belong to the project's previous, private tracker: here they do not resolve, or
name something else. Read what the text beside a number says, not the number.

## Route By Task

Start with the closest owner below. Follow another document only when the task
genuinely crosses that boundary.

| Task | Owner |
| --- | --- |
| Agent workflow: claiming, tests, gameplay, new targets, navigation, reporting | `docs/AgentWorkflow.md` |
| Layer ownership or validation placement | `docs/ArchitectureOverview.md` |
| Language subset | `docs/RetroSharp.Language.md` |
| `inline` code-generation contract | `docs/InlineCodegenPromise.md` |
| Portable 2D public surface | `docs/Portable2DSdk.md`, the index of a page per topic (`docs/Portable2D*.md`) |
| How Portable2D's calls compile and what they cost | `docs/Portable2DInternals.md` |
| Multiple scenes and activation | `docs/SceneActivation.md` |
| Frontend preparation, Actor lowering, or SDK lowering | `docs/SdkArchitecture.md` |
| Parser-free SDK compiler model or dependency seam | `docs/SdkArchitecture.md` |
| Adding a portable SDK 2D operation | `docs/SdkArchitecture.md` ("Adding a portable SDK 2D operation") |
| SDK plugin distribution and NuGet packaging | `docs/adr/0002-sdk-plugin-distribution-nuget.md` |
| Standalone CLI installation, game templates, `retrosharp guide`, and SDK-free builds | `docs/StandaloneCli.md` |
| Language server, `retrosharp check`, the VS Code extension, and the Claude Code plugin | `docs/LanguageServer.md` |
| Inspecting, checking, comparing and drawing a character's Aseprite file without a game (`retrosharp-art`) | `docs/CharacterArtTool.md` |
| Playing and debugging the running game with `retrodebug` (`retrosharp guide debug`) | `docs/RuntimeDebugging.md` |
| Running and configuring the `RetroSharp.AI` stdio MCP server (`retrosharp-ai-mcp`) | `docs/AIMcpServer.md` |
| Checking an interaction scenario frame by frame, with the AI host attached (`RetroSharp.Timeline`) | `docs/Timeline.md` |
| Running and configuring the `RetroSharp.AI` automatic companion, the runner (`retrosharp-ai-runner`) | `docs/AIRunner.md` |
| Measuring what the companion answers about the screen with a real model (`RetroSharp.AI.Measure`) | `docs/AIRunner.md` "Measuring the talk's view" |
| Connecting Claude Code or Codex to a console of the `RetroSharp.AI` service as its companion | `docs/AICompanionClients.md` |
| The `RetroSharp.AI` service and companions in Kubernetes: the container image and the manifests (`deploy/ai/`) | `docs/AIKubernetes.md` |
| External SDK authoring, dependency commands and local overrides | `docs/SdkAuthoring.md` |
| SDK plugin ABI compatibility policy and binary surface | `docs/adr/0003-sdk-plugin-abi-compatibility-policy.md` |
| Color contract, palette declarations, and target color capabilities | `docs/adr/0005-color-from-art-and-color-capabilities.md` |
| Cross-target VGM audio fallback and conversion by `SoulConverter` | `docs/adr/0006-master-system-audio-transcoding.md` |
| Master System large scenes: uncompressed columns and flag rows split across banks instead of WorldPack | `docs/adr/0007-master-system-large-worlds-uncompressed-banks.md` |
| Master System `Button.Select`: reads as never held, with a warning | `docs/adr/0008-master-system-select-reads-as-never-held.md` |
| Master System art without an `sms` variant: NES, then Game Boy variant | `docs/adr/0010-master-system-art-falls-back-to-nes-then-game-boy.md` |
| Master System / Game Gear sprite art past the 192-tile pattern table: per-actor double-buffered VBlank paged sprites (superseding ADR 0011) | `docs/MasterSystemTarget.md` ("Paged Sprite Assets") and `docs/adr/0011-master-system-streams-sprite-tiles-past-the-pattern-table.md` |
| Master System background cells showing sprite asset tiles (tiles from 6, NES numbering) | `docs/adr/0012-master-system-sprite-tiles-as-background.md` |
| Game Gear as a profile of the Master System target (`gg`, 160x144 window, 12-bit colour, Start on port `$00`) | `docs/adr/0013-game-gear-is-a-profile-of-the-master-system-target.md` |
| Extensible actor model: game-owned behavior through `IActor`, SDK-owned lifecycle, banded draws in loops | `docs/adr/0014-games-own-actor-behavior-and-the-sdk-owns-its-lifecycle.md` |
| Camera columns written ahead into the off-screen ring, the camera kept inside the written window, and the maximum camera speed per target | `docs/adr/0015-camera-moves-only-over-columns-written-ahead.md` |
| How the Game Boy packed camera shares each vertical blank (the 4-pixel guarantee, one routine in one order, animation tile by tile, measured prices) | `docs/adr/0017-game-boy-shares-each-vblank-in-one-order.md` |
| Where the packed camera's window, lead, stop and invalidation policy live for Game Boy and NES, with the census and the migration order | `docs/adr/0018-packed-camera-policy-once-for-game-boy-and-nes.md` |
| Compile-time resource declarations | `docs/ResourceDeclarationContract.md` |
| Current Mega Drive support | `docs/MegaDriveTarget.md` |
| Current Game Boy support | `docs/GameBoyTarget.md` |
| Current NES support | `docs/NesTarget.md` |
| Current Master System and Game Gear support | `docs/MasterSystemTarget.md` |
| Z80-family code generation shared by Game Boy and Master System | `docs/adr/0004-shared-z80-family-codegen.md` |
| Where an SDK operation's semantics, emission and hardware work live: plans once in the SDK, one emitter per CPU family, primitives per machine | `docs/adr/0016-sdk-semantics-once-emission-per-cpu-family.md` |
| The three layers (the language, targets that offer hardware work named as hardware, SDK libraries over it), and no hardware access in the language | `docs/adr/0019-three-layers-targets-offer-hardware-work.md` |
| Runner source, map, assets, or frame loop | `benchmarks/runner/README.md` |
| Game Boy runner reproduction or physical debugging | `docs/GameBoyRunnerDebugging.md` |
| Sample and game classification | `samples/README.md`, `games/README.md`, and manifests |
| Functional cadence and transient observations | `docs/FunctionalRomAcceptance.md` |
| Generated-code CPU work | `docs/GeneratedCodeCpuWorkContract.md` |
| Frozen benchmarks: frame budget of the reference games, baselines, migrating a copy | `docs/workflow/Gameplay.md` ("Benchmarks") and `benchmarks/README.md` |
| Game Boy data banking | `docs/GameBoyBankingRoadmap.md` |
| NES large scenes and data banking | `docs/NesLargeWorldsCartridgeProfile.md` |
| NES executable code banking | `docs/NesCodeBankingV1.md` |
| Completed work or forensic records | `docs/history/README.md` |

## Navigation Invariants

- Source-package dot calls such as `Video.Init()` and
  `Camera.SetPosition(...)` are static grouping syntax, not object dispatch.
- `ILanguageFrontend` owns the two target-neutral language phases and their
  postconditions. `TargetFrontendPreparation.Prepare(...)` owns only the ordered
  orchestration around those phases and the SDK. Target adapters provide
  capabilities, assets, resources, and final target-program construction.
- Portable2D plans sprite draws, camera, collision and tile changes in
  `RetroSharp.Sdk.Portable2D` and lowers them in its machine extensions.
  Game-owned actors (`ActorSlots`) are SDK source; their Tiled spawns
  (`Portable2DSpawns`) and game-defined Tiled triggers (`Portable2DTriggers`)
  are documents the Portable2D game analyzer generates. Asset selectors (`SceneAsset` and
  other resource-typed fields, locals and parameters) are lowered
  target-neutrally by `SdkResourceSelectorLowering` before the authored-program
  phase.
- Plugin authoring types live in the non-packable `RetroSharp.Sdk.Plugin.Abstractions`
  leaf, under `RetroSharp.Sdk.Plugin`. CompilerModel depends only on that contract
  and on Core, and owns the static registry and intrinsic adapter. The plugins
  (Portable2D, Platformer2D and AI) depend only on Plugin.Abstractions.
- Each target runtime-memory layout is authoritative. Physical frame policy is
  target-private; NES executable scheduling goes through
  `NesPhysicalFrameScheduler`.

ROM builders link and orchestrate output; they do not own runtime memory,
frontend stages, SDK emission, or frame scheduling.
