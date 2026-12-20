# Portable2D `SpriteAsset` v1

This fixture establishes the pre-migration baseline for the first external
`SpriteAsset` resource slice (#781). Game Boy and NES baseline tests compile
`src/main.rcs` after explicitly passing an `SdkLibraryRegistry` containing the
local `RetroSharp.Portable2D` package and an explicit `SdkPluginRegistry` with
`Portable2DPlugin.Create()`. The [historical qualification report](../../../docs/history/portable2d-extraction/Portable2DSpriteAssetSliceQualification.md)
records reproduction commands, validation results and the production successor
brief; this fixture does not implement that successor.

The fixture declares one top-level compile-time `SpriteAsset` handle from a
cross-target PNG file (`assets/marker.png`), queries its logical width via
`Sprite.Width(Marker)`, and draws it repeatedly using runtime local variables
`(posX, posY)` inside an infinite `Video.WaitVBlank()` frame loop.

## Observable Contracts

1. **Compile-Time Folding / Evaluation:**
   `Sprite.Width(Marker)` evaluates to `8` at compile time without allocating
   runtime storage or passing a resource object across the boundary.

2. **Runtime Operands & Target Materialization:**
   - **Game Boy:** Slices the 8x8 frame into an 8x16 hardware sprite tile in
     VRAM (`$8000..$8FFF`), rebasing dynamically against background tiles.
     `Sprite.Draw(Marker, posX, posY, 0)` evaluates runtime variables `posX` and
     `posY` and populates slot 0 in shadow OAM (`$C600`, 160 bytes) with
     hardware coordinates `Y = 40` (24 + 16) and `X = 24` (16 + 8).
     Remaining slots are cleared (`Y = 0`). During VBlank, OAM-DMA transfers
     `$C600..$C69F` to `$FE00..$FE9F`. VRAM writes are applied safely during
     LCD-off or VBlank (`LY` 144..153).
   - **NES:** Slices the 8x8 frame into a 2bpp tile in pattern table 1 / CHR-RAM
     (`$1000..$1FFF`). `Sprite.Draw(Marker, posX, posY, 0)` evaluates runtime
     variables `posX` and `posY` and populates slot 0 in shadow OAM (`$0200`,
     256 bytes) with `Y = 23` (24 - 1), `X = 16`, tile index, and attributes
     `0`. Remaining 63 slots are cleared (`Y = 0xFF`). OAM-DMA transfers
     `$0200..$02FF` to PPU OAM via `$4014`. No unsafe PPU or OAM writes occur.

3. **Safety and Budgets:**
   - Game Boy: `ResetCount == 0`, `EnforceVblankVramWrites = true`, no
     `VramWrite.Unsafe` or `OamWrite.Unsafe` write, at most 400,000 cycles to reach 3 loop iterations, including boot/waits
     (observed ~347k; this observation is not an exact-cycle gate).
   - NES: `ResetCount == 1` (power-on reset only), `UnsafeOamWrites == 0`,
     `UnsafePpuWrites == 0` (via both direct CPU write log and 120-frame
     `NesVideoSafeObserver`), minimum VBlank slack > 1,000 cycles, execution
     at most 300,000 cycles to reach at least 3 loop iterations, including
     boot/waits (observed ~178k).
