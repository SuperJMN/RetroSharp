# Cross-Target Camera Sample

Sample Layer: `portable-sdk`

This sample is the first small portability acceptance case for the 2D SDK surface. The same `camera.rcs` source builds for Game Boy, NES and Master System by using shared scene data, tick input, bounded RIGHT/LEFT horizontal camera positioning, and logical sprite drawing.

The 48-column source surface covers the complete 32-column NES viewport plus
the authored 80-pixel traversal; its eight-column visual motif repeats without
depending on a target-specific short-map fill policy.

The source also exercises the current language surface shared by both cartridge targets: enum-backed constant groups such as `Level.Width` and `Marker.ScreenX`, SDK dot-calls, `while (true)`, compound mutation, and byte-backed locals for portable camera state plus sprite draw frame and flip operands. Camera work is prepared before the frame boundary, then `Camera.Apply()` runs immediately after `Video.WaitVBlank()` so retained VRAM/PPU work stays in the legal presentation window.

Build the Game Boy ROM:

```bash
dotnet run --project ../../src/RetroSharp.Cli/RetroSharp.Cli.csproj -- --target gb --out cross-camera.gb camera.rcs
```

Build the NES ROM:

```bash
dotnet run --project ../../src/RetroSharp.Cli/RetroSharp.Cli.csproj -- --target nes --out cross-camera.nes camera.rcs
```

Build the Master System ROM (`camera.sms` is tracked, and `validation/scenarios/cross-target-camera.sms.json` is its functional scenario):

```bash
dotnet run --project ../../src/RetroSharp.Cli/RetroSharp.Cli.csproj -- --target sms --out camera.sms camera.rcs
```

The sample intentionally avoids raw target calls such as `Scroll.Set(...)`, `Tilemap.Set(...)`, `Tilemap.Fill(...)`, and `Palette.Set(...)`.

Current intentionally excluded optional features:

- This portable sample uses only horizontal `Camera.SetPosition(x, 0)`. NES vertical and diagonal free-scroll capability is covered by `../source-free-scroll/freescroll.rcs` and `../tiled-cross-target-2d-scroll/cross-target-2d-scroll.rcs`, not by this cross-target sample.
- NES seeds a two-nametable horizontal buffer from `Scene.Map(...)` for this sample and streams new columns at runtime.
- NES `Sprite.Draw(...)` accepts byte-backed frame and flip operands; palette slot remains a compile-time logical slot.
- The Master System VDP cannot flip sprites, so the marker's byte-backed flip operand makes the target add mirrored copies of its frames and tiles; the draw picks the copy at run time.
- This sample does not use collision queries, runtime animation, audio, or HUD APIs. Runner-shaped camera-relative collision and runtime animation are covered by the NES build of `benchmarks/runner/runner.retrosharp.json`; HUD, real NES audio playback, and generic world-space collision remain outside this sample.
