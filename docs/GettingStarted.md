# Getting started with RetroSharp

[Language reference](LanguageReference.md) ·
[Portable2D SDK reference](Portable2DSdk.md) · [Examples](GuideExamples.md)

This guide creates one project that builds both a Game Boy ROM and an NES ROM.
The `minimal` project contains one source file, one sprite and a one-screen
Tiled scene. The `basic` and `platformer` projects add scrolling levels, target
assets and gameplay.

## Install RetroSharp

The normal development route requires the .NET 10 SDK:

```bash
dotnet tool install --global RetroSharp.Tool
retrosharp --version
retrosharp templates list
```

If the tool is already installed, update it with:

```bash
dotnet tool update --global RetroSharp.Tool
```

The documentation travels with the CLI: `retrosharp guide` lists its topics
(`start`, `language`, `sdk`, `examples`, `debug`) and needs no repository.

## Playing the game from a terminal or coding agent

Use `retrodebug` to drive the controller, capture frames and inspect
variables. Start with `retrodebug --help`. For setup and a repeatable script,
see [playing and debugging at runtime](RuntimeDebugging.md).

## Create and build a game

The `minimal` template is a fixed-screen starting point: the d-pad moves one
sprite in four directions, inside the screen, over a small Tiled scene. Its
`Start`, `Update` and `Draw` methods are the places to edit state, movement and
presentation. Every created project carries a README and an `AGENTS.md` (with a
`CLAUDE.md` that imports it) that point to `retrosharp guide`.

```bash
retrosharp templates create minimal --name MyGame --output MyGame
cd MyGame
retrosharp game.retrosharp.json
```

`--output` may be a new directory or an existing empty one, including `.`:
`mkdir MyGame && cd MyGame && retrosharp templates create minimal --name MyGame --output .`.
A directory with any content is rejected.

The build writes both configured outputs:

```text
bin/minimal.gb
bin/minimal.nes
```

The first build restores the exact `RetroSharp.Portable2D` version declared by
the project and creates `retrosharp.lock.json`. Commit that lock file. Later,
`retrosharp --locked-mode game.retrosharp.json` rejects dependency drift, while
`--offline --locked-mode` rebuilds from the verified local cache without
contacting a package feed.

The other built-in starting points are:

| Template | Use it for |
| --- | --- |
| `minimal` | One sprite moving in four directions over a one-screen scene, and the managed game cycle. |
| `basic` | The earlier jump example, now with managed scene scrolling, landing, music and a jump sound. |
| `platformer` | Variable jump, animation, enemies and editable platform rules. |

Inspect a template before creating it with
`retrosharp templates show <template>`.

## The work cycle

1. Edit the sources.
2. `retrosharp check game.retrosharp.json` compiles every target without
   writing a ROM and prints the errors with their file, line and column. Add
   `--json` for machine-readable output or `--target gb` for one target.
3. `retrosharp game.retrosharp.json` builds the ROMs. While iterating, build
   one target with `retrosharp --target gb game.retrosharp.json` (or `nes`).
4. For a Game Boy session, build with
   `retrosharp --target gb --out game.gb --symbols-out game.sym game.retrosharp.json`.
   Run `retrodebug open game.gb --symbols game.sym`, then
   `retrodebug press right --frames 60` and `retrodebug screenshot play.png`.
   End the session with `retrodebug close`.

A single `.rcs` file builds without a manifest or a template:
`retrosharp --target gb --out game.gb game.rcs`. The `examples` topic of
`retrosharp guide` has complete programs to start from.

## Mega Drive

Use `retrosharp --target md --out game.gen game.rcs` for a standalone source
file, or add `md` to a project's targets. The 256×224 display supports
animated sprites, Tiled scenes and strips that scroll, a fixed text HUD, sprite
effects, FM or PSG music, PSG effects and battery-backed saves. Pad 1 provides
directions, A, B and Start. For a fixed board use `Tilemap.Fill` to lay out
the initial cells and `Tilemap.Set` to change them. A 32×32 board shows
32×28 cells at once. Use `Tilemap.SetScroll` to move the view in pixels.

