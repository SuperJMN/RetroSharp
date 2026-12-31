# SDK authoring and local consumption

The CLI owns package feeds, cache and the lock. RetroSharp source libraries are
source files plus `retrosharp-package.json` and `retrosharp/retrosharp-library.json`.
An SDK plugin package contains the same source payload and a managed plugin
assembly declared in its package metadata. Consumer builds read that payload;
they never run a `.csproj`, package build target, or source generator from it.
The host calls NuGet.Client restore libraries directly, so consuming a published
source library or SDK package does not require the .NET SDK on the game
developer's machine. See the [standalone CLI quickstart](StandaloneCli.md).

## A source library over hardware work

[Hardware board](../samples/hardware-board/README.md) imports only
`Tiny.Board`. From the repository root, build each profile with the bundle
disabled.

```sh
for target in gb nes sms gg md
do
    retrosharp --target "$target" --no-default-libraries samples/hardware-board/board.retrosharp.json
done
```

The project's `libraryPaths` points to `lib`, and `libraries` selects the import.
The language binds the ordinary source methods and their `[target]` variants.
The SDK host resolves five `[intrinsic]` declarations against each target's
hardware catalog. The library translates coordinates, chooses palette bytes
and uses the Right bit of `pad_read`. The machines publish sprite entries and
drain cell and palette writes at `vblank_wait`. No managed plugin is needed.

## Package matrix and compatibility

| Use | Packages from the same staged release | Role |
| --- | --- | --- |
| Build/play bundled examples | `RetroSharp.Tool` | CLI and bundled Portable2D source/plugin |
| Create and build starter games | `RetroSharp.Templates`, `RetroSharp.Tool`, `RetroSharp.Portable2D` | Templates pin the coherent SDK package at the release train version and restore it on first build |
| Build/play with explicit SDK dependency | `RetroSharp.Tool`, `RetroSharp.Portable2D` | CLI and one coherent source+plugin SDK product |
| Author a managed SDK plugin | `RetroSharp.Sdk.Plugin.Abstractions` plus the tool for testing | Compile-time `net10.0` reference; the host supplies the contract at run time |

All four official NuGet packages share one release version V: `RetroSharp.Tool`,
`RetroSharp.Portable2D`, `RetroSharp.Templates`, and
`RetroSharp.Sdk.Plugin.Abstractions`. `Directory.Build.props` supplies the
local default; the release pack uses the same `-p:Version=V` for every project.
During pack, the Portable2D package descriptor and the generated game and SDK
authoring templates are stamped from V without changing their source files.
The plugin contract remains `0.5.0-preview.1` (PE assembly version `0.5.0.0`)
until its binary interface changes. It is an ABI identifier, not the NuGet
package version. The nominal compiler ABI is `sdk-plugin-static-v2`.
The binary contract is experimental: rebuild a plugin and update its package
descriptor when the contract version or PE assembly version changes. A tool
update with the same contract version does not itself require recompilation.
Source API changes may require edits to games and source libraries even when
the managed ABI stays unchanged. Product package upgrades are explicit
dependency changes and should be tested on every target the game builds for.

Run `python3 tools/sdk_stage/stage_sdk.py --version V --feed /absolute/new/local-feed` from
a clean committed checkout with [PyYAML installed](../CONTRIBUTING.md#development-setup)
to prepare the release candidate. It checks Fleet's four projects in
[deployer.yaml](../deployer.yaml) and their package IDs, builds the
solution, runs every .NET test project through `tools/test/suite.py full --gate`
without rebuilding, packs the same revision, then installs and compiles a
consumer using only the staged feed. The clean-install template check uses a
compiler-only tool and builds all three generated games for Game Boy and NES
with the SDK from that feed. It publishes the local feed directory
atomically after every check passes. A failed or interrupted run leaves the
requested feed absent. This is local staging only; public publication and
post-publication feed verification are separate release work in #451.
Some older public `RetroSharp.Portable2D` packages, including `0.0.649`, lack
the complete SDK layout. A public package with the new layout can be consumed
independently, but generated games require the exact SDK version V matching
their distributed tool and templates. Local staging does not publish that V to
NuGet.org.
The release workflow uses GitVersion to set V. Before public publication,
verify the four `.nupkg` versions, Portable2D descriptor and template pins all
equal that V. A generated game's lock retains its current SDK version until the
author explicitly runs:

```sh
retrosharp deps update game.retrosharp.json RetroSharp.Portable2D V --sdk
```

Upgrading the compiler alone does not silently change the game's SDK package.

## Start outside the compiler checkout

Install the template pack (`dotnet new install RetroSharp.Templates`), then
create a source-only library with `dotnet new retrosharp-source-library -n AcmeSource`,
or a source+plugin SDK with `dotnet new retrosharp-sdk-plugin -n AcmeSdk`.
Edit the generated `retrosharp/src/api.rcs`. The source-only package
needs no .NET build while editing. For an SDK plugin, restore the exact
`RetroSharp.Sdk.Plugin.Abstractions` package from the same staged feed and
run `dotnet build -c Release` and `dotnet pack -c Release --no-build`.
`RetroSharpContractPath` remains a local override for offline experiments.
The generated plugin project has no compiler project
references. Rebuild and start a new CLI process after changing plugin code;
assembly hot reload within one process is not supported.

Comment every type, member and function a game can use. Editors show the `//`
line comments directly above a declaration in hover, completion and signature
help (see [Language server](LanguageServer.md)), so they are the API reference a
game author reads while typing. Say what the declaration does, each
parameter's meaning and unit (pixels, tiles, frames, scene or screen
coordinates), its range, what it returns, and the limits or costs a target
imposes. The comment must touch the declaration, or its attribute line: a blank
line in between detaches it. The bundled Portable2D and Kinematics sources
follow this, and a test keeps every one of their declarations documented.

