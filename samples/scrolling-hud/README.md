# Scrolling HUD Sample

Sample Layer: `portable-sdk`

Build it for the Game Boy, the NES, the Master System or the Game Gear:

```bash
dotnet run --project ../../src/RetroSharp.Cli/RetroSharp.Cli.csproj -- --target gb --out scrolling-hud.gb scrolling-hud.rcs
dotnet run --project ../../src/RetroSharp.Cli/RetroSharp.Cli.csproj -- --target nes --out scrolling-hud.nes scrolling-hud.rcs
dotnet run --project ../../src/RetroSharp.Cli/RetroSharp.Cli.csproj -- --target sms --out scrolling-hud.sms scrolling-hud.rcs
dotnet run --project ../../src/RetroSharp.Cli/RetroSharp.Cli.csproj -- --target gg --out scrolling-hud.gg scrolling-hud.rcs
```

A HUD of one row, a face and a count that goes up every half second, printed
with `Hud.Print` as `$"{Face} {count:D3}"`, stays still at the bottom of the screen while the camera
goes back and forth along the diagonal of a 40x40 Tiled map at 4 pixels a
frame on both axes, so the map streams columns and rows. On the Game Boy the
HUD is the window layer, which no camera scrolls; on the NES it is a split of
the screen at a scanline, which shows name-table rows the map leaves and takes
the MMC3 for its scanline interrupt. The build report's `hud` entry says which.
On the Master System and the Game Gear, whose background scrolls whole, the
HUD is drawn with sprites. `font.png` is `samples/hud`'s font
in black only, a color every target's palette holds: the digits, then `L`,
`I`, `N`, `E` and `S`, and `face.png` an 8x8 face in black, declared with
`Icon.Asset`. The map is `samples/tiled-gb-diagonal-streaming`'s,
drawn with the shared runner tileset, and the camera stays within it.
