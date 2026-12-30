# RetroSharp scrolling game

A player that walks and jumps over a scrolling Tiled scene, with background
music and a jump sound. No enemies. Press `A` to jump and left/right to walk.
It builds for Game Boy and NES.

## What to change where

| To change | Touch |
| --- | --- |
| Walk speed, jump height, gravity, landing | the `Player` constants and `PlayerState` in `src/player.rcs` |
| Music, sounds, camera and the game cycle | `BasicGame` in `src/main.rcs` |
| The level | `assets/maps/level.tmx`, opened in Tiled (`assets/maps/adventure.tiled-project`); its `scene` layer is the terrain |
| Which tiles are solid | the tileset `assets/tilesets/stage1.tsx`: a tile with a collision shape is solid, and its `retrosharpCollision` property marks one-way platforms (use either in Tiled) |
| Player art, music, jump sound | `assets/sprites/`, `assets/music/`, `assets/sfx/` |

If you move the floor the player starts on, update `Player.StartY` so that
`StartY + FootOffset` is the floor's top pixel.

## What the machine fixes

- The screen is 160×144 on Game Boy and 256×240 on NES; the scene scrolls
  behind it, following the player (`Camera.Follow(player)` in `Start`).
- Art and sound exist per target: the compiler picks `player.gb.aseprite` or
  `player.nes.aseprite`, `adventure.gb.vgz` or `adventure.nes.vgz`, next to the
  portable name used in the code. An unsuffixed file serves as the fallback.
- Each sprite and each background palette has few colors; the compiler reports
  an asset that does not fit before it writes a ROM.

## Asset credits

SuperJMN created the art, map, music and sound effects in `assets/` for RetroSharp.
The template package’s MIT license covers these files.

## Build

```bash
dotnet tool install -g RetroSharp.Tool
retrosharp game.retrosharp.json              # both ROMs, in bin/
retrosharp --target gb game.retrosharp.json  # or --target nes
retrosharp check game.retrosharp.json        # diagnostics only
```

The first build restores the SDK version in `game.retrosharp.json` and creates
`retrosharp.lock.json`; commit it. For a local or private feed edit
`packageSources`. A compiler warning names the construct that costs a lot and a
cheaper form; an error says why and what to write instead.

## More

`retrosharp guide` lists the documentation's topics (`start`, `language`,
`sdk`, `examples`, `debug`) and `retrosharp guide <topic>` prints one.
Use `retrodebug` to play the game, inspect variables and capture frames.
Run `retrosharp guide debug` for setup and a script you can repeat.
