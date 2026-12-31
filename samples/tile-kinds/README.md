# Game-Defined Tile Kinds

Sample Layer: `portable-sdk`

The game invents its own kinds of tile and says what touching each one does.
The same `kinds.rcs` builds for Game Boy, NES, Master System and Game Gear.

The game declares its kinds as an enum, `None` first:

```c
enum TileKind { None, Mud, Wind }
```

In Tiled, each tile of `kinds.tsj` names its kind with a string property
`kind`: the second ground tile is `Mud`, which is also solid, and the sky tile
is `Wind`, an invisible gust. `level.tmj` lays a patch of mud in the ground and
a gust above it. The SDK checks the names when it compiles the map: a name the
enum does not declare stops the build.

For each kind it handles, the game writes a method, here named after it:

```c
void OnTouchMud(ref Runner body, TileContact contact)
{
    if (contact.side == TileSide.Bottom)
    {
        body.speed = Track.Walk / 2;
    }
}
```

Once per frame the game walks the tiles with a kind its box touches and calls
its method for each kind:

```c
TileTouch touch = Scene.TouchTiles(runner.x, runner.y, 16, 17);
while (touch.Next())
{
    if (touch.kind == TileKind.Mud) { OnTouchMud(ref runner, touch.contact); }
    else if (touch.kind == TileKind.Wind) { OnTouchWind(ref runner, touch.contact); }
}
```

The runner walks right at 2 px a frame, at 1 px while its feet are
in the mud and at 3 px while the wind blows through it. The game also asks
`Scene.TileKindAt(x, y) == TileKind.Mud` for the ground under the runner.

Build the ROMs:

```bash
dotnet run --project ../../src/RetroSharp.Cli/RetroSharp.Cli.csproj -- --target gb --out kinds.gb kinds.rcs
dotnet run --project ../../src/RetroSharp.Cli/RetroSharp.Cli.csproj -- --target nes --out kinds.nes kinds.rcs
dotnet run --project ../../src/RetroSharp.Cli/RetroSharp.Cli.csproj -- --target sms --out kinds.sms kinds.rcs
dotnet run --project ../../src/RetroSharp.Cli/RetroSharp.Cli.csproj -- --target gg --out kinds.gg kinds.rcs
```

The art and tiles come from `../shared/managed-world`. See "Tile kinds" in
`../../docs/Portable2DScenes.md` for the API.
