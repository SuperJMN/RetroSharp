# Tall Tiled Scroll Sample

Sample Layer: `target-acceptance`

This sample exercises vertical camera streaming from a tall Tiled map loaded with `Scene.Load(...)`. The source map is 16x40 8x8 tiles with `retrosharpSceneY = 0` and `retrosharpSceneHeight = 40`, so the loaded scene keeps the full map height, which the camera covers.

Build the Game Boy ROM:

```bash
dotnet run --project ../../src/RetroSharp.Cli/RetroSharp.Cli.csproj -- --target gb --out tall.gb tall.rcs
```

Build the Master System ROM (its functional scenario is `validation/scenarios/tiled-tall.sms.json`). The Master System shows 24 rows instead of the Game Boy's 18, so `MaxCameraY()` stops the camera at Y=128 there instead of 176:

```bash
dotnet run --project ../../src/RetroSharp.Cli/RetroSharp.Cli.csproj -- --target sms --out tall.sms tall.rcs
```
