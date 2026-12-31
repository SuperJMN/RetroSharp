# Tile Switches

Sample Layer: `portable-sdk`

A switch opens a gate in a level wider than the screen. The same `gate.rcs`
builds for Game Boy, NES, Master System, Game Gear and Mega Drive.

The game declares the kind of the switch tile, as it declares any tile kind:

```c
enum TileKind { None, Switch }
```

In Tiled, the switch tile of `switches.tsj` names its kind with a string
property `kind`, `Switch`; the sky tile and the pressed switch name themselves
with a string property `name`: `sky` and `switch-on`. The gate is a solid tile
on the ground far to the right, and a pressed switch stands at the level's end,
where Tiled places it once so the scene holds its picture.

Every frame the game walks the tiles with a kind its runner's box touches
(`Scene.TouchTiles`) and calls `OnTouchSwitch` for a switch. Touching the switch
opens the gate, then shows the switch pressed:

```c
void OnTouchSwitch(TileContact contact)
{
    if (Scene.AabbTiles(Gate.X, Gate.Y, 16, 16, 1))
    {
        Scene.SetTile(Gate.X, Gate.Y, "sky");
    }
    else
    {
        Scene.SetTile(contact.column * 8, contact.row * 8, "switch-on");
    }
}
```

`Scene.SetTile` changes the cell under a world pixel to the tile Tiled names so:
the gate's cell turns into sky, which does not collide, so the runner, which
`Scene.AabbTiles` stops at solid tiles, walks through where the gate stood. The
gate is off the screen when the switch opens it, and the camera streams its
column in as sky; both changes stay while the camera scrolls far away and back,
until the level is activated again: pressing A runs `Scene.Activate(Level)`, the
gate stands and the switch is off. A change that finds no room in this frame's
queue of redraws returns false and changes nothing; the runner still touches the
switch on the next frame, so `OnTouchSwitch` tries again once the queue drains. A
refusal that lasts, such as a full change list or a column the camera streams
that already holds as many changed cells as the target redraws with it, is not
helped by trying again: the gate and the switch sit in different columns, and
the level changes only these two cells.

Build the ROMs:

```bash
dotnet run --project ../../src/RetroSharp.Cli/RetroSharp.Cli.csproj -- --target gb --out gate.gb gate.rcs
dotnet run --project ../../src/RetroSharp.Cli/RetroSharp.Cli.csproj -- --target nes --out gate.nes gate.rcs
dotnet run --project ../../src/RetroSharp.Cli/RetroSharp.Cli.csproj -- --target sms --out gate.sms gate.rcs
dotnet run --project ../../src/RetroSharp.Cli/RetroSharp.Cli.csproj -- --target gg --out gate.gg gate.rcs
dotnet run --project ../../src/RetroSharp.Cli/RetroSharp.Cli.csproj -- --target md --out gate.gen gate.rcs
```

The tiles come from `../shared/tile-switches`, drawn in four colors, one NES
background palette, and the runner from `../shared/managed-world`. See
"Changing tiles" in `../../docs/Portable2DScenes.md` for the API and its limits,
and `../../docs/Portable2DInternals.md` for what it costs.
