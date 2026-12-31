# Tiled Vertical Scroll Sample

Sample Layer: `target-acceptance`

This sample exercises vertical camera movement from a 40x60 Tiled map loaded with `Scene.Load(...)`. NES uses four-screen nametables, so the initial upload fills all four logical nametables and vertical scrolling crosses the 240-pixel coarse-Y wrap. Game Boy builds the same source and uses its row-streamed wrapped background buffer.

On Mega Drive (`md`), run `python3 tools/roms/build_all.py tiled-vertical-scroll --target md` from the repository root.
Open `out/roms/samples/tiled-vertical-scroll.gen` and watch the map reverse at Y 240 and return to the origin.

Build the Game Boy ROM:

```bash
dotnet run --project ../../src/RetroSharp.Cli/RetroSharp.Cli.csproj -- --target gb --out vertical-scroll.gb vertical-scroll.rcs
```

Build the NES ROM:

```bash
dotnet run --project ../../src/RetroSharp.Cli/RetroSharp.Cli.csproj -- --target nes --out vertical-scroll.nes vertical-scroll.rcs
```

Build the Master System ROM (its functional scenario is `validation/scenarios/tiled-vertical-scroll.sms.json`):

```bash
dotnet run --project ../../src/RetroSharp.Cli/RetroSharp.Cli.csproj -- --target sms --out vertical-scroll.sms vertical-scroll.rcs
```
