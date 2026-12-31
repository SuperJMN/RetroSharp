# Actor Framework Sample

Sample Layer: `target-acceptance`

This sample is the focused acceptance case for Tiled spawns into a pool of the
game's own enemies. The same `actors.rcs` source builds for Game Boy, NES and
Master System. The camera scrolls right to 200 and back while two
`pool.SpawnLayer(...)` calls, one per Tiled object layer, fill an
`ActorSlots<Enemy, 2>` pool of the sample's `union Enemy(Crawler, Bat, Drake)`.
The SDK brings each enemy in when the camera window reaches it and lets it go
16 px past the window once the window no longer shows where it came in. On the NES and the Master System the window is the
native 256 px screen, which reaches the Drake beyond X=255.

Each case is a struct of the game:

- The **Crawler** paces 1 px a step the way it faces and turns round on the
  255th step since its last turn. Its patrol is written in the struct; a union
  case can also hold a `RetroSharp.Kinematics` piece, such as `PatrolMotion`,
  since #1449.
- The **Bat** is a hazard: it implements `IHitBox` and a constant
  `ContactDamage()`. The sample has no player, so nothing reads that damage; it
  shows where a game would declare it.
- The **Drake** stands on the second layer, `consumed`.

The fields of each struct are named after the Tiled properties that fill them
(`state`, `timer`, `facing`, `animTick`, `health`). A property the object does
not author keeps the struct's zero value, and `Spawn(x, y)` runs last.

The game steps every live enemy itself, after the spawn calls. It then asks
`Scene.AabbTiles` whether the enemy's box overlaps the solid ground row, and
`Scene.AabbHitTop` for the top of the ground under it, and passes both to the
enemy's `Settle`.

What the walk shows:

- The Crawler walks left from X=32 and keeps its slot while its origin stays in
  view; it leaves once the camera has left its origin and it is 16 px left of
  the window. When the camera returns, it comes in afresh with every field Tiled authored. Its
  `health` is 0 by authoring, which means nothing to a Crawler, so it stays live.
- At camera X 80 the game defeats the Bat: it sets its health to 0, so the Bat
  draws frame 1, and calls `enemies.Defeat(slot)`. The Bat stays until
  the window leaves it (camera X 184), is gone at 185, and never comes back.
  `actor.aseprite` has a single frame, so frame 1 shows the next tile on NES and
  nothing on Game Boy and the Master System.
- The game disables the Drake the frame it comes in: it makes it inactive and
  calls `pool.Defeat`, so its slot frees at once and it never shows or comes
  back.

`authoredCrawlers` counts the Crawlers that came in holding every authored field,
which only the game can see before their first step. The tests read it with
the pool's slots and the screen.

The collision layer keeps the second tile row solid, and the scene layer draws
that row as ground (`ground.png`). The scene's two rows (`StreamY` 0) show
centred vertically on the Game Boy, the Master System and the Game Gear, and
from the top of the screen on the NES; the enemies are drawn from `Camera.Y()`,
so they touch the terrain they show.

Build the Game Boy ROM:

```bash
dotnet run --project ../../src/RetroSharp.Cli/RetroSharp.Cli.csproj -- --target gb --out actors.gb actors.rcs
```

Build the NES ROM:

```bash
dotnet run --project ../../src/RetroSharp.Cli/RetroSharp.Cli.csproj -- --target nes --out actors.nes actors.rcs
```

Build the Master System ROM:

```bash
dotnet run --project ../../src/RetroSharp.Cli/RetroSharp.Cli.csproj -- --target sms --out actors.sms actors.rcs
```

Until #1440 this sample used the V1 actor framework (`Actors.Pool`,
`Enemies.Def`, `TouchTiles`, `LandOnTiles`). The pool's `Draw` now rotates
which band of sprites shows which slot, so the two enemies swap places in the
sprite table on every frame. See `../../docs/Portable2DActors.md`, "Game-owned
actors (`ActorSlots`)", for the pool and its Tiled spawns, and ADR 0014 for the
removal of V1.
