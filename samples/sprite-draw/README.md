# Sprite Draw Sample

Sample Layer: `portable-sdk`

Build the same sprite source for any declared target:

```bash
dotnet run --project ../../src/RetroSharp.Cli/RetroSharp.Cli.csproj -- --target gb --out sprite.gb sprite.rcs
dotnet run --project ../../src/RetroSharp.Cli/RetroSharp.Cli.csproj -- --target nes --out sprite.nes sprite.rcs
dotnet run --project ../../src/RetroSharp.Cli/RetroSharp.Cli.csproj -- --target sms --out sprite.sms sprite.rcs
dotnet run --project ../../src/RetroSharp.Cli/RetroSharp.Cli.csproj -- --target gg --out sprite.gg sprite.rcs
dotnet run --project ../../src/RetroSharp.Cli/RetroSharp.Cli.csproj -- --target md --out sprite.gen sprite.rcs
```

`hero.aseprite` holds two 16x16 frames of a face: eyes open and eyes closed. Once
per frame the program waits for VBlank, polls input, walks the face one pixel
per frame while Right or Left is held, and draws three faces with
`Sprite.Draw`: the walking one, which blinks every eight frames through a
runtime frame index, and two still ones, one per frame.

Each target turns the file into its own tiles and sprite palette and draws the
metasprites through its own sprite table. The functional scenarios
`validation/scenarios/sprite-draw.{gb,nes,sms}.json` walk the face with the same
input timeline and expect the same position on those three targets.

![Three faces while walking right on Mega Drive](mega-drive.png)
