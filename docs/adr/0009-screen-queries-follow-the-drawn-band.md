# ADR 0009: Screen collision queries answer the rows the screen shows

- Status: Superseded by the removal of the screen queries (#4133)
- Date: 2026-10-03

> **Superseded (#4133):** `Camera.ScreenAabbTiles`, `Camera.ScreenAabbOverlaps`
> and `Camera.ScreenAabbHitTop` have been removed with their target lowering;
> `Camera.AabbOverlaps`, `Camera.AabbTiles` and `Camera.AabbHitTop`, which take
> a screen X and a world Y, are the camera's box queries.

## Context

`Scene.Map(width, streamY, height)` and the `retrosharpStreamY` Tiled property
keep a scene as a band that starts at background row `streamY`. Every target
draws scene row `y` at background row `streamY + y`, and the camera's vertical
scroll starts at 0, so with the camera at the top the screen shows scene row 0
at screen row `streamY`. The rows above the band show the static background.

`Camera.ScreenAabbTiles` and `Camera.ScreenAabbHitTop` take a screen position.
Master System turned a screen row into a scene row by subtracting `streamY`. Game
Boy and NES did not, so their screen queries ran `streamY` rows ahead of what
they showed (#1124). In `runner-projectile`, with `StreamY` 10, the floor was
drawn off screen on Game Boy and lower down on NES, while the fireballs bounced
on an invisible floor in the middle of the screen. Game Boy and NES also wrapped
rows below a scene that does not scroll vertically back into it, although the
screen shows no scene there.

The options were:

- **Subtract `streamY`:** a screen query answers the tile the screen shows under
  the box. This is what Master System does.
- **Start the screen at scene row 0:** the queries stay as they were and every
  target draws the band from screen row 0. This moves the art of every band
  scene and makes `streamY` meaningless for drawing.

## Decision

A screen query's scene row is `(cameraY + screenY) / 8 - streamY`, where
`streamY` is the background row at which the band starts. Over a camera that
scrolls vertically, the scene repeats every `height` rows, so the row wraps
(on the Master System and the Game Gear only for a scene that repeats
vertically since #3374, which shows the blank tile outside any other; on the
NES since #3601, and on the Game Boy's camera that streams the tilemap's rows
itself since #3640, likewise). Over a camera that does not scroll vertically, rows above or below the band show
no scene and find nothing. Scene and camera queries, which take a world Y, are
unchanged.

Game Boy and NES now follow Master System. On Game Boy, activated scenes keep
their own `streamY`: the subtraction is a constant when every activated scene
shares one, and otherwise reads the active scene's value at runtime.

## Consequences

- A projectile or actor that uses `TouchTiles` or `LandOnTiles` collides with
  the tiles drawn under its sprite on every target.
- Screen queries on a scene that starts at row 0 and scrolls vertically produce
  the same code as before. Over a scene that does not scroll vertically, a row
  below the scene finds nothing instead of wrapping to its top rows.
- No game in `games/` uses screen queries. `runner-projectile` and
  `actor-framework` collided against rows they did not show; they now keep
  their scene from row 0 (`StreamY` 0) with the terrain drawn where they
  collide, as `shots-bouncy` already did.
  *Update (#1441):* `runner-projectile` and `shots-bouncy` no longer use V1's
  `TouchTiles`: their shots, kept in `ActorSlots`, ask `Scene.AabbTiles` in
  world pixels, which under their fixed camera at the top of a `StreamY` 0
  scene are the rows the screen shows.
  *Update (#1440):* `actor-framework` no longer uses `TouchTiles` or
  `LandOnTiles` either: its enemies ask `Scene.AabbTiles` and
  `Scene.AabbHitTop` in world pixels, against the ground row its `StreamY` 0
  scene draws.
