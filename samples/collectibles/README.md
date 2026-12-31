# Collectible Tiles

Sample Layer: `portable-sdk`

A runner takes the coins of a level wider than the screen. The same
`coins.rcs` builds for Game Boy, NES, Master System, Game Gear and Mega Drive.

The game declares the kind of tile it collects, as it declares any tile kind:

```c
enum TileKind { None, Coin }
```

In Tiled, the coin tile of `coins.tsj` names its kind with a string property
`kind`, `Coin`, and the tile it leaves behind with a string property
`collected`: `sky`, the value of the sky tile's own `name` property.

Every frame the game asks for the coins under the runner:

```c
coins += Scene.Collect(runner.x, runner.y, 16, 16, TileKind.Coin);
```

`Scene.Collect` returns how many coins the box took. A taken coin turns into
sky at once, and stays sky while the camera scrolls far away and back, until
the level is activated again: pressing A runs `Scene.Activate(Level)`, and every
coin is back. The SDK remembers each coin with one bit of RAM.

Build the ROMs:

```bash
dotnet run --project ../../src/RetroSharp.Cli/RetroSharp.Cli.csproj -- --target gb --out coins.gb coins.rcs
dotnet run --project ../../src/RetroSharp.Cli/RetroSharp.Cli.csproj -- --target nes --out coins.nes coins.rcs
dotnet run --project ../../src/RetroSharp.Cli/RetroSharp.Cli.csproj -- --target sms --out coins.sms coins.rcs
dotnet run --project ../../src/RetroSharp.Cli/RetroSharp.Cli.csproj -- --target gg --out coins.gg coins.rcs
dotnet run --project ../../src/RetroSharp.Cli/RetroSharp.Cli.csproj -- --target md --out coins.gen coins.rcs
```

The tiles come from `../shared/collectibles` and the runner from
`../shared/managed-world`. See "Collectibles" in `../../docs/Portable2DScenes.md`
for the API and its limits, and `../../docs/Portable2DInternals.md` for what it costs.