## Project anatomy

A generated `minimal` project has this shape:

```text
MyGame/
├── game.retrosharp.json
├── src/
│   └── main.rcs
└── assets/
    ├── maps/
    │   └── scene.tmx
    ├── sprites/
    │   └── hero.png
    └── tilesets/
        ├── stage1.png
        └── stage1.tsx
```

`basic` and `platformer` also include `src/player.rcs`, target-specific sprites,
`assets/music/` and `assets/sfx/`.

The manifest selects targets, outputs, source files, package feeds, and the SDK
version. A minimal cross-target manifest looks like this:

```json
{
  "targets": ["gb", "nes"],
  "outputs": {
    "gb": "bin/game.gb",
    "nes": "bin/game.nes"
  },
  "packageSources": ["https://api.nuget.org/v3/index.json"],
  "sdkDependencies": {
    "RetroSharp.Portable2D": "0.1.0"
  },
  "sources": ["src/main.rcs"]
}
```

Use the version generated by your installed template rather than copying the
example version into an existing project. Source paths and output paths are
relative to the manifest.

## Understand the managed game cycle

Every executable starts at `Main`. The first template passes fixed game state
to the Portable2D cycle:

```csharp
import RetroSharp.Portable2D;

struct MyGame : IGame
{
    i16 x;
    i16 y;
    void Start() { x = 96; y = 96; }
    void Update()
    {
        if (Input.IsDown(Button.Right) && x < Viewport.Width - 16) { x += 1; }
        if (Input.IsDown(Button.Left) && x > 0) { x -= 1; }
        if (Input.IsDown(Button.Down) && y < Viewport.Height - 16) { y += 1; }
        if (Input.IsDown(Button.Up) && y > 0) { y -= 1; }
    }
    void Draw() { Sprite.Draw(Hero, x, y, 0); }
}

void Main() { MyGame game; Game.Run(ref game); }
```

`Hero` is the sprite resource, and `Level` the one-screen scene, declared
above this excerpt in the generated file. `Game.Run` owns video, the input snapshot, reachable audio service and
scene activation. `Draw` presents the state prepared by the preceding
`Update`; a game does not write a frame-maintenance loop. The template's
`src/main.rcs` has this same loop.

`Main` is always `void Main()`. A game that needs its own order of work can
write the loop in it instead of calling `Game.Run`, with `Video.Init`,
`Video.WaitVBlank` and `Input.Poll` called directly: the
[SDK reference](Portable2DSdk.md#first-frame-loop) shows one, and
[input-response](GuideExamples.md#input-response) is a complete program. Start
with `Game.Run`, and write the loop only when you need that control. A program
uses one or the other.

## Make the first changes

| Change | Where to look |
| --- | --- |
| Add movement or another button | [`Input` operations](Portable2DInput.md#frame-and-input) |
| Change player state or calculations | [Language types and declarations](LanguageReference.md#types-and-declarations) |
| Change a level | Edit the `.tmx` file in Tiled; see [scene operations](Portable2DScenes.md#scene-data-and-collision) |
| Add a sprite sheet or animation | [Sprites and animation](Portable2DSprites.md#logical-sprites-and-animation) |
| Add music or a sound | [Audio](Portable2DInput.md#audio) |
| Add enemies | [Game-owned actors](Portable2DActors.md#game-owned-actors-actorslots) |
| Change between scenes | `Scene.Activate`, see [scene operations](Portable2DScenes.md#scene-data-and-collision) |
| Add bullets or visual effects | [Shots and effects](Portable2DActors.md#shots-and-effects) |
| Show a score or text | [Text and numbers on screen](Portable2DText.md#text-and-numbers-on-screen) |
| Change the background color | [Background color](Portable2DCamera.md#background-color) |

For complete programs without art, see the [examples](GuideExamples.md); the
templates above are the examples with art.

## Next steps

- Use the [language reference](LanguageReference.md) for syntax.
- Use the [Portable2D SDK reference](Portable2DSdk.md) for game operations and
  target support.
