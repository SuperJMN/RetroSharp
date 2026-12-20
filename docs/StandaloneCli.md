# RetroSharp without a .NET installation

The supported standalone host in this release candidate is **Linux x64**. Its
archive includes the .NET runtime, the RetroSharp CLI, all three official game
templates, and the bundled Portable2D source and plugin. The tested local
archive is about 41 MB compressed and 95 MB installed; size changes with the
runtime and product version. No .NET SDK or runtime is required on the game
developer's machine. Authoring a managed SDK plugin still requires the .NET SDK.

## Install and create a game

Obtain `retrosharp-linux-x64-V.tar.gz` from a maintainer's local candidate
build. Replace `V` with that archive's product version. Maintainers run
`tools/standalone/package_cli.sh V` and distribute the resulting archive as a
single unit. The archive must stay together: do not copy only its executable.

```sh
version=V
mkdir -p "$HOME/.local/share/retrosharp/$version" "$HOME/.local/bin"
tar -xzf "retrosharp-linux-x64-$version.tar.gz" -C "$HOME/.local/share/retrosharp/$version"
ln -sfn "$HOME/.local/share/retrosharp/$version/retrosharp/retrosharp" "$HOME/.local/bin/retrosharp"
retrosharp --version
retrosharp --help
retrosharp templates list
retrosharp templates show minimal
retrosharp templates show platformer
retrosharp templates create platformer --name MyGame --output "$HOME/MyGame"
retrosharp "$HOME/MyGame/game.retrosharp.json"
```

Use `minimal` for fixed-screen movement, `basic` for the earlier jumping and
scrolling example, or `platformer` for variable jump, animation and enemies.
All three use `Game.Run` with editable source-owned gameplay. All three
generated manifests build GB and NES ROMs and pin the exact
`RetroSharp.Portable2D` version distributed with the CLI. The first build needs
network access to the declared NuGet feed and stores the verified package and
`retrosharp.lock.json` beside the game. The generated projects point to
NuGet.org. For a local candidate whose matching SDK has not been published,
the maintainer can provide a controlled feed containing
`RetroSharp.Portable2D.V.nupkg`; change `packageSources` in the generated game
to that feed before the first build. A local candidate archive alone does not
publish its matching SDK to NuGet.org.

`retrosharp targets` prints, as JSON, the machines the CLI builds for: each
target's id (the value of `--target` and of a manifest's `targets`), name,
aliases, ROM extension and the sidecars and reports its builds can write.

After the first successful build, keep the project's lock and `.retrosharp`
cache together to rebuild without network access:

```sh
retrosharp --offline --locked-mode "$HOME/MyGame/game.retrosharp.json"
```

`--locked-mode` rejects a changed dependency graph; `--offline` never contacts
a feed. The lock records each package's declared feed and a fingerprint of
NuGet's original source without storing local paths. Keep the lock with the
cache when moving a project. Restore validates the
NuGet graph and hashes, package paths and source mapping before loading any
declared plugin. A package with a plugin is activated
only by a direct `sdkDependencies` entry. Package props, targets and scripts are
not executed. If the feed is unreachable or the required cache material is
missing, the command fails before reporting a successful ROM build.

## Update or uninstall

Install a new version into a new version directory and repoint the
`$HOME/.local/bin/retrosharp` symlink. Rebuilds continue to use the SDK version
already pinned in each game's manifest and lock until you explicitly update
that dependency. Rebuilding the archive with a current .NET SDK is how the
maintainer updates the bundled runtime; game developers do not install that
SDK. To uninstall, remove the symlink and the corresponding version directory.
Only remove a version directory after checking no other symlink points to it.

The documentation for making games ships inside the CLI, with no repository
needed: `retrosharp guide` lists its topics (`start`, `language`, `sdk`,
`examples`, `debug`) and `retrosharp guide <topic>` prints one. The text is read from
`docs/` and the art-free samples when the CLI is built and embedded in its
assembly, so the .NET tool, the archive and the single-file executable all
carry the same guide. After a successful build whose stderr is not a terminal,
the CLI prints a line pointing to `retrosharp guide debug`.

`retrosharp debug install [--agent claude|codex|cursor] [retrosharp.json]`
registers the debugging MCP servers (`gameboy-debug`, `nes-debug`, `sms-debug`)
of the game's targets in the agent that runs it, so a new session has them.
Without arguments it detects the agent from its session variables or, failing
that, from the `claude` and `codex` commands and a `.cursor` directory; it uses
`claude mcp add --scope user`, `codex mcp add` or `.cursor/mcp.json`. The
targets come from `game.retrosharp.json` (all of them without a project).
Servers already registered are left alone and reported. It checks `dnx` (the
.NET 10 SDK) before writing anything, and when the agent cannot write its
configuration the error asks the user to approve running the command.

The traditional `dotnet tool install RetroSharp.Tool` and `dotnet new install
RetroSharp.Templates` integrations remain optional for developers who already
use .NET. The standalone CLI's `templates` commands use the same template source
as the .NET template package.

## Maintainer verification

