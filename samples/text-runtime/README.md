# Run-time Text Print Sample

Sample Layer: `portable-sdk`

Build the same text source for any declared target:

```bash
dotnet run --project ../../src/RetroSharp.Cli/RetroSharp.Cli.csproj -- --target gb --out text.gb text.rcs
dotnet run --project ../../src/RetroSharp.Cli/RetroSharp.Cli.csproj -- --target nes --out text.nes text.rcs
dotnet run --project ../../src/RetroSharp.Cli/RetroSharp.Cli.csproj -- --target sms --out text.sms text.rcs
dotnet run --project ../../src/RetroSharp.Cli/RetroSharp.Cli.csproj -- --target gg --out text.gg text.rcs
dotnet run --project ../../src/RetroSharp.Cli/RetroSharp.Cli.csproj -- --target md --out text.gen text.rcs
```

The game counts its steps, one a frame, and at step 60 prints four lines with
`Text.Print`, 64 cells in one frame, with the font of `samples/text-print`. A
print at run time never writes video memory and never waits: it copies its
glyphs into the cells the build keeps for it in RAM, and each frame boundary
moves as many as fit into the tilemap queue. Mega Drive shows all 64
in one frame. Game Boy, Master System and Game Gear show 18 per frame
and finish in four frames. The NES shows eight per frame and finishes
in eight frames. Its build warns that each line takes two frames. On
Mega Drive the build report includes that RAM in the VDP publication total.
