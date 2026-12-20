# Scene Strip Sample

Sample Layer: `portable-sdk`

`corridor.png` is a corridor drawn 208 pixels wide and 80 tall: a 16-pixel wall
on each side, the right one the left one mirrored, and a floor whose every
8-pixel column is the same. As drawn it fits no target's screen. `Scene.Strip`
composes it for each one instead:

```csharp
Scene.Strip("assets/backgrounds/corridor.png", border: Corridor.Wall, fill: Corridor.Floor);
```

Across the columns the screen shows, the strip lays the left wall, the floor
repeated, and the left wall mirrored: 2 + 16 + 2 columns on Game Boy and Game
Gear, 2 + 28 + 2 on NES, and 2 + 27 + 2 on Master System, whose column 0 is
blanked while the camera scrolls. The scene is `Viewport.Width / 8` columns
wide and repeats every 10 rows, so the camera climbs one pixel per frame
forever.

The ship flies from wall to wall. The game finds the walls from the viewport
and the wall width alone: `Viewport.Left + Corridor.Wall` on the left and
`Viewport.Width - Corridor.Wall` on the right, so the same source keeps it
inside the corridor on every screen.

Build the ROMs:

```bash
dotnet run --project ../../src/RetroSharp.Cli/RetroSharp.Cli.csproj -- --target gb --out strip.gb strip.rcs
dotnet run --project ../../src/RetroSharp.Cli/RetroSharp.Cli.csproj -- --target nes --out strip.nes strip.rcs
dotnet run --project ../../src/RetroSharp.Cli/RetroSharp.Cli.csproj -- --target sms --out strip.sms strip.rcs
dotnet run --project ../../src/RetroSharp.Cli/RetroSharp.Cli.csproj -- --target gg --out strip.gg strip.rcs
```

`GameBoyWorldStripTests`, `NesWorldStripTests` and `MasterSystemWorldStripTests`
render the background every frame and compare it, pixel for pixel, with the
corridor's left wall, floor and authored right wall at the expected height. They
check that it moves one pixel per frame over several periods and that the ship
reaches both walls without entering them.
