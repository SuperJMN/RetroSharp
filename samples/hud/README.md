# HUD Sample

Sample Layer: `portable-sdk`

Build the same HUD source for any declared target:

```bash
dotnet run --project ../../src/RetroSharp.Cli/RetroSharp.Cli.csproj -- --target gb --out hud.gb hud.rcs
dotnet run --project ../../src/RetroSharp.Cli/RetroSharp.Cli.csproj -- --target nes --out hud.nes hud.rcs
dotnet run --project ../../src/RetroSharp.Cli/RetroSharp.Cli.csproj -- --target sms --out hud.sms hud.rcs
dotnet run --project ../../src/RetroSharp.Cli/RetroSharp.Cli.csproj -- --target gg --out hud.gg hud.rcs
```

A fixed screen with a HUD of one row at the bottom: a face and a count that
goes up every half second, printed with `Hud.Print` as `$"{Face} {count:D3}"`. The program declares no
HUD: its one row comes from the highest row its `Hud.Print` calls name, 0, and
takes the screen's last row, whole: the window layer on the Game Boy, the
last background row on the Master System and the Game Gear, and on the NES
row 28, above row 29, which a television may crop and the HUD keeps blank; it
stays still since no camera scrolls. `samples/scrolling-hud` shows a HUD under a camera that scrolls.
Each print writes its cells at the next frame boundaries, as a run-time
`Text.Print` does, and the count prints only when it changes.
`font.png` holds 15 glyphs of 8x8, the digits, then `L`, `I`, `N`, `E` and
`S`, black with a light gray shadow on a transparent background, and
`face.png` is an 8x8 face in the same colors, declared with `Icon.Asset`. The build
report's `hud` entry says which rows the HUD takes and why.
