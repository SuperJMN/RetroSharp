# Repeating Vertical Scroll Sample

Sample Layer: `portable-sdk`

An 80-pixel strip, 8 columns by 10 rows, declared with `Scene.Map` and
`Scene.RepeatVertically()`. The camera climbs one pixel per frame forever: the
camera Y runs past the strip's first row without a seam, a pause or a redraw,
and the same source builds for Game Boy, NES and Master System.

The ship is drawn with `Sprite.DrawWorld` at a fixed height on screen, so its
world Y follows the camera word through every wrap, and it flips while
`Camera.AabbOverlaps` finds one of the strip's rocks under it. Camera queries
count their row from the camera's top row, so they answer the same on every
period as the rows the screen shows.

The strip's 10 rows divide the 60 rows of the NES four-screen nametables, which
hold six copies of it; see `Scene.RepeatVertically()` in the
[Portable2D SDK reference](../../docs/Portable2DScenes.md) for each target's
limits.

Build the Game Boy ROM:

```bash
dotnet run --project ../../src/RetroSharp.Cli/RetroSharp.Cli.csproj -- --target gb --out repeat.gb repeat.rcs
```

Build the NES ROM:

```bash
dotnet run --project ../../src/RetroSharp.Cli/RetroSharp.Cli.csproj -- --target nes --out repeat.nes repeat.rcs
```

Build the Master System ROM:

```bash
dotnet run --project ../../src/RetroSharp.Cli/RetroSharp.Cli.csproj -- --target sms --out repeat.sms repeat.rcs
```

`GameBoyRepeatingWorldTests`, `NesRepeatingWorldTests` and
`MasterSystemRepeatingWorldTests` play five periods up and down and check every
frame: the visible rows against the strip, a one-pixel step, at most one
streamed row (none on NES), and the ship's flip against the rock under it.
