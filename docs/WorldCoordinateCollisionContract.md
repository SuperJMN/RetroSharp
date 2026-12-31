# 16-Bit World Coordinates And Collision Hits

Status: current shared contract.

This contract fixes portable coordinate meanings, byte layout, collision
sentinels, and the target return boundary. It does not define `WorldPack`
topology, banking, streaming policy, or gameplay physics.

## Scalar Contract

- Absolute world pixels, logical camera positions, map dimensions, and logical
  hardware-cell coordinates are `i16` values (non-negative inside a scene;
  camera X and screen X are signed).
- Words are little-endian: low byte at offset 0, high byte at offset 1.
- Values outside a non-repeating active scene report out of bounds (no tile);
  they do not wrap into the scene.
- AABB extents, flags, hardware buffer slots, and scroll register writes remain
  bytes after range checks and culling.
- `WorldPack` logical edge tags use the same word cell coordinate; chunk-local
  and metatile-subcell coordinates remain bytes.

| Domain | Portable range | Runtime form |
| --- | --- | --- |
| Map width/height | `1..4096` 8x8 cells, with pixel extent at most 32768 | `i16` word |
| Absolute world pixel | `0..32767` | `i16` word |
| Logical camera | signed `i16` (negative when scene is narrower/shorter than viewport) | `i16` word |
| Hardware-cell coordinate | `0..4095` | `i16` word |
| Screen X | signed `i16` relative to camera left edge; byte shortcut when provably in `0..255` | word (or byte shortcut) |
| AABB extent and flags | `0..255` / defined flag bits | byte |
| Chunk-local metatile | `0..7` in `WorldPack` v1 | byte |

A target must diagnose a `WorldPack` whose pixel extent exceeds 32768 rather
than truncating it.

## Unified Box Coordinate Contract

`SdkAabbQueryPlan` in `RetroSharp.Sdk.Portable2D` owns the single box
coordinate description (`SdkAabbBoxCoordinates`) read by every collision query
emitter (`Portable2D{GameBoy,MasterSystem,NES}Collision`, and
`MegaDriveCollision.cs` on Mega Drive) for original map reads.

- **Origin (`SdkAabbQueryOrigin`)**: `World` queries (`Scene.Aabb*`) start at
  world pixel `(worldX, worldY)`; `Camera` queries (`Camera.Aabb*`) start at
  `(cameraX + signed screenX, worldY)`.
- **Column wrap (`SdkAabbColumnWrap`)**:
  - `Bounded` — world queries and camera queries over shown-once scenes; columns
    outside `[0, activeWidth)` read no tile.
  - `CountedRound` — camera queries when every scene repeats horizontally
    (`Scene.RepeatHorizontally`); columns wrap modulo `activeWidth` both ways
    (negative and past right edge).
  - `PerActiveScene` — camera queries when activatable scenes mix repeating and
    shown-once; the active scene selects `CountedRound` or `Bounded` at run time.
- **Rows (`SdkAabbRows`)**: `World` (bounded to `[0, activeHeight)`) unless the
  query is `Camera` over a vertically repeating scene (`Scene.RepeatVertically`),
  where rows wrap modulo `activeHeight`.

Every target uses one column step taking this description, keeping a byte
screen-X entry only as a measured shortcut. In a program with no startup scene,
every collision query answers no hit (or kind `0`) until an activation commits
(`SdkAabbActiveWorld.MayBeNone`).

### Collision Results And Bounds

- `Camera.AabbOverlaps(screenX, worldY, width, height, flags)` returns `bool`;
  `Camera.AabbTiles` and `Scene.AabbTiles` return `0` or `1`.
- `Camera.AabbHitTop` and `Scene.AabbHitTop` return an 8-pixel-aligned world
  top in `0..32760`, or `-1` (`0xFFFF`) on no hit. Narrowing to `u8` is accepted
  only when the active scene contract proves the result fits in a byte (at most
  32 rows).
- `SdkAabbProbePlan` samples every 8-pixel step along each axis plus the far
  edge, row by row from top-left, so hit-top always returns the highest matching
  row. `SdkAabbQueryPlan.AlwaysMisses` folds degenerate boxes, empty flag masks,
  and flags absent from every activatable scene (including `Scene.SetTile`
  tiles) to a constant miss before emission.
