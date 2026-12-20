# ADR 0012: Master System numbers sprite tiles as background like NES

- Status: Accepted
- Date: 2026-10-03

> Note (2026-10-11, #1398; updated #4823): the Game Boy has no built-in tiles
> 1-5 for Portable2D programs. Its sprite asset art still starts at tile 6, so
> the numbering below holds; tiles 1-5 stay blank unless a scene's patterns use
> them or the program calls the `sprite_entry_set` hardware intrinsic without
> generated background tiles (`BuiltinTilePatterns`). See the tile layout in
> `docs/GameBoyTarget.md`.

> Note (2026-10-29, #2368): in a scene with a tileset, `Tilemap.Set` and
> `Tilemap.Fill` number tiles by the scene's tilesets on every target, from 0 as
> Tiled shows them, through a table per scene. The numbering below holds only
> for programs without such a scene. With a 16x16 or 32x32 tileset the call
> places the whole tile on the tileset's grid (#2373).

> Note (2026-12-09, #4568): all three targets now share one decision in
> `SdkStaticSetupPlan.UsesSpriteTilesAsBackground(6)` (programs with no tileset
> scene — i.e., no `SceneAsset`, `Scene.Load`, or `Scene.Strip` — whose static
> `Tilemap.Set`, `Tilemap.Fill`, or `Scene.Column` or a runtime tilemap write
> may place a tile from 6). NES mirrors sprite art into `$0000` (and advances
> `Glyphs.FirstTile` past it) only when that decision holds; Game Boy keeps
> undrawn sprite art at tile 6+ under the same condition; Master System reads
> the same decision plus its 250-tile background-table fit check.

## Context

On Game Boy and NES, sprite and background tiles share one tile memory. Tiles 0-5
are the built-in ones, and the `SpriteAsset` tiles follow from tile 6. Programs
draw sprite art as background by tile number. `push-box` draws its board with
`Tilemap.Set(x, y, tile)` over its stage art (`Tile.Wall = 6`, `Tile.Goal = 14`,
a 2x2 cell at `tile`, `tile + 1`, `tile + 2`, `tile + 3` on NES). `falling-blocks`
fills its walls with `Tile.Landed = 6`.

On the Master System, sprite patterns live at `$2000` and background patterns at
`$0000`. The target also cuts sprites into tiles of its own: it drops empty ones
and shares repeated ones. Neither the numbers nor the order match (#1152, split
from #1142).

The options were:

- **A: copy the sprite art into the background patterns** from tile 6, numbered
  as NES numbers it, with the sprite palette.
- **B: share the pattern window**, sprites at `$0000`. The target's sprite
  numbering would still differ.
- **C: a portable background-tile resource.** The SDK does not offer one, and the
  games' source would change.

## Decision

Option A, in NES's numbering. Game Boy pairs 8x16 tiles column by column, so its
numbers differ, and programs adapt per target, as `push-box` does with its cell
offsets.

It applies when a program has sprite assets and no scene whose patterns use the
tiles from 6 (`Scene.Load`, `Scene.Map` or activated scenes), and either:

- its setup draws a cell with a tile from 6, or
- a runtime `Tilemap.Set` may write one, because its tile is not a constant
  below 6.

When it applies:

- **Copy at boot.** Boot copies the sprite assets' tiles into the background
  patterns from tile 6. Assets come in declaration order. Within an asset, frame
  after frame, each frame contributes every 8x8 cell of its source frame, padded
  to 8 pixels, row by row, empty cells included. That is how NES numbers
  single-palette art in the simple form, which the `[target("sms")]` variants
  of `push-box` assume (cell offsets 1 and 2).
- **Palette.** A cell showing one of these tiles takes the sprite palette (name
  table attribute bit 3), so the art keeps its colours. Its transparent pixels
  show CRAM 16, the background's colour (see Background in
  `MasterSystemTarget.md`). Static cells get the attribute at boot; runtime
  writes get it in the VBlank queue.
- **Banked copy.** The copy is data that may live in a ROM bank, so it costs no
  fixed-region space.
- **Limit.** More than 250 tiles (6-255) is a diagnostic when the setup draws
  one of them. When only runtime writes might, the build warns and leaves the
  copy out.
- **Explicit layout.** An explicit-layout asset is numbered by its source
  frame's cells, while NES numbers each such frame by its own cells. The build
  warns about such assets.

## Consequences

- `push-box`, with its `[target("sms")]` variants, and `falling-blocks` show their
  boards from the same source.
- Game Boy and NES do not change, and neither do `sms` programs that draw no tile
  from 6 and never write one that might be.
- The sprite art is stored twice, once per numbering, and a runtime tile write
  costs a compare in the VBlank drain.
- A palette change on a sprite entry (`Palette.Set`, `Palette.Sprite`) also
  recolours these background cells, since they share CRAM 16-31.
- **Where numbering still diverges from NES:**
  - NES art split across two palettes adds overlay tiles to each frame.
  - An explicit layout numbers each frame by its own cells.
  - An `sms`-specific art variant may differ in size.
  These cases differ from NES; the build warns about explicit layouts.
- A program with a scene keeps its scene's tiles from 6 and cannot mix sprite
  tiles into the background by number.
