# Falling Blocks

Sample Layer: `target-acceptance`

`falling-blocks` is a compact Tetris-style game built from RetroSharp's fixed
storage, control flow, input facade, static tile resources, and runtime
`Tilemap.Set(...)` writes. The same source builds for Game Boy, NES and Mega Drive.

Build all three cartridges from the repository root:

```bash
dotnet run --project src/RetroSharp.Cli/RetroSharp.Cli.csproj -- \
  games/falling-blocks/falling-blocks.retrosharp.json
```

Controls:

- `Left` / `Right`: move, with delayed repeat.
- `A` / `B`: rotate clockwise / counter-clockwise.
- `Down`: soft drop.
- `Up`: hard drop.
- `Start`: restart after game over.

The game includes all seven tetrominoes, four orientations, board collision,
automatic fall, soft and hard drop, locking, multi-line compaction, increasing
fall speed, game over, and restart. A four-block preview to the right of the
board always shows the next piece in its spawn orientation. The compact 10x16
board and bottom border fit the complete Game Boy viewport. The meter at the
far right grows with cleared lines; NES and Mega Drive draw it with built-in tile 3, and
the Game Boy, which has no built-in tiles, with frame 1 of `assets/sprites/block.png`
(tile 8). NES carries that Game Boy-only frame in its CHR too until a portable
background-tile resource exists (#1423). Every orientation is normalized to its
visible left edge, so even the vertical I piece can occupy the board's leftmost
column without wall kicks. Under the preview, LINES and the count of cleared
lines show with `Text.Print`: the label is drawn with the screen, and the count,
`$"{game.lineCount}"`, a `u16` in five cells, is printed again when a line
clears and on restart, and shows at the next frame boundary. Game over prints
GAME OVER over the board with a run-time `Text.Print`, two lines of four cells,
which one frame writes on both targets; the restart's redraw of the board
clears it. The font `assets/fonts/font.png` holds only the glyphs these texts use:
`samples/text-print`'s letters and digits drawn in their style.

The board is a fixed `u8[160]` field in the `IGame` state; the shape table uses an initializer-inferred
fixed length, and restart clears the board through `countof(board)`. `Game.Run(ref game)` owns the frame boundary and input snapshot. Piece,
cell-position, and game state use restricted class values plus receiver methods,
which lower to the same flat fixed storage and direct operations: there is no
heap, object identity, virtual dispatch, or runtime allocation. Line compaction
updates logical storage first, then redraws each 10-cell row across two VBlanks
so the visible update remains inside the Game Boy write budget.
The four active blocks and four preview blocks keep eight explicit
`Sprite.Draw(...)` call sites because each call site owns a fixed OAM slot on
the cartridge targets; receiver helpers prepare each slot without duplicating
the coordinate and tile-to-pixel logic.
As the sample has no generated background tiles and `block` is its first sprite
asset, settled cells reuse cartridge tile `6`; this keeps their 2bpp pattern and
logical palette identical to the falling blocks.
The piece order is a deterministic seven-piece cycle rather than random input.
Wall kicks, hold, ghost pieces, sound, and a score are intentionally out of
scope for this first playable sample.

When the next piece cannot enter the board, the active piece and preview
disappear while the settled board remains visible. Press `Start` to clear the
board and begin again with the initial active piece, next-piece preview, speed,
cleared-line meter and count restored.

Runtime `Tilemap.Set(...)` remains a target-acceptance escape hatch rather than
a portable SDK guarantee. Use it only for a fixed screen in `Draw`, after
the managed frame boundary; camera/world streaming remains owned by the portable
camera and scene APIs.