- `SdkAabbWorldTiles` maps a world pixel to `(ushort)pixel >> 3`. Game Boy and
  NES cap world-pixel axes at 256 tiles (Master System and Game Gear have no
  256-tile cap), diagnosed before emission by `SceneAsset` name when scenes are
  activated. Every target caps scenes that use `Scene.Collect` or `Scene.SetTile`
  at 256 rows (`WorldCollectiblePlan.RequireCellRows`).
- Queries return collision facts only; gameplay physics remain source-owned.

### Tile Kinds And Collected Cells

A scene cell's flags byte packs collision flags in bits 0..2 (`1` solid, `2`
hazard, `4` platform) and its game-defined `TileKind` code in bits 3..7
(`0..31`). Collision queries mask bits 0..2 only.

`Scene.TileKindAt` and `Scene.TouchTiles` share one Portable2D collision
operation (`SdkWorldTileKindScanCall`), lowered by `Portable2DZ80FamilyTileTouch`
on GB/SMS/GG, `Portable2DNesCollision` on NES and `MegaDriveCollision.cs` on
Mega Drive. For a 1x1 box the low byte
returns that cell's kind (`0` outside the scene); for a multi-cell box the high
byte is an 8-row bitmask of rows that may hold a kind and the low byte is the
earliest column in those rows (`0` when a changed cell marks a row). On Game
Boy, `Scene.TileFlagsAt` (`SdkWorldTileFlagsCall`) reads a byte pixel through
the same plan as a 1-pixel box over bits 0..2.

A cell taken by `Scene.Collect` keeps its ROM collision flags (verified at
build time); `Scene.TileKindAt` and `Scene.TouchTiles` return its replacement
tile's kind.

### Changed Cells (`Scene.SetTile`)

The SDK's `ChangedBox` in [camera.rcs](../sdk/RetroSharp.Portable2D/src/camera.rcs)
reads up to 25 replacements in authored row and column order. The target
supplies the count, packed cell coordinates and flags, and reads horizontal
runs of the original map. A run uses a word column even on targets that limit
public world boxes to 256 columns. Camera queries can reach wider maps.

Scene restoration reads the list to set four pixel bounds. An insertion widens
the column bounds with its cell and takes the rows from the first and last entries.
Replacing an existing entry leaves its coordinates and the bounds unchanged.
An empty list or a box outside those bounds uses the original query.
Otherwise the SDK locates the first candidate row by binary search and
walks the changes on the box's rows; with none under the box it uses the
original query too. A camera box turns its left edge into a world column
first and then follows the same path. It
clips bounded boxes and splits a camera span that crosses the edge where
a scene repeats at that seam. An explicit camera width can set a shorter
period than the map width. In each piece it tests replacement flags and
only reads the gaps from the original map. The highest hit across both
pieces wins. The tile walk scans unchanged rectangles between edits and
adds the rows of replacements that carry a kind. It remembers two strips of
up to eight rows so alternating walks can reuse their candidate rows while
they stay within the scanned columns. A successful write or scene restoration
invalidates both strips. The walk checks each candidate tile in order, so a
collected tile returns its current kind.

`Scene.TileKindAt`, `Scene.TouchTiles`, and Game Boy `Scene.TileFlagsAt` read
changed cells through the same table, and a changed collectible cell ceases to
be collectible.

## Target Return ABI And Storage

`TargetIntrinsicReturnKind.I16` returns a complete little-endian 16-bit word
(Game Boy `HL`, Master System/Game Gear `HL`, NES `A:X`); callers must not
assume a zero high byte for word results. `U8` returns a byte in `A`.

Portable coordinates use fixed static storage; hardware registers and buffer
indexes keep their native widths. No public type names a CPU register, scroll
register, pointer, bank, mapper, heap object, or runtime structure, and no
heap allocation, GC, RTTI, or dynamic dispatch is introduced.

## Executable Evidence

- `SdkAabbQueryPlanTests`: `SdkAabbQueryPlan`, `SdkAabbBoxCoordinates`,
  `SdkAabbColumnWrap`, probe planning, and diagnostics.
- `AabbQueryConformanceCases` (run on Game Boy, NES, Master System, and Game
  Gear): world/camera bounds, active-scene switching, signed negative screen X,
  repeating/changed-cell seam splits, and mixed repeating/shown-once activation.
- `TileKindTests`, `CollectibleTests`, `SetTileTests`, and
  `WorldCoordinateCollisionContractAnalysisTests`.
