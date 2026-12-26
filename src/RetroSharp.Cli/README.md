# RetroSharp.Tool

`retrosharp` compiles C#-like programs and a zero-cost 2D SDK into ROMs for the
Game Boy, the NES, the Master System, the Game Gear and the Mega Drive. An SDK call the selected
machine does not support fails with a clear diagnostic.

## Requirement

The **.NET 10 SDK** must be installed: `dotnet --list-sdks` has to list a 10.0
version. Without it, `dotnet tool install` fails with `Settings file 'DotnetToolSettings.xml'
was not found in the package`, because the tool targets .NET 10 only.

## Install

```bash
dotnet tool install --global RetroSharp.Tool
```

## Start

```bash
retrosharp --help
```

An AI agent should start with `retrosharp guide`. All the documentation travels
with the tool and needs no repository or website: `retrosharp guide` lists the topics and
`retrosharp guide <topic>` prints one.

## Build a first game

```bash
retrosharp templates create minimal --name MyGame --output MyGame
retrosharp MyGame/game.retrosharp.json
```

The ROMs are written to the project's `bin` folder. Use `retrodebug` to play
a ROM and inspect its state. Run `retrosharp guide debug` for setup and scripts.
