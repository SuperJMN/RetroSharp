# Enemy Behaviors From Source Pieces

Sample Layer: `portable-sdk`

The game's own actors move with the enemy pieces of `RetroSharp.Kinematics`,
which replace the V1 `EnemyBehavior` values. The same `src/main.rcs` builds for
Game Boy, NES, Master System and Game Gear.

A scout walks the room of `../shared/managed-world/room.tmx` and back while the
camera follows it. Three `ActorSlots` pools hold the game's types:

- `ActorSlots<Sentry, 2>`: each `Sentry` embeds a `PatrolMotion`, which paces
  1 px a step and turns round every 64 steps, and a `Cadence`, which
  is `Due()` every 90 steps.
- `ActorSlots<Hound, 2>`: each `Hound`, drawn as a Crawler, embeds a
  `ChaserMotion`. Its step calls
  `FaceToward(scout.x)`, then moves 1 px. The scout walks at 2 px a step, so
  it passes a Hound and the Hound turns.
- `ActorSlots<Drop, 2>`: when a Sentry's `Cadence` is `Due()`, the game fills a free
  slot (`drops.FreeSlot()`). The `Drop` falls 2 px a step on a `FlyerMotion`,
  and the game retires it below the floor line (`drops.Retire(slot)`). When
  both slots are busy, the shot is dropped.

Every actor stays within the top 144 lines of the room, which the Game Boy and
the Game Gear show while the camera stays at the top.

Each actor forwards `X()` and `Y()` to its piece, and the game steps every
active slot in its own `Update`. The pieces touch neither the scene nor the
camera: tile contact, damage, defeat timing and drawing stay in the game.

```c
struct Hound : IActor
{
    ChaserMotion motion;
    bool live;

    pure bool IsActive() => live;
    pure i16 X() => motion.x;
    pure i16 Y() => motion.y;

    void Step(i16 targetX)
    {
        motion.FaceToward(targetX);
        motion.Step(1);
    }
    ...
}
```

Each actor type is the single type of its pool. A union case cannot embed a
piece yet, because union cases hold only scalar fields; "Enemy behaviors as
source pieces" in `../../docs/Portable2DSdk.md` describes the limit. A pool
whose type embeds a piece can use `pool.Retire` and Tiled spawns: retiring a
`Drop` clears its `FlyerMotion` with the rest of the slot.

Build the ROMs:

```bash
dotnet run --project ../../src/RetroSharp.Cli/RetroSharp.Cli.csproj -- --target gb --out behaviors.gb actor-slots-behaviors.retrosharp.json
dotnet run --project ../../src/RetroSharp.Cli/RetroSharp.Cli.csproj -- --target nes --out behaviors.nes actor-slots-behaviors.retrosharp.json
dotnet run --project ../../src/RetroSharp.Cli/RetroSharp.Cli.csproj -- --target sms --out behaviors.sms actor-slots-behaviors.retrosharp.json
dotnet run --project ../../src/RetroSharp.Cli/RetroSharp.Cli.csproj -- --target gg --out behaviors.gg actor-slots-behaviors.retrosharp.json
```

The art and tiles come from `../shared/managed-world`,
`../shared/four-slot-fixed-collection` and `../shared/platformer-assets`. The pieces are described in
`../../sdk/RetroSharp.Kinematics/README.md`.