Pack into an isolated local feed with `dotnet pack -c Release -o feed`. Declare
that feed in the consumer's `packageSources`, relative to its project. A
consumer project can use either exact-version map:

```json
{
  "targets": ["gb", "nes"],
  "sources": ["main.rcs"],
  "packageSources": ["../feed"],
  "packageDependencies": { "AcmeSource": "1.0.0" },
  "sdkDependencies": { "AcmeSdk": "1.0.0" }
}
```

`packageDependencies` supplies source only. `sdkDependencies` explicitly
activates a coherent source+plugin product. Transitive SDK packages stay
passive. To import a passive SDK, add it directly to `sdkDependencies`.
The error (RS3004) points to the requesting `import` or `libraries` entry.

In `retrosharp-library.json`, declare each resource factory once per package,
including factories the package's plugin provides. Group its overloads in
`forms`. A duplicate (RS3400) points to the repeated `factory` value.
Each requirement effect names one extern through `intrinsicId` and binds
that extern's parameters. RS3400 points to the invalid operation or binding.
Two packages that declare an effect for the same operation conflict (RS3404).

## Manage and inspect dependencies

```sh
retrosharp deps add game.retrosharp.json AcmeSource 1.0.0
retrosharp deps add game.retrosharp.json AcmeSdk 1.0.0 --sdk
retrosharp deps update game.retrosharp.json AcmeSdk 1.0.1 --sdk
retrosharp deps remove game.retrosharp.json AcmeSource
retrosharp deps restore game.retrosharp.json
retrosharp deps inspect game.retrosharp.json --offline --locked-mode
retrosharp --offline --locked-mode game.retrosharp.json
```

Add, update and remove stage restore before changing the project, then commit
the project and lock under a project-scoped lock. A recovery journal preserves
the prior bytes if the process stops between the two file moves; the next
build or dependency command restores that prior pair before reading it. An
ordinary error also rolls back. Filesystem and hardware durability still depend
on the host's storage guarantees. Edit commands reject `--offline` and
`--locked-mode` because they intentionally change the graph. To keep project
comments intact, add, update and remove refuse to rewrite a commented manifest
(`RS3004`). Edit the dependencies in the manifest and run
`retrosharp deps restore game.retrosharp.json` to refresh the lock.
Build with `--locked-mode` to reject graph drift and
`--offline` to require material already present in the project-local
`.retrosharp/packages` cache. `deps inspect` reports package origin, resolved
version, manifest path, activation, targets, ABI/contract for active plugins,
capabilities and a dependency chain. Inspecting an active plugin executes its
trusted descriptor in the current process; use a new process after edits.

A build, `check` or a dependency command points to the file and JSON value
that needs repair. For a bad `target` or `targets` entry (`RS3001`), choose
a name from `retrosharp targets`. For a missing importer (`RS3001`), check
the resource’s `importer` and add its SDK to `sdkDependencies`. An importer’s
error about the contents of the asset points to the asset itself.

