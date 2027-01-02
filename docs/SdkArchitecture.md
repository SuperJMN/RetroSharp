# RetroSharp SDK Architecture

This document names the current SDK boundary so the source-only package model
does not get confused with a compiler plugin system. It describes the code as it
is; where the layers are going is
[ADR 0019](adr/0019-three-layers-targets-offer-hardware-work.md).

The accepted type-first source contract, package metadata roles, shared binding
seam, legacy coexistence, and cross-target canary for compile-time resources are
defined in [`ResourceDeclarationContract.md`](ResourceDeclarationContract.md).

## Pieces

The compiler is one piece and each library under `sdk/` another, a package a
game declares (owner's decision, 19 Nov 2026). A library does not travel
inside the compiler or its distributable to solve where it is found;
Portable2D inside the CLI's distributable is the exception, not the model.

| Piece | Path | Role |
| --- | --- | --- |
| Public portable package | `sdk/RetroSharp.Portable2D` | The built-in source package, paired with the Portable2D plugin that adds facades of its own, loaded by manifests, `import RetroSharp.Portable2D;`, and the same package resolver used for external libraries. |
| Shared language primitives | `src/RetroSharp.Core` | Target-neutral language values and helpers shared by Parser, the language frontend, and target compilers. It does not own SDK compiler semantics. |
| Language frontend | `src/RetroSharp.Language.Frontend` | Target-neutral validation, specialization, normalization, and erasure over the canonical Parser AST, exposed through `ILanguageFrontend`. |
| SDK frontend | `src/RetroSharp.Sdk.Frontend` | Import resolution, source package loading, the composition of the author's files and the libraries in their namespaces, public facade lowering, resource declaration discovery and binding, the plugins' program analyses, and the target constants a library publishes (`TargetConstants`, over the library's table): the stages a library's frontend composes, as public members. No project of it references a library's assembly. |
| Portable2D compile-time assembly | `src/RetroSharp.Sdk.Portable2D` | `TargetFrontendPreparation` composes the generic stages. `Portable2DResources` binds declarations by id. `Portable2DAnalysis` walks calls, including draws in loops and shared bodies. `Portable2DChecks` validates the typed plans and frame budgets. Static setup, Tiled, packed maps, sprite sheets and audio import belong here. |
| Bundled SDK | `src/RetroSharp.Sdk.Bundle` | Selects the frontend and machine extensions for the CLI's resolved plugin registry and builds the Game Boy and NES world budget reports. |
| Portable2D plugin | `src/RetroSharp.Sdk.Plugins.Portable2D` | The descriptor paired with the source package: its operation and resource descriptors, validators, per-target hooks, program analyzers and the documents they generate. It references only Plugin.Abstractions. |
| Portable2D per-target lowering | `src/RetroSharp.Sdk.Portable2D.Z80Family`, `src/RetroSharp.Sdk.Portable2D.GameBoy`, `src/RetroSharp.Sdk.Portable2D.MasterSystem`, `src/RetroSharp.Sdk.Portable2D.NES`, `src/RetroSharp.Sdk.Portable2D.MegaDrive` | Portable2D's machine-lowering assemblies (roadmap #3341 stage D), targeting the library-neutral extension seams exposed by `RetroSharp.Z80Family`, `RetroSharp.GameBoy`, `RetroSharp.MasterSystem`, `RetroSharp.NES` and `RetroSharp.MegaDrive`. Wired by `RetroSharp.Sdk.Bundle` beside `Portable2DPlugin`; `CompilerModelArchitectureTests` forbids any target, language compiler, or SDK host project from referencing them, and forbids `RetroSharp.Sdk.Portable2D.NES` from referencing `RetroSharp.Z80Family` (ADR 0016 D3.4). |
| Character art tool | `src/RetroSharp.Art` | .NET 10 `PackAsTool` command line (`retrosharp-art`) that answers about a character's Aseprite file in JSON and pictures, over the reader and checks of `RetroSharp.Sdk.Portable2D`, its only project reference (`docs/CharacterArtTool.md`). No project of the compiler references it. |
| Optional AI package & plugin | `sdk/RetroSharp.AI`, `src/RetroSharp.Sdk.Plugins.AI` | Optional zero-hidden-cost AI SDK source package and compiler plugin (`AI.Expose`, `IAIActor`, `AI.Poll`, `AI.Emit`, `AI.Describe`/`AI.DescribeFile`, SPSC mailbox codegen, and the game's catalog, `<rom-file-name>.ai-catalog`, whose bundle holds its manifest `game.ai.json`). The plugin references only Plugin.Abstractions and has zero references from compiler, language, target, or CLI projects. |
| AI Host core library | `src/RetroSharp.AI.Host` | Standalone .NET 10 host library (`AIManifestLoader`, `IEmulatorMemoryTransport`, `IEmulatorConnection`, `RetroArchUdpConnection`, `HeadlessEmulatorTransport`, `HeadlessMachine`, `AIGameBundle`, `AIGameCatalog`, `AIConsole`, `FrameSteppingClock`, `AIGameSession`, `AIStateReader`, `AITextFormatter`, `TiledWorldSummarizer`, `EpisodicMemoryStore`, `AIHostRuntime`, `AIToolCatalog`, `AIToolExecutor`, `AIHostBootstrap`) driving any cartridge by its game bundle with zero references to compiler, target, CLI, or SDK plugin assemblies. |
| AI MCP server | `src/RetroSharp.AI.Mcp` | Standalone .NET 10 `PackAsTool` MCP server (`retrosharp-ai-mcp`) built on `RetroSharp.AI.Host` that dynamically exposes the resources of a game's `game.ai.json`, actor tools, UI dialogue/bark tools, event waiting and episodic memory, scoped by actor role, over stdio for one console and, as a service of several consoles, over HTTP behind a bearer token (`docs/AIMcpServer.md`). References only `RetroSharp.AI.Host`, and the ASP.NET Core shared framework for its HTTP listener. |
| AI standalone runner | `src/RetroSharp.AI.Runner` | .NET 10 `PackAsTool` automatic companion (`retrosharp-ai-runner`): an MCP client of one console's server, a local `retrosharp-ai-mcp` it starts over stdio or the service's endpoint over HTTP, with HTTP/JSON drivers for Gemini, Anthropic Claude, OpenAI-compatible endpoints, and Ollama, plus `WaitingAI` fallback guardrails (`docs/AIRunner.md`). References no project. |
| AI scenario timeline | `src/RetroSharp.Timeline` | Unpackaged .NET 10 tool that runs a ROM headless on its target's test machine (Game Boy, Master System, Game Gear) with `RetroSharp.AI.Host` attached through `HeadlessEmulatorTransport` and `FrameSteppingClock`, plays an input timeline and host tool calls, and prints each frame's changes (typed fields, dialogue rows, watched symbols, the ROM's events and the host's observations, unsafe video writes, resets) between the host's trace lines (`docs/Timeline.md`). |
| AI measurement | `src/RetroSharp.AI.Measure` | Unpackaged .NET 10 tool that runs a Game Boy ROM headless on `GameBoyTestCpu` behind the service (`AIConsole`, `McpHttpServer`) and plays it with the runner's `AutonomousGameRunner` and a real model: at each scene of a game's scenes file the hero is put at a place, the player talks to the companion and types a question, and it prints the replies, the time to each, the model's calls, looks and input tokens (`docs/AIRunner.md` "Measuring the talk's view"). |
| Plugin authoring contract | `src/RetroSharp.Sdk.Plugin.Abstractions` | Packable leaf assembly in the `RetroSharp.Sdk.Plugin` namespace: immutable plugin descriptors, operand values, validation and lowering contexts, asset-importer input/results, and the minimal emitter. A resource declaration in it is library-neutral: id, factory, forms, statement or block-local, consumed resources (`docs/SdkPluginBoundary.md`, "Descriptor Shape"). It references no RetroSharp project. |
| Internal SDK compiler model | `src/RetroSharp.Sdk.CompilerModel` | Non-packable assembly containing the SDK host's parser-free carrier: target capabilities, resource contracts and descriptors, intrinsic descriptors (`TargetIntrinsicCatalog`), the word and byte expressions, target-neutral asset/resource types, and the reports. It owns static plugin registration, target support, and the adapter from plugin contracts to intrinsic types. Its RetroSharp project references are Core and Plugin.Abstractions; it owns no syntax walk or inference policy. |
| Z80-family codegen | `src/RetroSharp.Z80Family` | SM83 and Z80 instruction encoding, banking, storage and language lowering. Shared library emitters live in `RetroSharp.Sdk.Portable2D.Z80Family`. |
| Targets | `src/RetroSharp.GameBoy`, `src/RetroSharp.NES`, `src/RetroSharp.MasterSystem` (with the Game Gear as its profile) and `src/RetroSharp.MegaDrive` | Target descriptors, physical intrinsics, hardware services, runtime emission and ROM builders. The library's machine extensions reference these targets and lower library operations. |

`RetroSharp.Sdk.CompilerModel` is intentionally not the public SDK package. It
is an internal, non-packable assembly shared by targets, the SDK frontend, and
the CLI. Plugin implementations reference only Plugin.Abstractions. The
compiler model and Portable2D's compile-time assembly each declare their types
in a namespace of their own: `RetroSharp.Sdk.CompilerModel`, and
`RetroSharp.Sdk.Portable2D` with
`RetroSharp.Sdk.Portable2D.Tiled` for the Tiled reader. The model can describe portable
operations and validate target capabilities, but it does not contain the public
facade source for static classes such as `Video`, `Input`, `Camera`, `Sprite`, or
`Scene`.

## Frontend Preparation Boundary

The build executor and test hosts supply an `ITargetFrontend` with the machine
extensions, even for programs without any extension. A `FrontendRequest` carries
the source, capabilities, intrinsics, inline costs, project inputs and warning
callback. `RetroSharp.Sdk.Bundle` pairs each target's extensions with its frontend:
`Portable2DFrontend.Instance`, or on the Mega Drive one that knows which Tiled layers
the console moves at their own speed (`LayerConsole`). Static drawing takes
effect at boot. `Video.Present()` needs no target policy or emitted code.

The compiler sees only `IFrontendProgram`. It passes the resolved index, call
cycles, room and ROM table names to `PlanSharedBodies`. The library makes
the sharing decision. `SharedBodyCompilation` in the host retries on storage
capacity errors and formats the decisions for the report. When locals
overflow with space left in the second region it first tries placing
shared parameter and result slots there. Game Boy and Sega
substitute battery size before materializing extensions. NES reuses a plan
only for the same resolved index, room and call cost. No target assembly has
friend access to the library.

`TargetFrontendPreparation`, in Portable2D's compile-time assembly `RetroSharp.Sdk.Portable2D`, is the single owner of
the ordered cross-layer preparation sequence. It applies one plugin
registry to the target intrinsic, library, and resource registries, then reads
the author's text once (reporting its syntax errors), then runs the
source-package merge (which resolves each file's imports and parses the files into one program,
keeping the author's tree),
target selection, viewport injection, `ILanguageFrontend.PrepareAuthoredProgram`, resource binding,
source-package facade lowering, and
`ILanguageFrontend.FinalizeGeneratedProgram` in that order. The language interface
hides the individual generic/interface/union/local/effect/helper passes while its two
named results state the concrete authored and target-ready postconditions. Generic
templates and static interfaces are erased before resource and SDK collectors can
require concrete layout or callable identities; the SDK frontend and targets never
receive generic metadata/dictionaries/slots, an interface runtime, or a
generic/interface ABI.

Portable2D's optional managed game lifecycle is SDK source: `Game.Run<T>` in
`game.rcs`, whose loop calls the services, extension points the plugin's
analyzer implements in generated documents. Right after the language's bind, the plugin's managed-game
analyzer reads the program view (`SdkPluginProgramAnalysis.View`): it walks the
runs the view gives from `Main` (`SdkPluginRun`, one per specialization the
language compiles), through external source packages, generic code and
interface-typed parameters (implicit type parameters), and reports each error at
the call that leaves the author's code.
Game.Run's service helpers are extension points (`[extension]`, see
`SdkPluginBoundary.md`), whose bodies are their defaults; the analyzer adds a
generated document that implements those a program needs. Portable2D uses this
to select audio init/service from reachable Play/Stop operations; unused services
keep their defaults, which introduce no runtime storage. The analyzer does not
enter the services' bodies, never an entire callback or a name prefix. Like
every extension point, the services are their library's: a call of one outside
the files of the Portable2D library, by any spelling, is RS1900 at the call
(`SdkExtensionPoints.RequireOwnLibrary`, on the bind's references). Flat source
packages join physical namespace composition as consumers, so resource calls
inside their helpers resolve the same SDK declarations as the importer.
The language sees
ordinary interfaces, receiver calls and fixed storage. The decision, physical
wait timeline and proof fixtures are in [`ManagedGameCycle.md`](ManagedGameCycle.md).
No `Game` policy or recognizer is added to the host frontend or parser.

A generated document that must clear storage of a type it does not name
writes the compiler's internal zero form,
the statement `__rs_zero(storage);`. It is no public syntax: Portable2D writes
it to empty an `ActorSlots` slot, of a single type or of a union, for
`pool.Retire`, Tiled spawns and the world-activation reset, and to clear a
small pool's spawn state at a scene activation. `PrepareAuthoredProgram` lowers it after
generic specialization and union lowering, on the composed program
(`StorageZeroLowerer`), into one store of the zero value per scalar in
declaration order: `false`, `(E)0` for an enum, `0` otherwise. It goes through
nested structs, library types included, through a union variable,
or a union field inside the cleared aggregate, by its payload bytes and tag,
and through a fixed-size array element by element; a union field cannot be
cleared on its own. A field it cannot clear is reported by the field and its
aggregate, as `Field 'p' of 'Drop' has type 'ptr<u8>'...`. Each
store reads the storage's indices again, so they must be constants or
variables outside it; the form used as a value, or an index the stores could
change, is reported, and an author cannot declare `__rs_zero`, whose prefix
the compiler and the SDK reserve (RS1014).

The resulting internal `PreparedTargetProgram` carries the validated lowered
program, one immutable `SdkProgramIndex` preflight, one parser-free
`SdkStaticSetupPlan`, together with the same effective intrinsics, resource
declarations, capabilities, and base directory used during preparation. The
index records a missing `Main` or duplicate function/enum/struct without
throwing; each target requires that preflight at its historical checkpoint.
The setup plan is built after `FinalizeGeneratedProgram` from the same
target-ready program that collectors and runtime emission consume. It has two
strict phases: typed resources in binder order, followed by legacy setup steps
in the existing direct-statement/helper-expansion order. Building it reports
the first setup call whose form is wrong, so a plan has no invalid step. The
argument counts of scene statements are judged earlier, before the analyzers,
so no check takes an incomplete scene call for a missing scene; a text sink's
calls, which the analyzers do not see, are judged with the plan.

Setup checks tile changes when binding their names and kinds. The walk of
the operations a target emits checks camera movement and tile queries.
Both use `SdkStaticSetupPlan.ShowsScene` and report a missing scene at the
resolved call. For a vertical repeat, targets use
`VerticalRepeatAt` to report an unsupported layout at the repeat declaration
or the strip. A request for the bottom of a repeating scene is an error at
the query itself.

The frame walk supplies the activation planner with the writes whose
arguments run. This includes queries inside `Tilemap.Set` without reserving
activation storage for a discarded write.

On every target, the frontend delivers the final
static setup, frame regions, residency and activation plans directly to the
library through `PreparedTargetProgram.PrepareExtensions` and
`IPortable2DPreparation`. The library repeats object placement
and operation collection for each layout attempt. It chooses the object
palette shades and publishes the window rows, map transfers and display
holds in the Game Boy background image. On Master System and Game Gear
the library uses the same HUD sprite reservation for placement, budgets,
emission and reports. The VDP receives the number of entries to keep.
On NES the library places the reachable draws in CHR and resolves their
palettes before substitution. Each choice of battery size and shared
bodies selects the emitted operations and cell writes together. The NES
uses the resulting row ranges for the MMC3 split and name-table transfers.
Without a library, each backend detects hardware queue use directly.

`SdkDirectCallTraversal` is the one direct-call walker shared by legacy handle
discovery and static setup planning. It intentionally visits only
`ExpressionStatementSyntax` over a `FunctionCall` in `Main` and directly expanded helpers;
it does not add branch, loop, switch, reachability, or general call-graph
analysis. Both consumers expand every non-extern helper; static setup also
stops at its leaf calls. The resource binder runs before the language frontend refuses
recursion, so the traversal skips a recursive call instead of walking it. `SdkCallReader` is the single parser-aware
neutral reader for arity, constants/casts/bools, identifiers,
strings, ranges, member names, and host path resolution. Static setup steps
contain none of those parser nodes.

Portable2D reads the resolved declaration's `ResourceId` directly.
`SdkStaticSetupPlan` distinguishes tile writes from fills and handles both
repeat axes. `SdkTextPrint` keeps the destination of each print. The
library's machine extensions apply the setup plan through
`ISdkStaticSetupTarget`.

For ownership changes, start in the compiled-symbol helpers in
`RetroSharp.Architecture.Tests`. Target SDK ownership
uses the same compiled-symbol and IL-call-edge guard: runtime compilers may
consume streams and route operations, but the lowerer must not call back into a
runtime compiler. Exact paths remain tests only when physical separation itself
is the contract. The physical contracts are the six documented Game Boy roots
and eight NES roots for layout, frame policy/execution, OAM publication,
runtime, stream, lowerer, and byte building; NES separates the validated
`NesFramePlan` and scheduler-owned `NesOamPublicationSchedule` from the
executable `NesPhysicalFrameScheduler`. Feature partial names are
deliberately rename-safe. Compiled owner types must be
declared in those roots and absent from `GameBoyRomBuilder.cs` or
`NesRomBuilder.cs`. Focused suites own ordinary target-lowering regressions by
locality and primary observable. Only intentional focused-frontend exceptions
need compiled `RetroSharp.TestOwnership` metadata; executable-member enumeration
and IL traversal remain shared by the symbol guards.

Targets publish their hardware capabilities and build the cartridge.
The Portable2D compiler adapters check SDK requirements, plan resources and
lower calls to machine work. In `RetroSharp.Sdk.Portable2D`,
`SdkStaticSetupWalk` walks the closed steps once without Parser or language
frontend calls. It checks each value against the target's capabilities,
composes a scene declared column by column and places a static `Set` or
`Fill` cell by cell. `SdkStaticSetupPlan.ApplyTo` hands the steps to the
library's `ISdkStaticSetupTarget`. The Game Boy, NES and Master System
machines request the result through `CreateBackgroundImage`; on Mega Drive
`Portable2DMegaDriveLowering` applies the plan to its `MegaDriveStaticSetup`.

- `Portable2DGameBoyBackgroundSetup` supplies `GameBoyBackgroundImage`
  with bytes, tile numbers, palettes, sizes and the video work to schedule.
  The extension keeps the scene descriptors, camera geometry, animation
  timing, tile changes and flag queries.
- `Portable2DNesBackgroundSetup` supplies `NesBackgroundImage` with
  palette RAM, name tables, CHR pattern sets and placement requirements.
  The library uses `NesRuntimeBackground` to decide scene starts, packs,
  animations and activation. It supplies the hardware split and asks to
  hold the boot display until the first activation when needed.
- `Portable2DMasterSystemBackgroundSetup` supplies
  `MasterSystemBackgroundImage` on both Master System and Game Gear. The
  library paints sprite glyphs and chooses their positions. The machine
  bounds the upload by the physical sprite pattern table.

A target whose sprites
and scenes place around the palette entries the program writes (the Master
System and Game Gear) takes every palette write first
(`PalettesFirst`); the others take each in its place. The walk handles
the steps through `ISdkStaticSetupStepVisitor`, one method per step, so a new
step is a compile error until it checks or rejects it;
`StaticSetupArchitectureTests` rejects a type test or cast over the steps in a
target or the walk, and a target of its own step visitor. The library chooses
the scene, tile and palette updates. The machine owns video addressing, transfer
budgets, storage, placement and ROM output. On the Game Boy and the NES
`CompileSource` enters through the target's `PrepareVideoProgram` adapter. Each Portable2D extension keeps its own operation stream
(#5009, #5021, #5022). The Game Boy and Master System extensions collect it in
`CreateObjectPatterns`. The NES extension uses the frontend's reachable draws for pattern
placement, then collects the stream in `SelectProgram` once the NES resolves palette and
battery constants and plans shared bodies. A link retry selects the stream for its new
plan. The targets ask how much of the sprite table they need. The Game Boy extension
chooses which map and flag planes the program needs. The
audio's operations are the library's, which its machine extension reads from the
prepared program. The lowered AST still crosses this seam only for
runtime compilation, function selection/outlining, and emission; the static
plan is host-only and does not introduce a runtime IR, ABI, RAM, ROM, dispatch,
or scheduling cost.

## Three Extension Levels

RetroSharp has three separate extension levels:

| Level | Status | Boundary |
| --- | --- | --- |
| Source-only library | Supported today | Package manifests plus source files provide facades and helpers over intrinsics, resource declarations, and SDK semantics already known to the active target. |
| Library machine extensions | Supported in the bundled SDK | Library-owned emitters request ROM placement, RAM, entry points and transfer budgets through hardware interfaces. |
| SDK plugin | Static registration and explicit trusted local assembly loading supported | A host-registered SDK extension can bring source facades plus namespaced operation descriptors, resource descriptors under its library's resource ids, validator/capability metadata, and explicit per-target lowering hooks without adding those concepts to the language layer or central operation enums. |

The detailed design boundary for the third level is
[`docs/SdkPluginBoundary.md`](SdkPluginBoundary.md). That document is the
implementation reference for #252, #258, and the explicit loader added by #761;
it does not imply automatic discovery. Portable2D's `Input` is library source
over the target's `pad_read` hardware work (#3347), with no plugin operation.

## Current Pluggability

RetroSharp supports source-only SDK libraries. A package directory contains a
`retrosharp-library.json` manifest and RetroSharp source files. Generic library
registries never search application/current directories or ancestors: their
empty/default state has no libraries, and `FromDirectories(...)` loads only its
provided paths. Generic source merge (which resolves imports) and target
preparation both use the registry composed by their host.

The CLI is the host that preserves the documented Portable2D workflow. It loads
the bundle located next to the CLI executable at
`sdk/RetroSharp.Portable2D/retrosharp-library.json` and the matching descriptor
at `sdk/plugins/RetroSharp.Sdk.Plugins.Portable2D.dll`, then combines source
libraries with project `libraryPaths` and repeated `--lib-path <path>` values.
Neither bundled path is recovered from a checkout or an ancestor.
`--no-default-libraries` is available for source and project builds; it removes
both host-owned Portable2D pieces, never source imports, explicit libraries,
explicit plugins, or target intrinsics. A replacement Portable2D package
therefore requires that option plus an explicit library path and matching
descriptor registration.
Equal canonical manifest paths are deduplicated, while distinct packages that
declare the same import id fail deterministically. Explicit SDK plugins remain
host-provided through `--sdk-plugin-path` (or a programmatic plugin registry)
when the bundle is disabled; plugin loading is not library-path discovery.

This is deliberately source-only:

- It can provide public static classes and helpers.
- It can wrap target intrinsics already known to the active target catalog.
- It can use `namespaceMode: "physical"` for compile-time namespaces.
- It can be gated to target ids with the package manifest `targets` list.
- It can declare resource factories for the resources a loaded plugin declares.
  A factory of any other resource is refused where it is used: at the package's
  `[resource]` function, or at a declaration through it, which no compile-time
  library binds. Accepting a manifest never promises a new target materializer.

A package may also declare compiler-owned requirement-effect metadata in
`retrosharp-library.json`:

```json
{
  "requirementEffects": [
    {
      "intrinsicId": "RetroSharp.Portable2D.WorldIsActive",
      "kind": "persistentActive",
      "channel": "world",
      "bindings": [ { "parameter": "scene", "resourceId": "world_load" } ]
    },
    {
      "intrinsicId": "RetroSharp.Portable2D.MusicStop",
      "kind": "persistentStop",
      "channel": "music",
      "bindings": []
    }
  ]
}
```

The owning source package classifies the target-neutral intrinsic id and binds a
consumed requirement by the parameter name declared on that package's source
`extern`. `bindings` is mandatory: absence is malformed metadata, while `[]`
explicitly states that the operation consumes no resource handle. A binding's
`resourceId` must belong to a resource factory of the same canonical package
`importPath`, which the package's manifest or a loaded plugin whose source
package it is declares; package paths, filenames, public facade names, target
catalogs, and emitted artifacts never supply identity or infer a binding.
Packages with the same import basename, source filename, or facade method name
remain distinct by full `importPath`. When two opened physical namespaces would
make identical authored top-level symbols ambiguous, authors must use distinct
source qualifiers; that language rule does not collapse their package contracts.
Missing, empty or invalid, duplicate, unknown-parameter, and unknown-intrinsic
metadata fail deterministically when the manifest is read, with the package,
operation, and offending parameter in the diagnostic. A binding to a resource
no factory of its package produces fails when a program imports the package,
where its plugins are known, at the binding in the manifest.

Supported manifest kinds are `compileTimeOnly`, `frameLocal`,
`immutableAffinity`, `persistentStart`, `persistentStop`,
`persistentUnwitnessed`, `persistentAdvance`, and `persistentActive`. Persistent
kinds require a non-empty `channel`. `SdkLibrarySourceSet` carries each package's
records with their `importPath` provenance and `SdkLibraryMergeResult` merges
imported packages by intrinsic id; duplicate ids are rejected deterministically.
Helpers propagate the validated declaration by parameter name through direct
identifiers, named arguments, and transparent casts, so inserting or removing a
forwarding helper cannot turn the binding into an operand-position contract.

A source package can call the physical catalog with no managed plugin.
Portable2D implements input over `pad_read` and saves over battery RAM.
The independent [board library](../samples/hardware-board/README.md) uses
the same input and wait primitives with its own cell, palette and sprite
calls. It builds with `--no-default-libraries`.

The SDK plugin authoring surface lives in `RetroSharp.Sdk.Plugin.Abstractions`.
Platformer2D compiles against that module alone. Its exported signatures
use only its own types and System/BCL types. Source packages provide immutable,
target-neutral source text; target selection remains a source-language concern.
Plugin return kinds and compile-time operand descriptors/roles are plugin-owned.
One compiler-side adapter translates them into internal intrinsic types and
translates resolved operand values back for validation and lowering contexts.

The plugin surface remains static and host-provided. A host can
construct an `SdkPluginDescriptor`, register it in the compiler-owned `SdkPluginRegistry`, and pass
that registry to a target compiler. The SDK frontend then exposes the plugin's
source package through `SdkLibraryRegistry.WithSdkPlugins(...)`, resource ids
resolve through `SdkResourceDeclarationRegistry` to what the plugins declare and
a library's compile-time binders bind, and each target receives an
effective `TargetIntrinsicCatalog` built with `WithSdkPlugins(...)`. A plugin
operation remains a namespaced descriptor such as
`RetroSharp.Platformer2D.TouchProbe`; it does not require a new
`TargetIntrinsicOperation` member.
Targets opt in by registering a matching `SdkPluginTargetLoweringDescriptor`.
A value operation uses the emitter-free `SdkPluginIntegerLoweringContext`. The
frontend binds only folded constants; each target pass validates reachable
value calls before emission, then produces a `u8` or an `i16` at the authored
expression position.
The raw target byte
emitter remains compatibility-only for other operations and broader target
services remain outside this slice. Targets without that hook fail before
lowering with a diagnostic naming the plugin feature and target id. A hook also
grants capabilities: an
operation's `RequiredCapabilities` must be covered by the hook's
`ProvidedCapabilities`, otherwise the target fails before lowering with a
capability-specific diagnostic.

`Animation.Frame` is externally owned as `RetroSharp.Portable2D.AnimationFrame`.
Portable2D's lowering for each target reads the clip and its tick from the call
and emits the frame over the target's clip storage and code builder.

The host, not the compiler, decides which plugins are active. The RetroSharp CLI
host-composes the bundled Portable2D descriptor beside its bundled source package
while default libraries are enabled; `--no-default-libraries` removes both.
Other plugins load only through repeatable explicit
`--sdk-plugin-path <dll>` options. An assembly entry point exposes only
descriptor creation through `RetroSharp.Sdk.Plugin.Abstractions`; file and
reflection policy stay in the CLI, and the compiler model still receives only
the merged registry. Relative plugin paths use the current working directory and
are not part of the project manifest schema. The reference plugin at
`src/RetroSharp.Sdk.Plugins.Platformer2D` exposes
`Platformer2DPluginEntryPoint` and is selected only through
`--sdk-plugin-path`, so the production CLI has no Platformer2D reference.
The Portable2D plugin has no static CLI PE reference; its descriptor is loaded
from the host-owned sidecar. Builds that do not call a plugin operation retain
the ordinary zero-cost target path.

A registered plugin may also own a compile-time asset importer. Project
manifests declare each resource as `{ name, importer, path }`; the CLI resolves
and reads the path once, and `TargetFrontendPreparation` executes the matching
target-neutral importer before parsing the complete source program. Importers
contribute generated source plus named immutable byte tables. The frontend
validates their `u8(u8)` lookup surface and merges the tables with other
compiler-generated tables, while each target owns their placement and
constant-time lookup emission. Importers do not
receive a target id, ROM address, bank, pointer, or shell-execution service.

Ordinary project data does not use that plugin seam. A manifest may declare
`immutableData` artifacts: path-relative JSON with named, non-empty `u8` tables
of at most 255 values, either literal bytes or fixed bits/count/x/y projections
from authored ASCII records. The complete schema is documented in
[SdkPluginBoundary.md](SdkPluginBoundary.md#project-immutable-data).
PushBox maintains its readable level records in one such artifact. Production
projects form a closed dependency graph that excludes game assemblies and
concrete plugins. The host prefixes lookups with the artifact identity and the
frontend contributes only their bounded `u8(u8)` lookup declarations before
merging the tables into the same target-owned ROM placement path. The artifact
schema has no game vocabulary; any interpretation and domain validation belongs
to the game source.

Game-owned actors need no frontend transform: `ActorSlots` is SDK source,
`pool.Retire` is one of its methods, and the Portable2D game analyzer reads the
program's `pool.SpawnLayer`, `pool.SpawnWindow` and `pool.Defeat` calls and
generates a document that implements the extension points they forward to
(`Portable2DSpawns`).

Game-defined tile kinds need no stage: `Scene.TouchTiles` is SDK source over
`Scene.TileKindAt` and the Portable2D lowering's answer of which rows of a box hold a kind, and from which column
(`RetroSharp.Portable2D.WorldTileKindScan`, which reads both) that answers a walk the game
dispatches on, and the host
reads the game's `TileKind` members from the bound program for its Tiled
import, which writes each cell's kind into its flags byte.

## Dependency Direction

The dependency direction should stay:

```text
RetroSharp.Core <- RetroSharp.Parser <- RetroSharp.Language.Frontend
source package -> RetroSharp.Sdk.Frontend -> RetroSharp.Sdk.CompilerModel <- targets
RetroSharp.Cli -> RetroSharp.Sdk.Bundle -> Portable2D per-target assemblies
Portable2D per-target assemblies -> targets, RetroSharp.Sdk.Portable2D -> RetroSharp.Sdk.Frontend
RetroSharp.Sdk.CompilerModel -> RetroSharp.Core, RetroSharp.Sdk.Plugin.Abstractions <- plugin implementations
```

In project terms, `RetroSharp.Language.Frontend` references Parser and Core,
while Parser never references either frontend. `RetroSharp.Sdk.Frontend` is the
parser-aware bridge: it directly references Core, Parser, the language seam,
and `RetroSharp.Sdk.CompilerModel`. The compiler model references only
`RetroSharp.Core` and `RetroSharp.Sdk.Plugin.Abstractions` from RetroSharp;
Plugin.Abstractions is the leaf with no project references. Core, Parser and
the language frontend must not reference either assembly. The
targets, the Z80-family library and the CLI reference the compiler model
directly. The targets and the Z80-family library also reference the SDK
frontend. The Portable2D assemblies reference the frontend and their
respective targets. No language compiler, SDK host or target project
references Portable2D. The CLI loads the plugin descriptor from the bundle or an explicit package.
Its budget report uses the bundled SDK's inspectors in the Game Boy and NES
library assemblies. The Platformer2D reference plugin references only
Plugin.Abstractions, and architecture tests check their compiled references as
well as project files. Neither Core nor the compiler model may reference
`RetroSharp.Sdk.Frontend`, plugin implementations, or targets.

Contract-only tests live in `RetroSharp.Sdk.Plugin.Abstractions.Tests`;
registry, adapter, and catalog tests remain in `RetroSharp.Sdk.CompilerModel.Tests`, and the tests of Portable2D's operation
model and plans are in `RetroSharp.Sdk.Frontend.Tests`.
The compiler model is `IsPackable=false`; the authoring contract is packable,
as the `RetroSharp.Sdk.Plugin.Abstractions` package that external plugins
compile against; ADR 0003 owns its binary surface and compatibility policy.

## When To Add Compiler Semantics

Keep a feature in a source-only package when it is a thin facade, a helper, or a
compile-time namespace organization over existing intrinsics and SDK operations.

Move a feature into the internal SDK model only when targets must validate or
lower a new portable semantic operation. That change should update the matching
operation model, target capability checks, backend lowerers, and public SDK
documentation in the same patch.

Use the SDK plugin layer when a feature needs new compiler semantics but should
not become a built-in RetroSharp operation. The current experimental descriptor
ABI can prove source package + descriptor + validator + target hook flows from
either static registration or one explicitly selected trusted local assembly.
It is not a package manager, automatic discovery system, stable binary
compatibility promise, or migration mechanism for existing
`RetroSharp.Portable2D` APIs.

The members of `TargetIntrinsicOperation` name hardware work. Library
operations have descriptor ids, contracts and library emitters. A machine
does not need to reference any library to compile its own catalog.

## Target-neutral runtime plans

Decisions that mean the same on every target live as pure, immutable plans in
Portable2D's compile-time assembly, `RetroSharp.Sdk.Portable2D` (`OperationModel/`).
Targets supply their hardware sizes and emit only the physical work. These plans
are layer 1 of ADR 0016, with the static setup's (`SdkStaticSetupPlan`).

- `SdkAabbProbePlan` chooses the tile probes of a box collision query.
- `SdkAabbQueryPlan` takes the decisions of a box query (`Scene.Aabb*`,
  `Camera.Aabb*`) in one order on every target: the
  query reads the default scene; there is a scene to read; a `Scene.Aabb`
  query fits the target's world limit (256 tiles per axis on Game Boy and NES,
  none on the Master System and Mega Drive) in every scene it may read, and a `Camera.Aabb`
  query over a scene that does not repeat vertically fits it in height, naming
  an activated scene past it; a box at a constant screen X fits the target's visible width;
  and then whether the query always misses: no probe, no flag asked, or no
  scene it may read carries one of the flags. A target passes its id, visible
  width, sprite widths and limit (`SdkAabbQueryTarget`) and the scenes as
  `SdkCollisionWorld` (every activatable scene when the program activates
  scenes), then lowers a constant miss or the probe loop itself. The plan
  also gives each query's columns and rows (`SdkAabbColumns`,
  `SdkAabbRows`), from the target's fact of whether the scene repeats
  vertically, the tile
  under a world pixel and which pixels have none (`SdkAabbWorldTiles`, from
  the target's limit), the scene the query reads, whichever is active
  (`SdkAabbActiveWorld`: the largest active scene's size, whether the
  activatable scenes differ in size, the width a camera query counts its
  columns round, shared or the active scene's, and the rows of a scene that
  repeats vertically, `SdkAabbRepeatingRows`, from the rows the target's
  camera counts round), and the query's answer and no-hit value, which the
  targets only encode.
  `AabbQueryConformanceCases` in `RetroSharp.TestSupport` runs the same
  programs on the three targets, so a divergence fails there.
- `WorldTileChangePlan.EmitSet` writes once the order in which `Scene.SetTile`
  refuses, looks up, replaces, inserts and redraws a changed cell, over the
  operations each CPU implements (`IWorldTileChangePort`), whose contract says
  which of them keep the place a lookup found.
- `SdkCameraInit` owns the camera a program sets up (`Setup`): its first
  `Camera.Init`, or, in a program that uses the camera and names none, the
  camera over its scene (`World`, #1717), and the argument rules and
  diagnostics of `Camera.Init(width, streamY, height)`. A target supplies its
  scene and
  background (`SdkCameraInitRules`): a camera that covers up to the scene's
  width from a row of its own, whose stream area fits the background rows or
  only starts within them when the target buffers what fits and streams the
  rest (NES four-screen, Game Boy), or one that must name the scene's own
  width and stream row (Master System). A camera that writes the scene's rows
  from its own stream row names the scene's stream row too, whatever its width
  (the NES camera of a scene kept whole in ROM, #1608).
- `SdkSpriteBudget` is the sprite budget of every target. A draw takes the
  hardware sprites of the widest frame it may show (the frame a constant names,
  else every frame, in each mirrored set the draw may ask for), and each
  scanline the most sprites one of those frames puts on it; an actor in a pool
  takes the widest frame of the asset, and its busiest line is checked the
  same way. Optional pieces, the NES overlay layer
  drawn with a second palette slot, take hardware sprites in the frame like
  any other, since each fills an OAM entry, but do not count on a scanline:
  the hardware may drop one on a busy line while the base layer shows. The
  Game Boy and the Master System have no optional pieces. The library's
  machine extension for a target lists its asset's frames as
  `SdkSpriteBudgetFrame`s and passes the sprite size and screen height
  (`SdkSpriteBudgetTarget`); `Portable2DAnalysis.ValidateFrameBudgets`
  checks every frame's total against the capabilities. Once the art is placed,
  the NES extension checks the budget before assigning OAM slots. The other
  targets call the extension's `RequireSpritesFit` at that stage.
  In every backend,
  `Portable2DAnalysis.CollectProgram` checks the operations it collects
  against the capabilities (`Portable2DChecks.ValidateProgram`), so a
  target runs none of the library's checks itself (#5007).
  `SpriteBudgetConformanceCases` in
  `RetroSharp.TestSupport` builds the same programs on the three targets.
- `SpriteResidencyPlan` (`Portable2DAnalysis.SpriteResidency.cs`, #4569,
  roadmap #4565) infers per-scene sprite residency once per program from two
  SDK-owned facts alone: Tiled spawn pools (`SpawnLayer`/`SpawnWindow` facts
  declared by `Portable2DSpawns` keyed by pool storage path) and
  `Scene.IsActive(S)` dominance (`if/else`, `!`, `&&`, `||`, early returns,
  pure value helpers). Draws outside those scopes (code-spawned pools,
  unspawned union cases, HUD, assets used in every scene, user-variable guards)
  stay `Resident` and record their `keptResidentBy` draw site. The extensions take
  the set of drawn sprite assets from reachable draws and
  default any asset absent from the residency plan to `Resident`. For every
  `Scene`-resident draw not statically dominated by `Scene.IsActive`, it plans
  a `SpriteSceneDrawGuard` whose positive `ActiveWorld` checks Game Boy, NES,
  Master System and Game Gear emit before the draw so an actor left active
  across a scene switch draws nothing rather than another scene's tiles.
  In the same traversal it computes each drawn asset's `MaxConcurrentInstances`
  (and `MultiInstanceDraws` call sites) across sequences, exclusive `if/else`
  arms, `Frame.Wait` boundaries (including loop wrap-around and `break` /
  `continue` / `return` exits), counted loops, and uncounted loops so
  `SpriteTilePlan` knows which assets are single-owner (#4571).
- `SpriteTilePlan` computes the whole-program sprite tile and residency plan
  once before emission for Game Boy, NES, Master System and Game Gear (Mega
  Drive keeps every drawn sprite in video memory; #4568, #4569, #4570, #4571, roadmap #4565),
  consuming `SpriteResidencyPlan` to classify every drawn sprite asset into
  `SpriteResidency` (`Resident`, `Scene`, `Paged`), pruning undrawn
  `SpriteAsset` declarations to 0 sprite tiles, applying each target's hardware
  pattern window and deduplication (cross-asset `Exact` on Game Boy, whose
  8x16 pieces share their tiles in pairs, and on Master System and Game Gear,
  with `SpriteDrawPlan.DrawnFlippedFrames` mirroring only frames drawn flipped;
  flip-aware `FlipAware` on NES), placing
  resident tiles once and overlapping per-scene sprite sets in the shared scene
  pattern region (keeping multi-scene assets aligned across their scenes and
  allowing per-scene palette-encoded tile bytes), automatically promoting the
  largest eligible sprite assets to `SpriteResidency.Paged` (single-owner
  assets first, then bounded multi-instance assets up to
  `MaxInstancesPerPagedAsset`, `MaxPagedAssets`, and `MaxPagedSlots`, using
  `BankedResidentWindow` on NES or `DoubleBufferedSlot` with
  `2 × maxFrameTiles × instanceCount` VRAM buffers on Game Boy, Master System,
  and Game Gear, honoring `MaxSplitPeakTiles` when split-window headroom beside
  background tiles requires paging, and exposing `TryCreate` when a target
  falls back to static overflow diagnostics),
  reporting overflows through one `ResourceLimitExceeded` diagnostic naming the
  target, limit, largest resident assets, the draw keeping each resident, any
  non-pageable multi-instance draw or paged-asset cap, and (in multi-scene
  programs) a `Scene.IsActive(...)` hint, and projecting the build report's
  `"sprites"` section (`BuildReportSprites`) with per-scene `residentTiles`,
  `sceneTiles`, `pagedBufferTiles`, `roomLeft`, `paletteEntries`,
  `paletteCapacity`, and `sceneAssets` across those targets. `PaletteSlotSharing.PlacePerScene` pairs
  with it on slot-based targets (NES) so resident sprites keep fixed physical
  slots and entry maps in `R0` while each scene reuses the remaining physical
  sprite palette slots independently.
  Undrawn declarations still validate their declaration metadata and answer
  `Sprite.Width`, while target-specific art compilation (pixel/palette/piece
  checks) runs only for drawn assets or when the shared
  `SdkStaticSetupPlan.UsesSpriteTilesAsBackground` decision holds (a program
  without a tileset scene whose static `Tilemap.Set`/`Tilemap.Fill`/
  `Scene.Column` or runtime tilemap write may place a tile from 6, ADR 0012).
- `SpritePlacementPlan` computes whole-program hardware sprite placement once
  before emission for every target (#4563), keying each draw by `Sdk2DCallSite`
  (`SpriteDrawPlan`, #1646). It refuses a constant frame past the sprite's last, keeps
  the hardware sprites of the widest frame each draw may show (only the named
  frame's for a constant frame), shares hardware sprites across mutually
  exclusive `if/else` arms on every target, places mutually exclusive arms inside a
  multi-pass counted loop only after seeing every arm so shared bands take the
  largest arm's size regardless of arm order (#4544), enforces one stride per
  starting sprite on targets that name passes by their first sprite (the Z80
  family, #4516), and refuses a
  program whose draws keep more hardware sprites than the target has. Both
  refusals have one text, naming the target. A piece off the screen is hidden
  on every target, on both axes
  (#1685): a byte coordinate is 0-255, and a piece its offset carries past
  255 is past the right or bottom edge, never at the opposite one. A target
  states its name and its hardware sprites (`SpriteDrawTarget`) and the
  pieces of each frame in each orientation, then emits the draw at the
  plan's sprites. `SpriteBudgetConformanceCases` checks the refusals and a
  constant frame's reservation on the three targets and the Game Gear, and
  `SpriteClippingScenario` the clipping rule. The Game Boy, the Master System
  and the Game Gear emit a draw through `Z80FamilySpritePieces` (in
  `RetroSharp.Sdk.Portable2D.Z80Family`, #4917), which the
  primitives port `IZ80FamilySpritePiecePrimitives` gives each axis's bias and
  shown range, the bytes a piece carries and the store of one table entry; it
  writes as many table entries as the draw reserves, so a piece off the screen, the spare
  sprites of a smaller frame and a frame past the last are written hidden. Over
  the same frame format, axis facts and spare-hiding tail, the Master System and
  Game Gear supply a Z80 register-resident draw body and on-screen piece loop
  using `EXX`, `EX AF,AF'` and `LDI` (#4787), which SM83 lacks.
- A sprite not drawn since the last publication is not seen (#1684), on every
  target. The Game Boy, the Master System and the Game Gear keep the rule by
  packing the table as the draws run (`Z80FamilySpriteTable`, #4516), over
  the primitives port `IZ80FamilySpriteTablePrimitives` (the table's first Y,
  Y stride, hidden Y and size, the first entry the draws take and the RAM of
  the state): the reserved sprites name a pass, and the pass takes its table
  entries from a cursor when it runs, once for each publication, a pass that
  runs again writing the entries it took. A publication so deals only with
  the entries taken since the last one, in the order the draws ran: each
  target calls the end of the period (`sprite_period_end`) for each
  publication, the Master System and the Game Gear after uploading the
  entries up to the cursor, with the end of the list after them, and the Game
  Boy, whose DMA copies the whole table, before it, where the routine hides
  the entries the last publication held that no draw wrote since. The NES
  writes each draw at its reserved sprites and follows every publication with
  the hide of every hardware sprite the draws reserve, by its Y alone
  (`SpriteHidePlan`). `SpriteHideScenario` in `RetroSharp.TestSupport` checks
  the rule on the three targets and the Game Gear.
- `SpriteFrameCuts` chooses the row each frame of a sprite is cut from (#348), so
  that frames whose drawing lies lower share their tiles: the first row unless
  others store fewer tiles, and never more hardware sprites in a frame or on a
  line. The Game Boy, the Master System and the NES take it;
  a program that numbers sprite tiles as background keeps the first row.
- `SpriteCellGrid` cuts sprite frames into hardware sprites: cells 8 pixels wide
  and as tall as the target's sprites (16 on the Game Boy, 8 on the NES and the
  Master System), only those that hold a pixel, with their offsets from the
  corner of the sprite's box and the target's sprite limit as a diagnostic.
  `SpriteFrameCells` applies it and `SpriteFrameCuts` to each frame of a sheet,
  and on the Master System to the mirrored copies it stores; the draw plan checks
  the pieces' offsets (`SpriteOrientations.PieceOffsetsAreSigned`).
  `SpriteDrawPlan.DrawnOrientations` keeps the first draw that needs each
  orientation so an offset that first falls outside the signed range after
  a flip points to the draw that introduces that flip. A target keeps how a cell's pixels
  become tile bytes.
- `SpriteSheet` is what a target receives of a sprite asset: its frames of opaque
  pixels, the pixel count of each color, its logical box and its file's tags.
  `SpriteArt.Read` picks the file for the target, reads it, PNG or Aseprite, checks
  its frames and gives them with the program's clips; no
  target reads a sprite file or knows its format (#110). A target keeps how those
  colors take its palette entries. An Aseprite file is first an `AsepriteFile`, its
  layers, drawings and tags as data, which `Sheet` flattens. What its art breaks is a
  `SpriteArtProblem`: a build throws the first, `retrosharp-art` lists them all.
- `WorldPackRuntimeGeometry` and `WorldPackDirectoryLayout` give the chunk
  extents, section slices, and directory field offsets of a WorldPack reader.
- `SdkCameraStreamingFeatures` describes the program's camera once per build,
  from the SDK operations a run reaches and its scenes' sizes, stream rows and
  vertical repeat (`SdkStaticSetupPlan.SceneShapes`): the axes it starts off 0
  on (left of a scene narrower than the screen, above one shorter than the
  playfield that shows once from its top, `SdkSceneShape.StartRow`, at a
  multiple of `Target2DCapabilities.CentredStartCells`, which the follow reads
  as `__rs_centre_cell`, #3666) and whether it
  streams columns, rows, or both from one placement. It also answers, per
  scene and per axis, where the camera starts, which scene cell the image's
  origin shows and which start the scroll shows (`StartOver`, an
  `SdkCameraStart`), and on which axes the program's scenes give different
  starts (`StartVariesOn`): a target names a scene by its size and stream row
  and computes none of this itself (#3683); how it keeps a start in RAM and
  emits it stays its own. The frontend builds it and
  the plan carries it (`SdkStaticSetupPlan.Camera`): the HUD, the frame
  boundary and every target read that one description (#3620).
- `Portable2DIds` holds the Portable2D operation and resource ids the compiler
  compares. The compiler cannot reference the plugin, so these
  copy its constants; `Portable2DIdsArchitectureTests` keeps them equal, and
  no production source but the plugin, its contract and this copy spells an
  id (`"RetroSharp.Portable2D.…"`).
  Only `RetroSharp.Sdk.Portable2D`, which declares the copy and collects Portable2D's operations, and the tests'
  shared support read `Portable2DIds` (the same test says so): a target or the storage
  report gets what an id would tell as a datum of what it consumes, such as
  a call's resource declaration or the `UserStorageGroup` the declarations
  give an aggregate. That group is the library's datum too: its plugin
  descriptor's `StorageGroups` name a type of its source by namespace and name,
  the name the storage report and a build error give a variable of it and, for
  a pool, the array field that holds its slots (Portable2D's `ActorSlots` is an
  "ActorSlots pool" whose slots are `slots`, `ActorSpawns` a "Tiled spawn
  state" shown whole, #3569), and
  `SdkProgramIndex.StorageGroupTypes` gives each target the group of that
  type and of every specialization that closes it, by its lowered name, which
  `LocalScopes.StorageGroupOf` reads.
  The SDK host (`Sdk.Frontend`, `Sdk.CompilerModel`, `Plugin.Abstractions`)
  compares nothing with the package's name, `RetroSharp.Portable2D`, or with a
  name coined from it; it reads what the library declares instead: the resource
  factories of its manifest or of its plugin (Portable2D's plugin declares
  `Scene.Load` for its package, so its requirement effects bind `world_load` as
  any library's do), and its plugin
  descriptor's resources and storage groups.
  Its sources spell neither the name nor a name coined from it: a build's
  imports come from what loads the libraries: the program's `import` lines, the
  project and the CLI's composition, or a test host.
  `SdkHostVocabularyTests` checks the language, host and machine assemblies
  for Portable2D references, concept names including parameters, and literal
  ids, package names and calls. The host's
  forms are generic, and the library fills them in: an analyzer declares a fact
  of the program for its own library (`SdkPluginProgramAnalysis.DeclareFact`;
  Portable2D's HUD rows and sprite-effect draws); the reports take a limit a
  library names, counts in a unit and describes (`CapacityLimit`; Portable2D's
  collectibles' RAM reserve, `WorldCollectibles.Reserve`, and the tiles its
  tile changes name, `WorldTileChanges.Limit`, whose note each target writes
  from its figures), the build-report sections it names
  (`BuildReportSection`; its `hud` and `sprites`, which each target lists as
  its machine extensions' `ReportSections` hook returns them, without their
  types, #5008) and the unknown coverage of the CPU-work
  contributors it declares. `Portable2DCpuWork` supplies the camera, streaming,
  collision, audio and sprite draw entries to `SdkCpuWorkReportFactory.Create`. The CLI bundles the package (`SdkPackageComposition`,
  `SdkRegistryResolver`) and writes its name into a new game's manifest
  (`TemplateCommands`).
  In `RetroSharp.Sdk.Portable2D`, the same reader (`DrawOf`) supplies draws
  to the program analysis and to the library emitter through
  `Sdk2DCallReader`, which also gives a sprite draw the band of the `for`
  loops the target emits it in. Each Portable2D extension follows the target's
  loops and expanded calls through the common machine extension hooks.
  None pairs its calls with a list collected earlier, so a call that is never
  emitted is never read. An operation
  carries the site of its call (`Sdk2DCallSite`: the statement calls
  expanded around it and its place in the source), by which a target finds
  what a plan says of one call, as `SdkCameraInit.Restarts` does. One traversal
  (`Portable2DAnalysis.Traversal.cs`) walks the program for what is
  read from it whole, with the same function; the operation streams a
  target plans from and the per-frame budgets both run it and differ only
  in how loops and branches combine.
  The entry points take an `Sdk2DCollectionOptions` record for the intrinsic
  catalog, the resource declarations and how much of the program to walk.
- `SdkCameraStreamPlan` places the streamed camera edges relative to the
  camera and decides which cursors and scroll positions need a high byte. A
  target supplies its viewport, its background buffer, the ring its cursors
  wrap in when it is wider than the buffer (the NES's 64 mirrored columns),
  the screen columns the hardware hides, and whether that buffer streams rows.
  The plan's `Columns` and `Rows` give, per axis, the ring and scene sizes the
  cursors wrap at and the cells a step brings into view relative to the
  camera's tile (the one past the screen and the camera's own), so each target
  only encodes them.
  Master System supplies a 31-column streaming viewport right of one hidden
  column, since its name table is as wide as the screen and the VDP blanks the
  leftmost column.
  A scene declared with `Scene.RepeatVertically()`, or one that streams rows,
  keeps its bottom edge a screen below the top however short its band is.
  Past a scene's last row the plan shows its first rows again only when it
  repeats vertically, and the blank tile otherwise (`ShownRow`,
  `BlanksRowsPastWorld`, #3374); the Master System and the Game Gear show those
  rows behind a sprite HUD, where the Game Boy's window and the NES's split
  hide them, and show the blank tile above a scene's first row too. Past a
  scene's last column every target shows its first columns again only for scenes
  that declare `Scene.RepeatHorizontally`
  (`SdkCameraStreamingFeatures.RepeatsHorizontally(symbol)`, #3900, #3901,
  #3902, #4016); scenes that do not declare it (and every scene narrower than
  the screen) show once with the blank tile beside them (`ShownColumn`,
  `BlanksColumnsPastWorld`, #3330, #3522, #3523, #3596).
- `SdkHorizontalRepeat` owns the rules of `Scene.RepeatHorizontally`: named
  `SceneAsset`s pass the scene (0-arg only for an unnamed single scene), at most
  one declaration per scene, and each declaring scene is at least as wide as the
  target's screen.
- `SdkVerticalRepeat` owns the target-neutral rules and diagnostics of
  `Scene.RepeatVertically()`: one declaration, `Scene.RepeatVertically()` or
  `Scene.Strip`, which the frontend checks before any target walks the setup;
  the camera over a repeating scene, its rows whatever a `Camera.Init` names,
  and the scene a target can repeat; and
  the bias and long-division steps a camera query uses to count a world Y's row
  from the camera's top row. Each target keeps its own limits, such as the NES
  height that must divide its four-screen rows.
- `SdkWorldStrip` owns the layout of `Scene.Strip`: which image column each
  scene column shows for a screen of a given width and first visible column,
  and the logical Tiled map that layout makes, with the image and its mirror as
  tilesets (`LogicalTileset.MirrorsImageX`). Each target composes it for its
  own screen, decodes the tilesets as for a `Scene.Load` map, and declares the
  vertical repetition. `Target2DCapabilities.ScrollingLeftInset` gives the
  first visible column, and `Viewport.Left` publishes it to source.
- `PackedCameraSlotSchema` names the fields of a packed-camera prepare/commit
  slot: the descriptor written when an edge is prepared (axis, direction, scene
  edge, buffer target and its start, orthogonal position, payload length) and
  the identity subset that names the edge. A target's `PackedCameraSlotMap`
  supplies the byte offsets, which fields it compares before a commit, and how
  the edge iterates the orthogonal axis. Targets write, validate, and read back
  slot fields through the map and their staging addresses; NES copies its
  consecutive Axis-to-PayloadLength run with one index register and checks that
  run before emitting the copy.

- `PalettePlan` derives hardware palettes from resource art (ADR 0005), by
  one perceptual rule for every target, whose goal is the owner's (17 Oct 2026):
  as many colors on screen as the machine shows, as faithful to the art as it
  allows, never merging the light, mid and dark tones of one color ramp. Each
  target declares only its displayable hardware colors as a
  `TargetColorPalette` (`Grayscale4`, `Rgb222`, `Rgb333`, `Rgb444`, or a fixed master
  palette such as NES's 52 distinct visible colors), and `PalettePlan` matches
  source RGB to hardware colors and measures quantization error with one shared
  CIEDE2000 (D65) metric (`PaletteColorMetric`), returning each entry's
  resolved `TargetHardwareColor` in `PlannedPalette.HardwareColors` so targets
  project directly without re-matching. Each color set (a background tile or a
  sprite asset) brings its opaque RGB colors with pixel counts and a weight.
  Structure goes before accuracy (#4156, the owner's decision): when two
  distinct source colors shown together (one background tile, one sprite asset,
  or a contact: the Tiled importers of every target pass the colors of pixels
  side by side, inside a tile and across two tiles the map places side by side,
  `TiledPaletteContacts`) would show one hardware color, `PalettePlan`
  moves one of them, one move at a time and the cheapest first, while the move
  lowers the sum of each color's ΔE00 distortion and what each merged pair
  loses, `min(3 × contrast, contrast + 15)`, counting only the contrast the
  hardware palette can show (on a palette of grays, the Game Boy's, lightness
  alone): a tone takes a color up to three
  times the contrast it keeps further from the art, never more than 15 beyond
  that contrast, so imperceptible capture noise stays merged. A move keeps the
  color's hue family (a chromatic color takes hues within 30° of its own, and
  gray only when its nearest is gray) and keeps the lightness order of the
  colors of its family shown with it. It may take an entry other colors show,
  a free entry, or the entry of a color whose move elsewhere costs least.
  Pixel counts do not weigh. `PalettePlan.Merges` names the tones one hardware
  color still shows for a set or for a contact the plan kept apart, such as two
  tiles side by side or a tile and the map's background color beside it (ΔE00
  3 or more apart), leaving out the sets the plan
  quantized, whose quantization warning already explains their merges; the
  Master System and Game Gear report them with RS2006. The packed layout generalizes the NES
  background derivation: the shared background color is forced by the author or
  the most used one whose identity the caller does not exclude (the color of a
  one-color font printed over the scene, #3992). A forced one shows its nearest
  hardware color. A derived one may instead show what the ramps of the colors one
  palette holds with it give it (each set's, or every set's when the kind has
  one palette), so a tone that its nearest would merge with it stays apart (the
  two shades of Emberwick's cave floor on the NES, #4105). It never shows an
  excluded identity. Of these it shows the one that the fewest weighted pixels
  of the other colors of those palettes are nearest to, its nearest among
  equals. A
  color that the shared entry shows takes no entry of its own. Each set offers
  its most used colors as a candidate palette, and when one overflows its palettes a second
  plan offers its darkest and lightest colors first, then those its kind uses
  most, and takes, when no palette holds all it offers, one that holds most of
  its darkest and lightest (the white of frost-arena's boss eye on the NES,
  #4107); the plan with the lower pixel-weighted perceptual error wins
  (#4088); candidates whose resolved identities fit
  together share a hardware palette (sprites first, so palettes shared with the
  background keep their sprite colors), each identity drawn with its lowest RGB;
  when they cannot all fit, incomplete palettes (including kept-set palettes)
  are filled greedily by the pixel-weighted perceptual error they save, stopping
  when none saves any, and any remaining free slot entries separate colliding
  ramp tones around their committed anchors. A set that names its `Palette` (the
  NES's HUD fonts, #3478) keeps its most used colors in that palette's first
  entries before the others pack around them, does not vote for the shared
  color, and does not force scene tones to split away from its hardware colors;
  any other palette slot that already holds those kept hardware colors aligns
  them to the same entry positions, and slot choice prefers aligned slots on
  error ties so run-time glyphs keep their colors across compatible slots. Each
  set then takes a compatible palette, or the one with the least perceptual
  error, and `EntryFor` maps any color to an exact source match, an entry with
  its identity, or else the perceptually nearest entry. Quantizations are typed diagnostics the target
  turns into warnings or errors; exhaustive packing is bounded and falls back
  to first-fit. `PalettePlanProfile.From` reads the layout from
  `TargetColorCapabilities` and binds the target's `TargetColorPalette`. Each
  kind picks an entry layout: packed palettes, the identity layout for fixed
  ramps (each color at an entry of fixed hardware color, chosen for every color
  of the kind at once: the colors keep their CIELAB `L*` order, and the plan
  takes the cut into entries that loses least, each color's distance to its
  entry, within its hue family, plus what each contact loses by the same rule,
  colors whose pixels touch, that the caller passes and one entry shows; #4106), or a relative ramp that
  spreads each set over one palette by CIELAB `L*` lightness (or, for a set
  allowed several palettes, splits its most used colors into palette-sized
  chunks that each take consecutive entries lightest first) and resolves
  colliding hardware tones on each own palette. Game Boy uses the identity
  layout for background and the relative ramp for sprites; NES uses the packed
  layout for background scenes and the relative ramp for each sprite asset (one
  palette, or a base and an overlay); Master System, Game Gear and Mega Drive
  use the packed layout for both backgrounds and sprites.

- `PaletteSlotSharing` then places those per-asset palettes in a target's
  physical palette slots. Each request covers contiguous slots from its base
  (a base palette and its overlay) and flags the entries each layer uses. A
  layer shares a slot when its colors fit there under an entry map: each color
  takes the entry where the slot already holds it, and each new color keeps
  its own entry when free, otherwise the lowest free one; the transparent entry
  never moves, and the slot keeps the union. The placement returns each
  layer's map, which the target applies to the resource's pixels; requests of
  one source (one sprite drawn in several palettes) take one map per layer.
  Wider requests go first, then those that use more entries; each tries the
  slot its source asked for, then the others in ascending order, backtracking
  on conflicts. A request that asks for a slot pinned by an explicit palette
  takes it, and its layers keep their entries there.
  Slots pinned by explicit palettes are never written, and a request may cover
  them only at the slot its source asked for. When nothing fits, the plan
  returns no placement and the target reports an error. NES projects its
  sprite palette slots through it.

The edge-iteration policy covers only packed-camera edge preparation, and each
target's preparation emitter checks it against the map. The two policies are
deliberate target choices:

- Game Boy (`WrapAtWorldExtent`) prepares fixed-length runs of its column or
  row plane, and the orthogonal iterator wraps at the scene's extent. When the
  scene is at least as large as the viewport on that axis, wrapped cells stand
  for world positions past the clamped camera and land in buffer cells it
  never shows. In a smaller scene the wrapped cells repeat scene content inside
  the buffer.
- NES (`InsideWorld`) walks each request without wrapping. Its fixed-length
  requests stay inside the scene because the camera is clamped and narrow
  scenes are padded to the 32-column buffer, and preparation treats an
  out-of-world cell as a bounds error. NES's non-packed streaming path still
  wraps its source column at the map width; that path is outside this policy.

A new target that copies fixed buffer runs chooses the first policy; one whose
requests stay inside the scene chooses the second.

Payload lengths, prefetch trigger points, walk budgets, and buffer masks remain
target-specific.

## Adding a portable SDK 2D operation

A portable SDK 2D operation, such as a box query or a draw, is declared once in
the plugin, registered once in the neutral model, and emitted by each target.
Adding one touches exactly these places:

1. **The plugin declaration** in `Portable2DPlugin.cs`: its id, its
   `SdkPluginOperationDescriptor`, its validator, and one
   `SdkPluginTargetLoweringDescriptor.LibraryEmitter` inside `Lowerings`,
   which says every target lowers it with Portable2D's own emitter. Mega Drive
   takes only the operations that `Lowerings` lists for it.
2. **The neutral registration**:
   - its id in `Portable2DIds` and, if it needs planning, a typed call in
     its family with a reader in `Portable2DAnalysis` and a capability check
     in `Portable2DChecks`;
   - its entry in `Portable2DOperationContracts`, checked during frontend preparation
     before emission. A box query that answers with a scene row, such as
     `Camera.AabbHitTop` or `Scene.AabbHitTop`, sets `AnswersWorldHitTop`.
     During function lowering, before optimization, the compiler passes the
     original expression and byte destination type to each library extension's
     `ValidateNarrowing` hook. Portable2D checks against the tallest scene.
3. **Each target's emitter** handles the operation in the Portable2D machine
   extension (for instance, `Portable2DNesCollision` for a box query). The emitter leaves the result where the operation's return
   kind says: a `U8` byte in A, which the target widens as any `u8`, or an
   `I16` word, which the emitter widens itself. Under
   ADR 0016 a new operation keeps its rules and refusals in a plan, and the
   case only calls its emitters: one Z80-family emitter that Game Boy and the
   Master System share, one NES emitter and one Mega Drive emitter; a target adds only the hardware
   primitives it lacks.

The library handles calls through `TryEmitCall`, `TryEmitValueCall` and
`TryEmitWordValueCall`. Background animation keeps its timers in library source. The extensions
choose the transfers that fit each machine. The SDK host's `PluginCallLowering` handles
raw statements and integer results for plugins that supply their own
lowering, even when Portable2D is absent.

`Portable2DRegistrationArchitectureTests` guards the registration.

- Only these files compare a Portable2D operation id or id set:
  - `Portable2DIds.cs`, which declares the copy;
  - `Portable2DAnalysis.PluginOperations.cs`, the collector's table,
    with the draw and width operations its operand readers ask about;
  - `SdkAudioOperationCollector.cs`, the audio collector's table;
  - `Portable2DOperationContracts.cs` and the operation families listed in
    the architecture test, which classify calls for lowering.
- Every Portable2D operation has one hook, with the same lowering, on every
  target that supports it (all but Mega Drive support every one), and the plugin
  spells no hook for a single target.
