# RetroSharp platformer

Press `A` to jump (hold it for a higher jump); left and right walk. The camera
follows the player over a scrolling Tiled level. Two walkers patrol; landing on
one bounces the player, plays a sound and defeats the walker for good. There is
music and a jump sound. It builds for Game Boy and NES.

## What to change where

| To change | Touch |
| --- | --- |
| Walk, jump, gravity, collision, animation | the `Player` and `Jump` constants and `PlayerState` in `src/player.rcs` |
| Walker behavior (speed, turning, defeat) | `WalkerRules` and `Walker` in `src/main.rcs` |
| How many walkers are in play at once | the `2` of `ActorSlots<Walker, 2>` in `src/main.rcs` |
| Stomp, music, camera | `PlatformerGame` in `src/main.rcs` |
| Terrain and where walkers are | `assets/maps/level.tmx` in Tiled (`assets/maps/adventure.tiled-project`): the `scene` layer is terrain, the `actors` layer holds the walkers |
| Art and sounds | `assets/sprites/`, `assets/music/`, `assets/sfx/` |

To add a walker, duplicate a `Walker` object in the `actors` layer; its type
names the `Walker` struct and its other properties set the fields of the same
name. A walker the camera reaches while all slots are taken waits for a free
one. If you move the floor the player starts on, update `Player.StartY` so that
`StartY + FootOffset` is the floor's top pixel.

## What the machine fixes

- The screen is 160×144 on Game Boy and 256×240 on NES; the level scrolls
  behind it. Walkers and the player use level coordinates; `enemies.Draw`
  subtracts the camera.
- Walkers live in `ActorSlots<Walker, 2>`: fixed storage, so their number in
  play is a number you choose, not something that grows.
- Art and sound exist per target: the compiler picks `player.gb.aseprite` or
  `player.nes.aseprite`, and `.gb` or `.nes` music and sounds, next to the portable
  name used in the code. `stage1.nes.png` is the level's tileset redrawn within
  the NES's four colors per palette. The compiler reports an asset that does not
  fit a target before it writes a ROM.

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
