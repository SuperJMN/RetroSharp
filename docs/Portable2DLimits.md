# Limits per target

[Portable2D SDK reference](Portable2DSdk.md)

What each console supports, its limits, and what makes a build fail.

## Target Support

The table gives the Game Boy and the NES. The
Master System and the Game Gear support every area in it but
`Scene.TileFlagsAt`, with four palette slots as the NES;
[World limits per target](#world-limits-per-target) gives their figures.

| Area | Game Boy | NES |
| --- | --- | --- |
| Frame/input/audio | Supported. | Supported. |
| Word camera X/Y and streamed Tiled scenes | Supported. | Supported through two- or four-screen buffering and automatic mapper selection, within the limits of the NES (no scene taller than 60 rows under a camera that moves vertically or a packed one that moves horizontally, and a band that is not static only in a scene at most 30 rows tall or one the camera never moves horizontally over). |
| Typed logical sprites | Supported. | Supported, with NES palette overlays. |
| Logical palette slots | Background `0`; sprite `0..1`. | Background and sprite `0..3`. |
| Native Tiled animation | Supported. | Supported. |
| `ActorSlots`, Tiled spawns and contact queries | Supported. | Supported. |
| Tiled triggers (`Triggers.Update`) | Supported. | Supported; a door's scene switch keeps the NES limits on activated scenes, such as a background of at most 256 tiles per scene and at most 255 scenes. |
| Collectibles (`Scene.Collect`) | Supported, plain or packed, also in scenes whose rows the camera streams, and in scenes wider than 256 columns of 8x8 cells; a scene at most 256 tiles tall, as on every target (#2294, #1691). | Supported in scenes the camera scrolls sideways, plain or packed, wider than 256 columns of 8x8 cells too; also in a scene the camera scrolls vertically, within the camera's own limit on the scene's height (#1520). |
| Changing tiles (`Scene.SetTile`) | Supported, plain or packed, also in scenes whose rows the camera streams; a scene at most 256 tiles tall, as on every target (#1691). | Supported in scenes the camera scrolls sideways, plain or packed, or fixed scenes, without an animation that rewrites runs, and with several background palettes on 16x16 cells on the attribute grid over every kind of scene (#3709, #3996); also in a scene the camera scrolls vertically, within the camera's own limit on the scene's height (#1520). |
| Scene AABB (`Scene.AabbTiles`, `Scene.AabbHitTop`) | Supported. | Supported. |
| Generic `Scene.TileFlagsAt` | Supported. | Not supported. |
| Covering the scene (`Scene.Cover`) | Supported, with no frame without a picture. | Supported over every kind of scene, with at most 4 and 15 frames without a picture (#3747, #3974). The Master System and Game Gear cover a scene, with at most 4 and 10 frames without a picture (#3746, #3942). |
| A dialogue box (`Scene.Cover(rows)`) | Supported, above the HUD, with no frame without a picture (#3704). | Supported over every kind of scene, on the scene's cell grid, a column a frame, with no frame without a picture (#4013, #3996). The Master System and Game Gear build it over every kind of scene, on the scene's cell grid, a row a frame, with no frame without a picture (#4012, #3996). |
| Camera-relative collision | Supported. | Supported. |
| Vertical repeat (`Scene.RepeatVertically`) | Supported on the raw camera path. | Supported when the height divides 60 rows, through the four-screen nametables. |
| HUD (`Hud.Print`) | The window layer, under any camera. | The screen's last background rows, under a camera that does not scroll the map; a split of the screen, on an MMC3 cartridge, under one that does. |
| Screen effects (`Screen.Play`) | Supported, three levels to black. | Supported, four levels to black. |
| Sprite effects (`effect:` of `Sprite.Draw`) | `Blink`, `Flash` and `Glow`, in the sprite palette no draw uses; without one, `Flash` and `Glow` draw as `Blink`. | `Blink`, `Flash` and `Glow`, in the sprite palette the placed draws leave unused; without one, `Flash` and `Glow` draw as `Blink`. |
| `Random` | Supported. | Supported. |
| Saved progress (`Save`) | Supported: an MBC1 cartridge with 8 KiB of battery-backed RAM. | Supported: the MMC3 with 8 KiB of battery-backed PRG-RAM and four-screen nametables, which emulators and flash cartridges run and no stock board is. |

## What Mega Drive does not support

The build stops at these calls:

- `Scene.Column`, `Scene.Flags` and `Scene.Map`: load a Tiled map with
  `Scene.Load`, or use `Scene.Strip`;
- `Scene.RepeatVertically` and `Scene.RepeatHorizontally`;
- `Scene.TileFlagsAt`, which only the Game Boy has;
- `Palette.Set`: use `Palette.Background` or `Palette.Sprite`;
- `Camera.SetLookahead`, `Camera.SetFollowWindowX`, `Camera.SetFollowWindowY`
  and `Camera.SetFollowBottomLock`: use `Camera.SetFollowProfile` or
  `Camera.SetFollowWindow`.

Its build report has no `sprites`, `fonts` or `hud` section, and it writes no
capacity report.

## Mega Drive limits

- Sprites, map and window share 1,535 patterns of 8x8 and four palettes of 15
  colors plus the transparent one.
- An animated tile is at most 4 cells of 8x8.
- `Scene.Collect` and `Scene.SetTile` redraw up to 16 cells of 8x8 in a vertical
  blank between them, such as four 16x16 coins. As on the other targets, what
  finds no room stays for a later call, and a scene keeps at most 25 changes.
- `Tilemap.Set`, `Tilemap.Fill` and `Tilemap.SetScroll` draw a board on a plane
  of 256x256 pixels, in a program without a scene.
- `Scene.Strip` scrolls vertically only, and has no tile queries, `Camera.Y` or
  `Camera.ScreenY`.

## World limits per target

The limits a scene meets on each target, in one place; the sections linked
hold the details and the diagnostics. Mega Drive has other limits, listed in
[Mega Drive limits](#mega-drive-limits).

| Limit | Game Boy | NES | Master System | Game Gear |
| --- | --- | --- | --- | --- |
| Scene size | At most 32767 pixels each way on every target ([Scene size](Portable2DScenes.md#scene-size)); a scene smaller than the screen shows once, centred, on every target ([Repeating scenes](Portable2DScenes.md#repeating-scenes)) | Under a camera that moves vertically, or a packed one that moves horizontally, at most 60 rows of 8x8 ([Target Support](#target-support)) | No limit of its own | No limit of its own |
| Tile sizes | Any multiple of 8 pixels each way, square or not, 32x32 included since #1663, on every target; `Scene.Collect` and `Scene.SetTile` take tiles of 8, 16 or 32 pixels each way, the scenes whose tiles `Scene.SetTile` changes share one tile size, and a changed cell's tiles fit the vertical blank's queue: at most 16x32 or 32x16 ([Changing tiles](Portable2DScenes.md#changing-tiles)); here, an animated tile is at most 6 cells of 8x8 | A changed cell is at most 16x16; activated scenes the camera streams share one tile size | An animated tile is at most 4 cells of 8x8 | As on the Master System |
| Background tiles a scene draws | 255, fewer beside glyphs and the tiles `Tilemap.Set`, `Tilemap.Fill` and `Scene.SetTile` may place ([Static tile setup](Portable2DScenes.md#static-tile-setup)) | 256 less the target's built-in tiles, likewise | 250, below the sprite patterns, likewise | 250, likewise |
| Rows `Scene.Collect` and `Scene.SetTile` reach | 256 rows of 8x8 (128 tiles of 16 pixels, 64 of 32) and at most 255 authored tiles each way, on every target ([Collectibles](Portable2DScenes.md#collectibles), [Changing tiles](Portable2DScenes.md#changing-tiles)); here a scene taller than the 32-row tilemap under a camera that streams rows is wider than 32 tiles | The camera's 60 rows where it moves vertically | No limit of its own | No limit of its own |
| Scenes a program activates | 255, laid side by side in at most 65535 columns of 8x8 | 255, with at most 32 native background animations across them; scenes no camera scrolls share one shape of at most 64x30 tiles of 8x8, and scenes the camera streams share one stream row and one tile size, at most 60 rows below that row ([Target Support](#target-support)) | No count of their own: all start at one name table row and fit the cartridge's 512 KiB | As on the Master System |
| Repeating scenes ([Repeating scenes](Portable2DScenes.md#repeating-scenes)) | Vertically: the program's one scene, from row 0, at most 255 rows, on every target, and here on the raw camera path (at most 32 rows and 255 columns, no animated tiles); horizontally: each scene at least as wide as the screen, 20 tiles | Vertically: the height divides 60 rows, at most 64 columns (32 when the camera never moves vertically), unpacked; horizontally: 32 tiles wide or more | Vertically: no limit of its own; horizontally: 32 tiles wide or more | Vertically: no limit of its own; horizontally: 20 tiles wide or more |

## Capability Requirements

Validation happens before target emission and covers both individual calls and
aggregate frame budgets. Control-flow alternatives are not charged as if every
branch ran together.

| Area | Required capability |
| --- | --- |
| Scene/camera | Supported axes, map shape, resident/streamed world limits, and tile/attribute write budgets. |
| Sprites | Size mode, transforms, palettes, total OAM pieces, and known scanline pressure. |
| Animation | Valid frame indexes/durations and target video-safe update budget. |
| Audio | Supported resource format and channel policy. |
| Actors | Fixed `ActorSlots` capacities in user RAM (`user-storage`, falling back to `user-locals` when full); the sprites an actor's `Draw` submits count as draws in the pool's bands. |
| Collision | Active scene data and the requested target query capability. |
| HUD | Fewer HUD rows than the screen has; on the Master System and the Game Gear, at most 8 rows under a camera that scrolls the map, where the HUD is sprites. |

## Failure Modes

Unsupported combinations fail with target diagnostics before emission. Typical
causes are an unavailable collision query, a sprite/palette budget
overflow, a Tiled spawn or trigger object that
does not fit the game's type, a collectible tile without a replacement or in a scene
its target cannot redraw, a `Scene.SetTile` name no scene holds, an asset selector used other than as a handle,
or an asset form not implemented by the selected target. Diagnostic wording is tested with the owning compiler
behavior; this reference does not duplicate every message.

Raw calls such as `Scroll.Set` and direct palette writes
(`Palette.Set`) are target-intrinsic escape hatches. Their existence is not
portable SDK support. `Tilemap.Set` and `Tilemap.Fill` are Portable2D
declarative descriptors lowered through target ports, but remain static setup
rather than a runtime world-mutation API (a run-time `Tilemap.Set` writes the
background plane at the frame boundary on every target, numbering its tile by
the active scene's tilesets, but leaves the scene's own tiles as they are);
`Scene.Collect` and `Scene.SetTile` are the portable runtime changes of a
scene's tiles.
