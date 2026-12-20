# Tiled Vertical Scroll Sample

Sample Layer: `target-acceptance`

This sample exercises vertical camera movement from a 40x60 Tiled map loaded with `Scene.Load(...)`. NES uses four-screen nametables, so the initial upload fills all four logical nametables and vertical scrolling crosses the 240-pixel coarse-Y wrap. Game Boy builds the same source and uses its row-streamed wrapped background buffer.

Build the Game Boy ROM:

```bash
dotnet run --project ../../src/RetroSharp.Cli/RetroSharp.Cli.csproj -- --target gb --out vertical-scroll.gb vertical-scroll.rcs
```

Build the NES ROM:

```bash
dotnet run --project ../../src/RetroSharp.Cli/RetroSharp.Cli.csproj -- --target nes --out vertical-scroll.nes vertical-scroll.rcs
```

Build the Master System ROM (tracked as `vertical-scroll.sms`, with its `.sms.json` functional scenario):

```bash
dotnet run --project ../../src/RetroSharp.Cli/RetroSharp.Cli.csproj -- --target sms --out vertical-scroll.sms vertical-scroll.rcs
```
