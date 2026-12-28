# Text Print Sample

Sample Layer: `portable-sdk`

Build the same text source for any declared target:

```bash
dotnet run --project ../../src/RetroSharp.Cli/RetroSharp.Cli.csproj -- --target gb --out text.gb text.rcs
dotnet run --project ../../src/RetroSharp.Cli/RetroSharp.Cli.csproj -- --target nes --out text.nes text.rcs
dotnet run --project ../../src/RetroSharp.Cli/RetroSharp.Cli.csproj -- --target sms --out text.sms text.rcs
dotnet run --project ../../src/RetroSharp.Cli/RetroSharp.Cli.csproj -- --target gg --out text.gg text.rcs
dotnet run --project ../../src/RetroSharp.Cli/RetroSharp.Cli.csproj -- --target md --out text.gen text.rcs
```

`font.png` holds 28 glyphs of 8x8 in two rows of 14, A to Z, an exclamation
mark and a question mark, black with a light gray shadow on a transparent
background, and `Font.Asset` lists their characters in the same order, left to
right and top to bottom: the glyphs' black and gray take entries of the
background palette, and a transparent pixel shows the background color, so the
shadow shows gray on all five targets. Two
`Text.Print` calls in the setup write `HELLO WORLD!` and `TEXT ON SCREEN` on the
background, drawn with the screen when the program starts. Only the glyphs the
two texts use load, after the sprite-asset tiles; the font has no space, so a
space shows the blank tile. Each target shows the same cells, 8x8 cells from the
screen's top-left corner, in the font's colors, which `RuntimeTilemapSetCases`
compares with the font's pixels, shapes and colors, on the four targets.
