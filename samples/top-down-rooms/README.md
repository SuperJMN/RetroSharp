# Top-Down Rooms

Sample Layer: `portable-sdk`

A top-down world of three rooms joined by doors, a chest, a bush, a heart and gems: the sample of
the RPG roadmap (#3327), whose sub-issues each prove themselves here. The same
`src/main.rcs` builds for Game Boy, NES, Master System, Game Gear and Mega Drive.

- The hall is one Game Boy screen, 10x9 tiles of 16 pixels, with a heart and a
  gem on its floor. Its door, on the right wall, leads to the field. The NES,
  Master System and Mega Drive, whose screens are larger, show it
  centred on both axes, with the screen colour around it (#3524, #3602,
  #3635, #3637, #3666).
- The field, 40x30 tiles, scrolls on both axes. A gem lies near
  the door from the hall, a chest stands above its middle, and a row of wall
  blocks below it, with a bush between two of them.
  Its doors lead back to the hall
  and on to the tower.
- The tower, 20x30 tiles, is taller than the screen of every target: 60 rows of
  8 pixels, the height a NES scene under a vertical camera holds. Its door, at
  the bottom of the left wall, leads back to the field.

The game moves its `Player` two pixels a frame with the pad, stopped by the
walls: `Scene.AabbTiles` refuses a step into a `Solid` tile, which
`rooms.tsj` marks with `retrosharpCollision`. A strikes, and the sword shows
in front of the hero for a moment. The camera follows the player
(`Camera.Follow`).

Each door is a Tiled object of the game's `Door` struct, an `ITrigger` whose
`target` property names a place in another room, such as `field/from-hall`:
a point object of that room's `places` layer. When the player walks into a
door, `Triggers.Update` runs its `OnEnter`, which moves the player to the
place and activates its scene with `Scene.Activate`.

The game declares the kinds of the chest, the bush, the heart and the gem,
`enum TileKind { None, Chest, Bush, Heart, Gem }`, which `rooms.tsj` gives
their tiles with a `kind` property. Every frame the game walks the tiles the
player touches (`Scene.TouchTiles`): it turns a chest into the open chest, the
tile `rooms.tsj` names `chest-open`, which no room places, with `Scene.SetTile`
(#3332), and takes a heart or
a gem with `Scene.Collect`, which shows the floor in its place, the tile their
`collected` property names. While the sword shows, it walks the tiles under the
sword the same way and turns a bush into floor.

The chest stays open: `rooms.tsj` marks the closed chest with the bool property
`remembered`, so the field keeps what `Scene.SetTile` drew in its cell when the
player leaves and comes back (#3329). The bush is not marked, and grows back.
The heart is marked too, so it stays taken when the player leaves the hall and
comes back (#3480); the gems are not, and are back.

The art is the sample's own: `tiles.png` holds the floor, the wall, the closed
and open chest, the door, the bush, the heart and the gem; `hero.aseprite` holds nine 16x16 frames of the hero
(walking down, up and right in two frames each, and a strike in each of those
directions; facing left flips the right-facing frames), and `sword.aseprite` three
frames of the sword. Each file has three colours and transparency, one sprite
palette on every target.

## What changes next

The sample shows the roadmap's starting point. Each of these sub-issues of
#3327 changes it:

- **The length of a change of scene.** Going through a door blanks the screen
  for a moment on the Master System, Game Gear and Mega Drive while the new room is drawn.
  Loading takes 6 to 10 frames on Master System and Game Gear
  (#3331), 7 to 11 on the NES (#3429) and 3 to 11 on the Game Boy,
  and #3333 makes the change between neighbouring rooms slide.

## Build

From the repository root:

```bash
dotnet run --project src/RetroSharp.Cli/RetroSharp.Cli.csproj -- \
  --target gb --out samples/top-down-rooms/bin/top-down-rooms.gb \
  samples/top-down-rooms/top-down-rooms.retrosharp.json

dotnet run --project src/RetroSharp.Cli/RetroSharp.Cli.csproj -- \
  --target nes --out samples/top-down-rooms/bin/top-down-rooms.nes \
  samples/top-down-rooms/top-down-rooms.retrosharp.json

dotnet run --project src/RetroSharp.Cli/RetroSharp.Cli.csproj -- \
  --target sms --out samples/top-down-rooms/bin/top-down-rooms.sms \
  samples/top-down-rooms/top-down-rooms.retrosharp.json

dotnet run --project src/RetroSharp.Cli/RetroSharp.Cli.csproj -- \
  --target gg --out samples/top-down-rooms/bin/top-down-rooms.gg \
  samples/top-down-rooms/top-down-rooms.retrosharp.json

dotnet run --project src/RetroSharp.Cli/RetroSharp.Cli.csproj -- \
  --target md --out samples/top-down-rooms/bin/top-down-rooms.gen \
  samples/top-down-rooms/top-down-rooms.retrosharp.json
```
