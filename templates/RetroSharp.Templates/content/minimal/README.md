# RetroSharp minimal game

A 16×16 hero on a one-screen scene. The d-pad moves it in four directions
(diagonals too) and it stays inside the screen. It builds for Game Boy and NES.

## What to change where

| To change | Touch |
| --- | --- |
| Speed, rules, extra buttons | `MyGame.Update` in `src/main.rcs` |
| Where the hero starts | `MyGame.Start` |
| What is drawn and where | `MyGame.Draw`, and `assets/sprites/hero.png` for the image |
| The background | `assets/maps/scene.tmx`, opened in Tiled (tiles come from `assets/tilesets/stage1.png`) |
| Targets and output names | `game.retrosharp.json` |

## What the machine fixes

- The screen is 160×144 on Game Boy and 256×240 on NES; `Viewport.Width` and
  `Viewport.Height` give it, so the same code fits both. The scene is 256×240
  and does not scroll, so the Game Boy shows its top-left 10×9 tiles: the scene
  keeps its floor and platforms there, and the NES shows more floor below.
- A sprite frame has three opaque colors plus transparency in `hero.png`; a
  replacement may use at most three opaque colors, and `MyGame` keeps a
  sprite of 16×16 on the screen. Put `hero.gb.png` or `hero.nes.png` beside `hero.png` for a
  variant of one target.
- Background colors are fixed by the machine too: four shades on Game Boy, and
  four colors per background palette on NES. The compiler maps tileset art to
  the Game Boy shades; on NES it warns and quantizes art that does not fit, or
  rejects it, and a `.nes.png` tileset variant gives exact NES art.
- Everything else is yours: speed and the size of the scene.

## Asset credits

SuperJMN created the art and map in `assets/` for RetroSharp.
The template package’s MIT license covers these files.

## Build

```bash
dotnet tool install -g RetroSharp.Tool
retrosharp game.retrosharp.json              # both ROMs, in bin/
retrosharp --target gb game.retrosharp.json  # or --target nes
retrosharp check game.retrosharp.json        # diagnostics only
```

The first build restores the SDK version in `game.retrosharp.json` and creates
`retrosharp.lock.json`; commit it. A compiler warning names the construct that
costs a lot and a cheaper form; an error says why and what to write instead.

## More

`retrosharp guide` lists the documentation's topics (`start`, `language`,
`sdk`, `examples`, `debug`) and `retrosharp guide <topic>` prints one.
Use `retrodebug` to play the game, inspect variables and capture frames.
Run `retrosharp guide debug` for setup and a script you can repeat. `retrosharp guide examples` also shows explicit frame control
(`Video.Init`, `WaitVBlank`, `Input.Poll`) without the managed cycle.
