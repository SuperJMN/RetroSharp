# Tiled Diagonal Streaming Sample

Sample Layer: `target-acceptance`

This sample exercises Game Boy diagonal camera streaming from a 40x40 Tiled map loaded with `Scene.Load(...)`. The source map keeps the full 40-row scene slice and is wider than the 32-column Game Boy background buffer, so diagonal camera movement has to stream both fresh columns and fresh rows from the Tiled scene rows.

Build the Game Boy ROM:

```bash
dotnet run --project ../../src/RetroSharp.Cli/RetroSharp.Cli.csproj -- --target gb --out diagonal-streaming.gb diagonal-streaming.rcs
```
