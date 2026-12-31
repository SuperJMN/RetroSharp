# Effects Sample

Sample Layer: `portable-sdk`

Build the same source for any declared target:

```bash
dotnet run --project ../../src/RetroSharp.Cli/RetroSharp.Cli.csproj -- --target gb --out effects.gb effects.rcs
dotnet run --project ../../src/RetroSharp.Cli/RetroSharp.Cli.csproj -- --target nes --out effects.nes effects.rcs
dotnet run --project ../../src/RetroSharp.Cli/RetroSharp.Cli.csproj -- --target sms --out effects.sms effects.rcs
dotnet run --project ../../src/RetroSharp.Cli/RetroSharp.Cli.csproj -- --target gg --out effects.gg effects.rcs
dotnet run --project ../../src/RetroSharp.Cli/RetroSharp.Cli.csproj -- --target md --out effects.gen effects.rcs
```

A game run by `Game.Run` over a blue backdrop (`backdrop.tmj`, an empty map
with a `backgroundcolor`) shows the screen effects of `Screen.Play` and the
sprite effects of `Sprite.Draw`; see
[Screen effects](../../docs/Portable2DSprites.md#screen-effects) and
[Sprite effects](../../docs/Portable2DSprites.md#sprite-effects).

Screen: `Start` plays `Effect.FadeIn` for 60 frames, so the game begins black
and its colors come back by levels. Button `A` plays `Effect.Flash` (white for
12 frames, then the game's colors). Button `B` plays `Effect.FadeOut` (60
frames, ending black); when `Screen.IsPlaying()` stops being true, `Update`
plays `Effect.FadeIn` again.

Sprites: four faces of the same `hero.aseprite` frame, all in one sprite palette,
drawn with one effect each, from left to right:

- `Effect.Blink`: shown 4 frames and hidden 4 on every target.
- `Effect.Flash`, as a hit: `Effect.Flash` for 8 frames of every 64 and
  `Effect.None` the rest, chosen in `Draw` with `ticks < 8 ? Effect.Flash :
  Effect.None`. The SDK shares the colors of Flash and Glow (a free sprite
  palette on Game Boy and NES, sprite palette entries of their own on the
  Master System, Game Gear and Mega Drive), so while the face flashes the glowing one
  turns white as well; once the hit ends it shows its shades again.
- `Effect.Glow`: shown in its colors lightened by 0, 1, 2 and 1 shades, 4
  frames each.
- `Effect.None`: keeps its colors all the time, showing that an effect never
  changes the other sprites.

Every target builds the sample without warnings. On the Master System and the
Game Gear the pad's button 2 is `A` and button 1 is `B`.