| Code | Where to look and what to do |
| --- | --- |
| `RS3400` | Correct the highlighted entry in `retrosharp-library.json`. |
| `RS3401` | Restore the missing SDK file or correct its declared path. |
| `RS3402` | Choose one of the library's supported targets or a library for your target. |
| `RS3403` | Correct the highlighted field in `retrosharp-package.json` or rebuild against the indicated host contract. |
| `RS3404` | Remove the import that closes a cycle, or keep just one provider of the conflicting operation, import or plugin. |
| `RS3405` | Check the entry in `retrosharp.lock.json`. Run `retrosharp --restore` to refresh a stale lock. |
| `RS3406` | Check the indicated package in the project cache, clear stale material and restore. |
| `RS3407` | Repack the product without unsafe paths, build content or native DLLs. Match each managed DLL to its declared entry. |
| `RS3408` | Check the project’s exact versions, package sources and dependency chains. |
| `RS3410` | Check the name in the `import` directive or `libraries` entry and add the package to the project. |

An unreachable feed or timeout can have no file to point to. The CLI reports
the problem as text. Use `--sdk-plugin-diagnostics` with a build for runtime
details of a plugin loading failure.

## Select a local product for a game

```json
{
  "localOverrides": { "AcmeSdk": "../AcmeSdk" }
}
```

The path resolves relative to this project, not the shell's working directory.
It names the product directory containing `retrosharp-package.json` and its
source manifest; SDK products must also contain the declared plugin and private
DLL closure. A source-only override can be edited and rebuilt as a game without
running dotnet. An SDK plugin override uses the packed layout and must be
rebuilt after plugin changes. It replaces the source and plugin together and
does not modify the published dependency or lock. Remove `localOverrides` to
return to the pinned package. An override the build cannot use is an error
where it lies: on the project's `localOverrides` entry when it names no direct
dependency or its product disagrees with the pin (`RS3004`) or lacks
`retrosharp-package.json` (`RS3002`), and in the product's
`retrosharp-package.json` (`RS3403`) or library manifest (`RS3400`) otherwise.

Locked builds reject local overrides by default. For a deliberate project-wide
exception, set `"allowLocalOverridesInLockedMode": true` in that same project.
CI should usually omit the exception so a developer's local path cannot enter a
release build.

## Text sinks

A function that shows text takes it through a parameter whose type is a *text
sink*: a struct marked `[text_sink]`. A caller then passes it a string or
interpolated text, `$"SCORE {score:D6}"` (`RetroSharp.Language.md`, section 11,
"Interpolated text"). The compiler binds the sink's members by name and lowers
each call to them in order, so the SDK's own code formats every number, with
no string or buffer built:

```csharp
[text_sink] struct TextLine
{
    u8 column;
    u8 row;

    void Begin(u8 x, u8 y) { column = x; row = y; }
    void Text(string text) { /* write the characters */ }
    void Unsigned(u16 value, i8 alignment, u8 digits, u8 radix, u8 width) { /* digits of value */ }
    void Signed(i16 value, i8 alignment, u8 digits, u8 width) { /* '-' and the digits */ }
    void Value(IconAsset icon) { /* the icon's cell */ }
}

static class Text
{
    static void Print(u8 x, u8 y, [text_sink_args("x", "y")] TextLine text) { }
}
```

- `Begin` starts every text and takes the arguments that `[text_sink_args]`
  names, as strings, from the parameters written before the sink parameter (the
  argument a call passes, or the default value), in
  its order; without the attribute it takes none. `Text` writes a segment and a
  `string` hole. `Unsigned` writes a `u8` or `u16` hole and any hole in
  hexadecimal (a signed one as the bits of its width), and `Signed` an `i8` or
  `i16` one. `alignment` is the width, negative to align left, `0` for none;
  `digits` is the least number of digits, `0` for none; `radix` is 10 or 16;
  `width` is the characters of the hole's widest form: its alignment's, or its
  least digits or the digit count of its proven value range (falling back to its
  type's most: 3 for a byte and 5 for a word in decimal, 2 and 4 in
  hexadecimal), with one more for the sign when a signed decimal range can be
  negative, whichever is more. A sink that keeps a place for each hole, as
  `Text.Print` keeps screen cells, keeps that many, so a shorter value leaves
  no stale character. `Value` writes a hole whose type matches one of the
  sink's single-parameter `Value` instance methods (concrete or generic, such
  as `Value(IconAsset)` or `Value<const N>(u8 text[N])`), which no width or
  format goes with, as `Text.Print` shows an icon (`$"{Face} {lives}"`) or a
  dynamic character buffer (`$"{row0}"`); a hole of any other type is an error
  at it that names the types the sink shows.
