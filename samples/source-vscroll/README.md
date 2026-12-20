# Source Vertical Scroll Sample

Sample Layer: `target-acceptance`

This sample exercises the vertical camera path on Game Boy and Master System. It uses `Camera.SetY(y)` with a byte-backed Y value that moves by one pixel per frame, scrolls down, reverses, and scrolls back up over a scene taller than the visible 18-tile band.

The camera covers the complete 24-row source height; the backend clips
the initial VRAM window and retains the remaining rows for runtime streaming.
Past the 24th row, where the camera's walk shows rows the scene does not
have, both targets show the blank tile.

The requested position is prepared before `Video.WaitVBlank()` and `Camera.Apply()` runs immediately after it, keeping row commits inside the legal VRAM window.

Build the Game Boy ROM:

```bash
dotnet run --project ../../src/RetroSharp.Cli/RetroSharp.Cli.csproj -- --target gb --out vscroll.gb vscroll.rcs
```

Build the Master System ROM:

```bash
dotnet run --project ../../src/RetroSharp.Cli/RetroSharp.Cli.csproj -- --target sms --out vscroll.sms vscroll.rcs
```

On Master System the 28-row name table holds the visible rows plus four spare
ones, so rows stream into it as the camera wraps at 224 lines.

The sample has no NES build until NES vertical camera movement has a decided mirroring/mapper plan and a budgeted row/attribute streaming implementation.
