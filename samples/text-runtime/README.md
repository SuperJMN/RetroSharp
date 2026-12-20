# Run-time Text Print Sample

Sample Layer: `portable-sdk`

Build the same text source for any declared target:

```bash
dotnet run --project ../../src/RetroSharp.Cli/RetroSharp.Cli.csproj -- --target gb --out text.gb text.rcs
dotnet run --project ../../src/RetroSharp.Cli/RetroSharp.Cli.csproj -- --target nes --out text.nes text.rcs
dotnet run --project ../../src/RetroSharp.Cli/RetroSharp.Cli.csproj -- --target sms --out text.sms text.rcs
dotnet run --project ../../src/RetroSharp.Cli/RetroSharp.Cli.csproj -- --target gg --out text.gg text.rcs
```

The game counts its steps, one a frame, and at step 60 prints four lines with
`Text.Print`, 64 cells in one frame, with the font of `samples/text-print`. A
print at run time never writes video memory and never waits: it copies its
glyphs into the cells the build keeps for it in RAM, and each frame boundary
moves those cells into the tilemap queue while it has room, 18 a frame on the
Game Boy, the Master System and the Game Gear and 8 on the NES, so the text
shows whole within four frames, or eight on the NES, while the game keeps a step
on every frame. Each line holds 16 cells, within one frame's writes on the targets of
18: the NES build warns at each line, naming the two frames it takes there. The
build report lists the kept cells among the compiler's storage.
