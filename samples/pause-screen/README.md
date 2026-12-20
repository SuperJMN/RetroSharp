# Pause Screen

Sample Layer: `portable-sdk`

A pause screen that leaves the scene behind it as it was (#3705): Start covers
the zone with a page, the pad moves the page's cursor between two items, and
Start shows the zone again at the same moment. It builds for the Game Boy, the
NES, the Master System and the Game Gear.

- The zone, 40x28 tiles of 16 pixels, scrolls on both axes under a HUD row
  that counts the gems and names the item chosen. It is 56 rows of cells tall
  so that the NES, whose name tables stack 60, has rows left for the HUD. Its tiles and the hero's art
  are those of `samples/top-down-rooms`. On the Master System and the Game
  Gear the HUD is sprites, 8 to a row, so there the row names the item by its
  initial (`Hud.UsesSprites`).
- A slime, placed in Tiled, paces left and right. A bush stands two tiles to
  the right of the hero's start: A strikes, the sword cuts it
  (`Scene.SetTile`) and it leaves a gem, which the hero takes by walking over
  it. Another gem lies in the zone as a tile (`Scene.Collect`).
- Start calls `Scene.Cover()`: a blank page shows in the zone's place, above
  the HUD, which stays. The game prints the page's text
  with `Text.Print`, at the screen cells it names, and draws the cursor as a
  sprite. The HUD names the item as the cursor moves. While
  `Scene.IsCovered()` the game skips its own update and its world draws; the
  SDK changes nothing of the scene.
- Start again calls `Scene.Uncover()`: the zone shows again, with the slime
  mid-walk, the bush cut and the gem where it fell. On the Game Boy no frame
  is without a picture either way; on the Master System and the Game Gear,
  whose one name table the page takes, one frame is as the page opens and four
  as it closes; on the NES, whose page takes the first name table, one and
  six. The NES shows the HUD's 16 cells over two frames, 8 a frame: the
  build's RS2012 warnings.

`ScenePauseSampleTests` plays it, `NesScenePauseSampleTests` on the NES and
`MasterSystemScenePauseSampleTests` on the Master System and the Game Gear: the frames until the page shows are the
zone's, the page has its text and its cursor at their cells, the game's
variables and the camera's state are the same when the page closes as when it
opened, and the first frame of the zone after it equals the last before.
