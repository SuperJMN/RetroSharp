# Static Drawing Sample

Sample Layer: `target-intrinsic`

Build the same static drawing source for any declared target:

```bash
dotnet run --project ../../src/RetroSharp.Cli/RetroSharp.Cli.csproj -- --target gb --out drawing.gb drawing.rcs
dotnet run --project ../../src/RetroSharp.Cli/RetroSharp.Cli.csproj -- --target nes --out drawing.nes drawing.rcs
dotnet run --project ../../src/RetroSharp.Cli/RetroSharp.Cli.csproj -- --target sms --out drawing.sms drawing.rcs
dotnet run --project ../../src/RetroSharp.Cli/RetroSharp.Cli.csproj -- --target gg --out drawing.gg drawing.rcs
dotnet run --project ../../src/RetroSharp.Cli/RetroSharp.Cli.csproj -- --target md --out drawing.gen drawing.rcs
```

Preview the emitted ROMs with RetroArch Flatpak:

```bash
flatpak run --command=retroarch org.libretro.RetroArch \
  -L ~/.var/app/org.libretro.RetroArch/config/retroarch/cores/gambatte_libretro.so \
  --max-frames=180 --max-frames-ss \
  --max-frames-ss-path=drawing.gb-retroarch.png \
  drawing.gb

flatpak run --command=retroarch org.libretro.RetroArch \
  -L ~/.var/app/org.libretro.RetroArch/config/retroarch/cores/fceumm_libretro.so \
  --max-frames=180 --max-frames-ss \
  --max-frames-ss-path=drawing.nes-retroarch.png \
  drawing.nes
```

Use `retrodebug open drawing.sms` to inspect the Master System ROM.
`MasterSystemStaticDrawingTests` checks its name table,
colors, pixels, and write windows.
The Game Gear ROM draws the Game Boy layout, which fits its 160x144 window, in the
Master System colors; `MasterSystemGameGearTests` checks it on the same machine
with `gameGear: true`.

The source exercises the static calls shared by the target lowerers:

- `Video.Init()`
- `Palette.Set(index, color)`
- `Tilemap.Set(x, y, tile)`
- `Tilemap.Fill(x, y, width, height, tile)`
- `Video.Present()`

Private `[target("...")]` helper variants, one set for each of the five
targets, keep each target's palette values, coordinates, and map dimensions
inside one physical source file. The Master System variant places the scene on
its 32x24 visible map and writes RGB222 colors (black, orange, red, white).
Target selection removes the non-matching variants at compile time, so the
sample adds no runtime dispatch or public hardware-specific API. The manifest remains the source of truth for which
targets the neutral sample identity supports.

Parameterless helper functions group the calls. Top-level `const` values and a
tile enum name the static data without changing the emitted setup work.

The NES, the Master System, the Game Gear and Mega Drive draw with their built-in tiles 1-5. The Game Boy has
no built-in tiles, so the sample declares its art as
`assets/sprites/background-tiles.png` (cloud, hill, spike, ground and brick) and its
Game Boy helpers draw tiles 6-10 through the `GbTile` enum, the tiles where a
sprite asset's art starts. The other targets carry that Game Boy-only art too
until a portable background-tile resource exists (#1423).

For the first runtime sprite/scroll loop sample, see `../../benchmarks/runner`.
