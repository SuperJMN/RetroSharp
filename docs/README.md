# RetroSharp documentation

RetroSharp is a C#-inspired language and a zero-cost 2D SDK that compile
directly to Game Boy, NES, Master System, Game Gear and Mega Drive cartridges. This
directory is the public, GitHub-native documentation home.

**New to RetroSharp?** Follow [Getting started](GettingStarted.md), then keep the
[language reference](LanguageReference.md) and
[Portable2D SDK reference](Portable2DSdk.md) open while editing your game.

With only the CLI installed, `retrosharp guide` prints the game-maker guides
below (getting started, language, SDK, examples) without this repository.

## Learning path

1. [Project overview](ProjectOverview.md) — what the language, SDK, and targets
   are responsible for.
2. [Getting started](GettingStarted.md) — install the CLI, create a game, and
   build `.gb` and `.nes` ROMs.
3. [Language reference](LanguageReference.md) — everyday syntax, types,
   operators, control flow, functions, arrays, and zero-cost aggregates.
4. [Portable2D SDK reference](Portable2DSdk.md) — frames, input, scenes,
   cameras, sprites, animation, audio, actors, projectiles, effects, and HUD, a
   page per topic.
5. [Samples](../samples/README.md) — runnable source organized by feature and
   implementation layer.

For the full language design and detailed lowering rules, see the
[language specification](RetroSharp.Language.md). It is the deeper authority
behind the shorter programming reference.

## Find a topic

| I want to... | Start here |
| --- | --- |
| Install the tool and create a project | [Getting started](GettingStarted.md#install-retrosharp) |
| Understand a project manifest | [Getting started: project anatomy](GettingStarted.md#project-anatomy) |
| Look up types, variables, operators, or loops | [Language reference](LanguageReference.md) |
| Organize source across files and namespaces | [Language reference: source organization](LanguageReference.md#source-organization) |
| Run a stable frame and input loop | [Portable2D: first frame loop](Portable2DSdk.md#first-frame-loop) |
| Read buttons and button edges | [Portable2D: frame and input](Portable2DInput.md#frame-and-input) |
| Load a Tiled scene or query collision | [Portable2D: scene data and collision](Portable2DScenes.md#scene-data-and-collision) |
| Follow a player with the camera | [Portable2D: palettes and camera](Portable2DCamera.md#palettes-and-camera) |
| Declare and draw sprites or animation | [Portable2D: logical sprites and animation](Portable2DSprites.md#logical-sprites-and-animation) |
| Play music or sound effects | [Portable2D: audio](Portable2DInput.md#audio) |
| Add enemies | [Portable2D: game-owned actors](Portable2DActors.md#game-owned-actors-actorslots) |
| Add bullets or visual effects | [Portable2D: shots and effects](Portable2DActors.md#shots-and-effects) |
| Show text, a HUD or a dialogue box | [Portable2D: text and HUD](Portable2DText.md) |
| Check a console's limits | [Portable2D: limits per target](Portable2DLimits.md), then the [target reference](#target-reference) |
| Author a reusable source library or SDK | [SDK authoring](SdkAuthoring.md) |
| Get highlighting, diagnostics, completion and code navigation in VS Code, Claude Code or another LSP client | [Language server](LanguageServer.md) |
| Check or draw a character's Aseprite file without building a game | [Checking character art](CharacterArtTool.md) |
| Play the running game and read its state from an AI agent | [Playing and debugging at runtime](RuntimeDebugging.md) |

## Target reference

Portable code is accepted only when the selected target supports the requested
feature and budget. Use the shared SDK reference first, then consult the target
page when a diagnostic or hardware limit is target-specific.

- [Game Boy target](GameBoyTarget.md)
- [NES target](NesTarget.md)
- [Master System and Game Gear target](MasterSystemTarget.md)
- [Mega Drive target](MegaDriveTarget.md)
- [16-bit world coordinates and collision](WorldCoordinateCollisionContract.md)
- [`WorldPack` format](WorldPackFormatV1.md)
- [Scene activation](SceneActivation.md)
- [Resource declarations](ResourceDeclarationContract.md)

## Tooling and extension points

- [Standalone CLI packages](StandaloneCli.md)
- [Language server, VS Code extension and Claude Code plugin](LanguageServer.md)
- [Playing and debugging at runtime with `retrodebug`](RuntimeDebugging.md)
- [SDK authoring and local consumption](SdkAuthoring.md)
- [SDK architecture](SdkArchitecture.md)
- [SDK plugin boundary](SdkPluginBoundary.md)
- [Portable2D internals](Portable2DInternals.md)
- [Game Boy runner debugging](GameBoyRunnerDebugging.md)

## Architecture and contributing

- [Architecture overview](ArchitectureOverview.md)
- [Generated CPU-work contract](GeneratedCodeCpuWorkContract.md)
- [`inline` code-generation promise](InlineCodegenPromise.md)
- [Functional ROM acceptance](FunctionalRomAcceptance.md)
- [Domain glossary](Glossary.md)
- [Contributing](../CONTRIBUTING.md)

Completed roadmaps, investigations, and acceptance records live under
[`docs/history`](history/README.md). They provide provenance, but current source,
the references above, and executable tests define current behavior.
