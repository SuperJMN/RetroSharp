# Cross-Target Tiled 2D Scroll Sample

Sample Layer: `target-acceptance`

This sample exercises bounded diagonal camera movement from a 50x60 Tiled map loaded with `Scene.Load(...)`. Signed camera coordinates advance to the horizontal map limit and reverse back toward the origin instead of wrapping. The map fits inside the NES four-screen 64x60 surface while still crossing both nametable axes; Game Boy builds the same source and uses its serialized, staggered diagonal streaming path.

On Mega Drive (`md`), run `python3 tools/roms/build_all.py tiled-cross-target-2d-scroll --target md` from the repository root.
Open `out/roms/samples/tiled-cross-target-2d-scroll.gen` and watch the map reverse at X 144, Y 144 and return to the origin.

Build the Game Boy ROM:

```bash
dotnet run --project ../../src/RetroSharp.Cli/RetroSharp.Cli.csproj -- --target gb --out cross-target-2d-scroll.gb cross-target-2d-scroll.rcs
```

Build the NES ROM:

```bash
dotnet run --project ../../src/RetroSharp.Cli/RetroSharp.Cli.csproj -- --target nes --out cross-target-2d-scroll.nes cross-target-2d-scroll.rcs
```

Build the Master System ROM (its functional scenario is `validation/scenarios/tiled-cross-target-2d-scroll.sms.json`):

```bash
dotnet run --project ../../src/RetroSharp.Cli/RetroSharp.Cli.csproj -- --target sms --out cross-target-2d-scroll.sms cross-target-2d-scroll.rcs
```