The tool and standalone distributions use the same copied CLI resources.
`RetroSharp.Tool` packs the publish tree under `tools/net10.0/any/`; templates
and bundled SDK files have `Pack="false"` to avoid also placing them in NuGet's
generic `content/` and `contentFiles/` directories. Hidden template files remain
included. The standalone host receives these resources through its CLI project
reference and publishes them beside the executable. Do not distribute just the
host binary unless the package format embeds and extracts those resources.

Of the four release packages, only `RetroSharp.Portable2D` suppresses `NU5100`.
It loads its plugin from `plugin/net10.0/`, as specified by ADR 0002.
Placing it under `lib/` would expose it as a C# compile reference.

Local staging reads the same `nuget.packages` list in
[deployer.yaml](../deployer.yaml) as Fleet's preflight check. It requires
exactly the four release projects and checks each project's `PackageId`.
With [PyYAML installed](../CONTRIBUTING.md#development-setup),
`python3 tools/sdk_stage/stage_sdk.py --version V --feed /path/to/new-feed` builds,
tests, packs and checks all four release packages, then installs and exercises
the tool outside the checkout before exposing the local feed.

To inspect what DotnetDeployer will actually pack, run
`dotnet pack RetroSharp.sln -c Release -o /path/to/empty-directory`.
Expect one package for each of the [four release IDs](../CONTRIBUTING.md#validation-and-releases).
The AI SDK, MCP server and runner can each be packed directly with
`dotnet pack <project.csproj> -c Release`. Solution packing excludes them.

To rehearse the NuGet step alone, copy `deployer.yaml` to a temporary file
beside the solution, keep only `version` and `nuget`, then run
`dotnetdeployer --config <temporary-file> --dry-run --release-version V`
in a clean checkout. The dry run replaces the local packages in `nupkg/`
and lists the four packages it would push. Remove the temporary file afterward.

Run `tools/standalone/verify_clean_install.sh V`. It stages a matching SDK in a
controlled local feed, packages and unpacks the Linux x64 CLI, then runs the
installed executable with an empty `PATH` and an unavailable `DOTNET_ROOT`.
It creates all three official games plus the literal managed screen, scene,
audio, transition and manual consumers outside the checkout. It restores with
empty project caches, builds GB and NES, rebuilds locked/offline with the feed
moved away, checks tampered lock and archive rejection, and boots the resulting
ROMs with the existing GB/NES test CPUs. `tools/standalone/package_cli.sh V` produces the local archive under
`artifacts/standalone/`. `tools/standalone/verify_public_feed.sh <archive> [SDK-version]`
separately verifies first restore of an already published, signed SDK from
NuGet.org, its locked/offline rebuild, GB/NES boot, and rejection of a changed
archive even when its mutable `.sha512` sidecar is updated. This public-feed
check does not publish a new SDK version.

## Local packages with DotnetDeployer

Maintainers with the .NET 10 SDK and `DotnetDeployer.Tool` 1.0.67 or newer can
build local standalone packages for Linux, Windows, and macOS:

```sh
dotnetdeployer --version
tools/standalone/package_with_dotnetdeployer.sh 0.1.0
```

The script uses the same root `deployer.yaml` as DotnetDeployer.Fleet, writes to
`artifacts/standalone-dotnetdeployer/`, and always passes `--package-only` so
it does not publish a NuGet package or GitHub release. The package matrix
contains Linux AppImage/DEB/RPM, a portable single-file Windows EXE, and macOS DMG,
each for x64 and arm64. The Windows EXE and the macOS executable are
self-extracting single files: the CLI locates its runtime and SDK plugins
through real assembly paths, so the first run unpacks the bundle into the .NET
extraction directory. To build only one package, append an option such as
`--package-target deb:x64`; `--output-dir <directory>` chooses another output
directory. The standalone host project names the packaged executable
`retrosharp` (or `retrosharp.exe` on Windows); the existing `RetroSharp.Cli`
assembly name stays intact. On Linux, make a downloaded AppImage executable
with `chmod +x` before running it.

Install the tool with `dotnet tool install --global DotnetDeployer.Tool`, or
update it with `dotnet tool update --global DotnetDeployer.Tool`. Version 1.0.62
cannot generate the Linux packages due to
a ReactiveUI assembly mismatch. Version 1.0.63 uses Zafiro packages without
that UI dependency. Fleet selects the latest published tool through `dotnet dnx`.

Fleet runs the root configuration on deployment and publishes these packages
as GitHub Release assets alongside the four NuGet packages. Its project or
global secrets must supply `GITHUB_TOKEN` as well as `NUGET_API_KEY`. Validate
installation and CLI behavior on each native OS before treating a platform as
supported. The Linux x64 archive and its clean install verification above
remain the documented release candidate path.

When a Fleet deployment has published a release, its standalone packages
appear under [RetroSharp Releases](https://github.com/SuperJMN/RetroSharp/releases).
The Linux x64 DEB installs a `retrosharp` command; the AppImage can run directly
after `chmod +x` without installing the .NET runtime. Windows and macOS
artifacts require native checks before treating their behavior as verified on
those platforms. The Windows EXE includes the .NET runtime: download the file
for the computer's architecture and run it directly from a terminal, without
an installer or a separate .NET installation. .NET extracts its bundled files
to a temporary directory when the executable starts.
