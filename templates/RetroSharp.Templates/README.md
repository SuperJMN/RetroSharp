# RetroSharp templates

Install this template package with `dotnet new install RetroSharp.Templates`.
It provides `retrosharp-platformer`, `retrosharp-scrolling`, `retrosharp-minimal`,
`retrosharp-source-library`, and `retrosharp-sdk-plugin`. The authoring templates
produce the standard NuGet payload consumed by the RetroSharp CLI; see
[`SdkAuthoring.md`](../../docs/SdkAuthoring.md) for the local feed, lock, and
override workflow.

`retrosharp-minimal` starts with one sprite that moves in four directions over a
one-screen scene, with state, input, and drawing through `Game.Run(ref game)`.
Each game template (minimal, scrolling, platformer) carries a README and an
`AGENTS.md`/`CLAUDE.md` that point to `retrosharp guide`. `retrosharp-scrolling` is the previous jump example, now using the
managed scene and audio services; `retrosharp-platformer` adds subpixel variable
jump, animation, and walkers that the game keeps in an `ActorSlots` pool, brings
in from Tiled and defeats with a stomp. Both keep editable player rules
and `ICameraTarget` follow. Tracking, world bounds, scroll publication and
frame service belong to the SDK.
Each generated game declares `RetroSharp.Portable2D` at the matching template
pack's release version as an `sdkDependencies` entry and restores it from NuGet.org on the first
`retrosharp game.retrosharp.json` build. Commit the generated
`retrosharp.lock.json` with your game, then use `--locked-mode` in CI. To use a
private or local feed, change `packageSources` in the game manifest.

## Game assets

SuperJMN created the game templates' pixel art, Tiled maps and tilesets, music
and sound effects for RetroSharp. All files under the three games' `assets/`
directories are covered by the template package's MIT license.

The minimal scene features a rotor drone. The scrolling and platformer levels
share a rabbit explorer, a lunar landscape, an eight-bar theme and a rising
jump sound. The platformer adds two walking robots and a descending stomp
sound. The Game Boy and NES recordings use native pulse channels for both the
score and the effects.

## Verification

To verify the packaged tool and templates from an isolated local installation,
run `tools/templates/verify_clean_install.sh` from the repository root. It
requires the .NET 10 SDK, packs a compiler-only tool and the SDK into an
isolated local feed, and does not run the generated project through the
checkout. It checks the installed templates, their exact SDK dependency and
lock, and builds both Game Boy and NES ROMs for each template.