- A sink needs only the members its callers' text uses: one a call needs and the
  sink does not declare is an error at that call (RS1148) naming the member to
  declare. `[text_sink_args]` names as many parameters as `Begin` takes, and
  not the receiver of a receiver function, which `Begin` cannot take; a
  function takes text through one sink parameter. Each is an error at the
  declaration (RS1148). A sink that wraps another, as `HudLine` wraps
  `TextLine`, may write more than one part in a member (a prefix in `Begin`)
  or none, and a function that takes a sink may add to the text before it
  prints it. Every print of a text shows every part of it, so a part written in
  an `if` or a loop, or after a print of the text, is an error at the call that
  passes it (RS1148), and so is a print of a text whose `Begin` writes no
  start.
- A text starts once, where a call writes it. A function passes on the text
  its sink parameter took, or a sink a field of it holds (`text.line`, which
  the holder's `Begin` started). It passes that parameter with the start it
  was written with: the parameters its `[text_sink_args]` names, which the
  function does not write, go to those the receiving parameter names, in order.
  For example, `void Title(i16 font, i16 x, i16 y, [text_sink_args("font",
  "x", "y")] TextLine text) { Text.Print(font, x, y, text); }`. Passing it
  with another start, such as `Text.Print(font, x, y + 1, text)`, or passing
  a sink no call wrote text to (one the program fills by calling its members
  itself), is an error at that call (RS1148): choose where the text shows at
  the call that writes it.
- The sink is a struct without type parameters and not `static`; the program
  writes all its text through one instance of it, a static field the compiler
  declares and the build report lists in `compilerStorage`. A function with a
  sink parameter returns `void`, and the call runs after the sink's calls, with
  the instance as that argument, so the function finishes the text (flushes
  it, for instance) from the sink's fields.

## Post-link sidecars and tracked storage

A program analyzer (`SdkPluginProgramAnalyzer`) runs before target memory
allocation. When a plugin needs to emit a metadata or tooling sidecar that
contains final linked RAM addresses, it registers tracked static storage and a
post-link renderer during analysis:

- `SdkPluginProgramAnalysis.TrackStorage(place)` accepts a static/global
  storage root (or a non-indexed field path rooted at one) from `View` and
  returns an opaque `SdkPluginTrackedStorage` handle. Locals, parameters,
  indexed sub-paths, non-static fields, compile-time resources/constants, and
  unknown symbols throw `SdkPluginContractException`. The language frontend
  pins each tracked root against dead-static-field pruning (`DropUnnamed`) so
  externally observed fields (such as write-only or host-written fields) are
  never stripped, folded, or reused, and records the source layout tree before
  fixed-union erasure.
- `SdkPluginProgramAnalysis.DeclareSidecar(suffix, render)` registers a
  post-link sidecar. `suffix` is appended to the full ROM file name
  (`<rom-file-name><suffix>`, e.g. `game.gb.meta.json`, `game.nes.meta.json`)
  beside the emitted ROM on `gb`, `nes`, `sms` and `gg` (Mega Drive rejects a
  build whose plugin declares a sidecar), so multi-target builds with shared ROM stems do not collide. `suffix` must start
  with `.`, have no leading or trailing whitespace, no path separators, no `..`
  traversal, no trailing `.`, and no illegal filename characters, and must be
  unique (case-insensitively) across all active plugins in the build.
  Violations throw `SdkPluginContractException`.
- `render` returns an `SdkPluginSidecar`: `SdkPluginSidecar.OfText(text)` is the
  file `<rom-file-name><suffix>`; `SdkPluginSidecar.OfFiles(files)` is the
  directory `<rom-file-name><suffix>`, which each build replaces whole, holding
  each `SdkPluginSidecarFile` at its path in it (`/`-separated segments, none
  empty, `.` or `..`, each path once case-insensitively, none inside another
  file's path): `SdkPluginSidecarFile.OfText(path, text)`, or
  `SdkPluginSidecarFile.CopyOf(path, file)`, a copy of a file by its full path,
  which the CLI reads as it reads the build's inputs, so `--inputs-out` names
  it. `SdkPluginProgramAnalysis.ProjectFile(path)` gives the full path of the
  file the program names by `path`, resolved as a resource's path, or null when
  no file is there. RetroSharp.AI writes the game's catalog this way
  (`docs/AIMcpServer.md` "Game bundles").
- After the target links the ROM, the CLI checks all output paths of the build
  (ROM, plugin sidecars, `--symbols-out`, `--runtime-abi-out`, and
  `--build-report-out`, across all targets in a multi-target build) for
  collisions before writing, then invokes `render` with a read-only
  `SdkPluginLinkedOutput` carrying `TargetId`, `RomFileName`, `Regions`
  (`Name`, `BusStart`, `Size` — e.g. GB `WRAM` `0xC000`/`0x2000`, NES `RAM`
  `0x0000`/`0x0800` plus `PRG-RAM` `0x6000`/`0x2000` when cartridge PRG-RAM
  holds volatile storage, SMS/GG `RAM` `0xC000`/`0x2000`), raw `Symbols` (matching
  `--symbols-out`), `Resolve(tracked)`, and `LibraryStorage`.
- `LibraryStorage` holds the RAM an SDK library's lowering keeps for itself and
  publishes for tools, as `SdkPluginLinkedStorage` trees by the name the
  library gives each. Each target fills it from the data its own lowering
  uses, so a plugin reads no runtime symbol names for it. Portable2D publishes
  `Scene.SetTile` for a program that calls it: a struct of `count` (the changes
  in use), `changes` (entries of the changed cell's `column` and `row` in the
  scene, whose rows count from the map row its slice starts at, and its
  `tile`, whose enum members are the tiles' Tiled names). For a program that
  activates scenes it publishes `Scene.Activate`, the active scene's byte, of
  type `SceneId` (the target's runtime scene id, not the `SceneAsset` selector
  value), whose enum members are the scenes' `SceneAsset` names: the change
  list and the collectible bits are that scene's. For a program that calls
  `Scene.Collect` in scenes that hold collectibles it publishes
  `Scene.Collect`: a struct of one field per collectible of each scene, named
  by its index, each a `Collectible` of `scene` (a `SceneId` constant, the
  value `Scene.Activate` holds for it, whose enum member names it; left out in
  a program that activates no scenes), `column` and `row` (constants, counted
  as the change list counts them), `kind` (a constant of its `TileKind` code,
  whose enum member names it), `collected` (a `TiledGid` constant, the global
  id in the scene's map of the tile a taken one shows, whose enum member is
  that tile's Tiled name), `taken` (the byte that holds
  its bit) and `mask` (the constant mask of that bit, set once it is taken
  while its scene is active). Portable2D also publishes
  `Scene.Memory` for a program whose scenes remember cells: a struct of one
  field per byte of the scenes' memory, named by its index, each a
  `RememberedCell` of `scene` (a constant of the scene's `SceneAsset` value,
  whose enum member names it), `column` and `row` (constants, counted as the
  change list counts them) and `tile` (the byte, whose enum members name the
  tile each value shows; a value with none shows the authored tile).
- `SdkPluginProgramAnalysis.PublishStorage(name, place, describe)` publishes
  RAM that a document the analyzer adds keeps: `place` is the qualified name
  of a static field such a document declares, which the host resolves once it
  binds the program with the documents and keeps from pruning, as
  `TrackStorage` does a place of `View`. After link, `describe` gets the
  linked output with what the targets publish and the field's resolved layout,
  and returns the tree published under `name` in `LibraryStorage`, beside the
  targets'. A tree may hold `Constant` nodes (`SdkPluginLinkedStorage.Constant`):
  a `Value` the build fixes, in no RAM, with enum members that name it, as
  DWARF's `DW_AT_const_value` describes a variable a debugger reads without
  memory. `SdkPluginLinkedStorage.Scalar` builds a leaf whose type is its wire
  type, sized by it, and `SdkPluginLinkedStorage.Struct` a struct of fields
  at addresses of their own, with no region, address or size of its own. A
  place that is no static field of the analyzer's documents, a name published
  twice or one a target publishes throws `SdkPluginContractException`.
- `Resolve(tracked)` returns a single uniform `SdkPluginLinkedStorage` tree
  carrying `Kind`, `TypeName`, scalar `WireType` and `EnumMembers`, `Region`,
  CPU bus `Address` (or `null` when an aggregate is empty or spans
  non-contiguous RAM), `Size`, struct `Fields`, per-leaf array `Address` +
  `Stride` + `Length` (layout-independent), and fixed union `Tag` + per-case
  layouts, so no plugin ever depends on internal lowering names
  (`__rs_union_*`, `Class::field`) or re-derives enum storage rules.
- The returned text is written as UTF-8 without BOM and reported as
  `Wrote <suffix> sidecar: <path>`. Keep `render` deterministic so identical
  build inputs produce byte-identical sidecars.
